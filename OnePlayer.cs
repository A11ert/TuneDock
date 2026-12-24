namespace TuneDock;

// Встроенные YouTube Music и Spotify не играют одновременно: включили один — второй ставим на паузу.
// «Включили» узнаём по звуку, который сообщает сам браузер плеера (WebView2: IsDocumentPlayingAudio), — не по событиям Windows:
// те пересоздают объекты плееров при каждой смене песни YouTube Music, и старый плеер выглядел бы только что включённым.
// Звук честен и для рекламы, и для Spotify, играющего на другом устройстве (тогда звука здесь нет — YouTube Music не трогаем).
// Тишина между песнями и в самой песне — не пауза: включением считаем звук после 3+ с тишины (браузер и сам держит
// «звучит» ~2 с после тишины) или после нашей же паузы. Ещё включение — песня из «Моей музыки» (PlayerWindow.Play).
// Только два встроенных плеера: остальные программы не трогаем
static class OnePlayer
{
    sealed class Side
    {
        public bool Audible;
        public DateTime SilentSince = DateTime.MinValue;   // с какого момента браузер пишет «тихо»
        public bool PausedByUs;                            // мы поставили его на паузу (в PausedAt)
        public DateTime PausedAt = DateTime.MinValue;
    }

    static readonly object sync = new();
    static readonly Side ytm = new(), spotify = new();
    static readonly TimeSpan Gap = TimeSpan.FromSeconds(3);
    static int seq;   // номер последнего включения: опоздавшая пауза не трогает плеер, если после неё включили что-то ещё
    static DateTime spotifyStartAt = DateTime.MinValue, ytmPlayAt = DateTime.MinValue;   // когда включили Spotify / песню в «Моей музыке»
    static DateTime titleOffAt = DateTime.MinValue;   // когда заголовок Spotify последний раз ушёл из «Песня • Исполнитель»

    // Заголовок Spotify перестал быть «Песня • Исполнитель» — обычно его поставили на паузу
    public static void SpotifyTitleOff() { lock (sync) titleOffAt = Clock.Now; }

    // Spotify, включённый последним, ещё играет: звучит и после включения его не ставили на паузу. Не просто «заголовок сейчас
    // песня»: заголовок меняется позже звука, а во время рекламы бывает другим — тогда это выглядело бы паузой. Под sync
    static bool SpotifyStillOn => spotify.Audible && !(titleOffAt > spotifyStartAt && !SpotifyWindow.TitlePlaying);

    // Плеер только что запустился (или запустился заново) — прошлого звука у него нет
    public static void Reset(bool isSpotify)
    {
        lock (sync)
        {
            var me = isSpotify ? spotify : ytm;
            me.Audible = false; me.SilentSince = DateTime.MinValue; me.PausedByUs = false; me.PausedAt = DateTime.MinValue;
        }
    }

    // Браузер плеера начал или перестал звучать (событие IsDocumentPlayingAudioChanged, UI-поток)
    public static void Changed(bool isSpotify, bool audible)
    {
        int again;
        lock (sync)
        {
            var me = isSpotify ? spotify : ytm;
            if (audible == me.Audible) return;
            me.Audible = audible;
            if (!audible) { me.SilentSince = Clock.Now; return; }
            // Наша пауза подействовала (тишина началась вскоре после неё) — звук теперь значит «включили снова», даже скоро.
            // Не подействовала — плеер звучал дальше, и тишина между его песнями потом не должна выглядеть включением
            var resumed = me.PausedByUs && me.SilentSince >= me.PausedAt && me.SilentSince - me.PausedAt < Gap + Gap;
            me.PausedByUs = false;
            if (!resumed && Clock.Now - me.SilentSince < Gap) return;   // тишина между песнями (или в песне) кончилась — его не включали
            // YouTube Music зазвучал вскоре после включения Spotify, а песню в «Моей музыке» с тех пор не выбирали: это досталась
            // страница, которая грузилась или застряла и заиграла сама (или её пнул KickPlay), — включили-то Spotify. Снова на паузу.
            // Но не если его включили руками: после нашей паузы (resumed), в открытом окне YouTube Music (KickPlay пинает только
            // спрятанное или свёрнутое) или когда Spotify уже на паузе (заголовок меняется сразу, а «звучит» браузер держит ещё ~2 с)
            again = !isSpotify && !resumed && !PlayerWindow.OnScreen && SpotifyStillOn
                    && Clock.Now - spotifyStartAt < TimeSpan.FromSeconds(10) && ytmPlayAt < spotifyStartAt ? seq : -1;
        }
        if (again >= 0) _ = Pause(false, again);
        else Started(isSpotify);
    }

    // Включили песню в «Моей музыке» (PlayerWindow.Play) — это точно включение YouTube Music, даже если звук ещё не пошёл
    public static void Played()
    {
        lock (sync) ytmPlayAt = Clock.Now;
        Started(false);
    }

    // Включили плеер — второй на паузу
    public static void Started(bool isSpotify)
    {
        int mine;
        lock (sync)
        {
            mine = ++seq;
            if (isSpotify) spotifyStartAt = Clock.Now;
            // YouTube Music ставим на паузу и тихий: его песня могла застрять на старте и заиграть потом сама (KickPlay).
            // Spotify — только звучащий: тихий стоит на паузе или играет на другом устройстве (и сессия Windows у него может быть чужой)
            if (isSpotify ? !PlayerWindow.IsRunning : !SpotifyWindow.IsRunning || !spotify.Audible && Clock.Now - spotify.SilentSince >= Gap) return;
        }
        _ = Pause(!isSpotify, mine);
    }

    // Несколько попыток: Spotify узнаётся по песне из заголовка его страницы, а заголовок меняется чуть позже звука;
    // страница YouTube Music может ещё грузиться (видео нет — ставить на паузу нечего, но через пару секунд оно заиграет)
    static readonly int[] Delays = { 0, 700, 1500, 1500, 2000, 2500 };

    static async Task Pause(bool pauseSpotify, int mine)
    {
        var who = pauseSpotify ? spotify : ytm;
        foreach (var d in Delays)
        {
            if (d > 0) await Task.Delay(d);
            DateTime at;
            lock (sync)
            {
                if (mine != seq) return;   // уже включили что-то ещё — решит его включение
                if (pauseSpotify && !spotify.Audible && Clock.Now - spotify.SilentSince >= Gap) return;   // Spotify уже молчит
                // Spotify, ради которого ставим YouTube Music на паузу, уже на паузе — догружающийся YouTube Music пусть играет
                if (!pauseSpotify && d > 0 && !SpotifyStillOn) return;
                at = Clock.Now;
            }
            var done = pauseSpotify ? await Task.Run(Media.PauseSpotify) : await PlayerWindow.PauseForOther();
            if (!done) continue;
            // Первую паузу не переписываем: повторная (тот же запуск YouTube Music сообщил о себе дважды) отодвинула бы её время,
            // и быстрое «включил снова» после неё не узналось бы
            lock (sync) if (!who.PausedByUs) { who.PausedByUs = true; who.PausedAt = at; }
            return;
        }
    }
}
