using System.IO;
using System.Windows.Media.Imaging;
using Windows.Media;
using Windows.Media.Control;

namespace TuneDock;

// Что сейчас играет в Windows (любой плеер: YouTube Music в браузере, Spotify и т.д.)
static class Media
{
    static GlobalSystemMediaTransportControlsSessionManager? manager;
    static GlobalSystemMediaTransportControlsSession? session;
    static string lastTrack = "";

    // null — ничего не играет, "" — трек без названия. Текст на нужном языке подставляется при чтении
    static string? rawTitle;
    public static string Title => rawTitle == null ? Loc.T(starting ? "Loading" : "NothingPlaying") : rawTitle == "" ? Loc.T("Untitled") : rawTitle;
    public static bool HasPlayer => rawTitle != null;   // есть ли плеер/песня (а не «ничего не играет»)
    // Нажали «играть», а играть было нечего: Resume включает прошлую песню — пока её нет, пишем «Загружаю…»
    static volatile bool starting;
    public static bool Starting { get => starting; set { starting = value; Changed?.Invoke(); } }
    public static string RawTitle => rawTitle ?? "";   // название как есть, без «Ничего не играет»/«Без названия»; "" — песни нет
    public static string Artist { get; private set; } = "";
    public static BitmapImage? Cover { get; private set; }
    public static bool IsPlaying { get; private set; }

    // Перемотка
    public static TimeSpan Duration { get; private set; }
    public static bool CanSeek { get; private set; }
    static TimeSpan position;
    static DateTime positionAt;   // по Clock.Now: перевод часов Windows не сдвигает полоску

    // Повтор и перемешивание (умеют не все плееры — браузеры, например, нет)
    public static bool CanShuffle { get; private set; }
    public static bool CanRepeat { get; private set; }
    public static bool Shuffle { get; private set; }
    public static MediaPlaybackAutoRepeatMode Repeat { get; private set; }

    public static event Action? Changed;        // любая смена (из фонового потока)
    public static event Action? TrackChanged;   // началась другая песня

    // Плеер присылает позицию редко, поэтому досчитываем сами, пока играет
    public static TimeSpan Position
    {
        get
        {
            if (!IsPlaying) return position;
            var now = position + (Clock.Now - positionAt);
            return now < TimeSpan.Zero ? TimeSpan.Zero : now > Duration ? Duration : now;   // плеер мог прислать позицию меньше нуля — отрицательная ширина полоски уронила бы таймер
        }
    }

    public static async Task Start()
    {
        // При автозапуске (сразу после входа в Windows) служба «что играет» может быть ещё не готова (или подвисает).
        // Пробуем, пока не ответит: первые 5 раз — каждые 3 с, дальше — раз в 30 с (в Windows N службы может не быть вовсе).
        // Раньше сдавались через ~15 с — на медленном ноутбуке при входе «ничего не играет» оставалось до перезапуска
        for (var i = 0; manager == null; i++)
        {
            try { manager = await GlobalSystemMediaTransportControlsSessionManager.RequestAsync().AsTask().WaitAsync(TimeSpan.FromSeconds(10)); }
            catch (Exception e) { if (i == 4) App.Log(e); }   // один раз, чтобы в error.log было видно, почему «ничего не играет»
            if (manager == null) await Task.Delay(i < 5 ? 3000 : 30000);   // и без ошибки, если служба вернула пусто, — иначе цикл крутился бы без пауз
        }
        try
        {
            // прежний «главный» забываем сразу: Windows могла сменить его на другого из двух одноимённых, а первый выбор
            // делается до того, как MainChanged узнает нового, — пусть лучше решит по копиям, чем по устаревшему
            manager.CurrentSessionChanged += (_, _) => { ForgetMain(); OnCurrentChanged(); _ = MainChanged(); };
            manager.SessionsChanged += (_, _) => { ForgetMain(); OnCurrentChanged(); _ = MainChanged(); };   // плеер закрылся/открылся, а «главный» не сменился — иначе висел бы старый трек
        }
        catch (Exception e) { App.Log(e); }
        // Сначала слушаем всех и ждём, пока Tracked прочитает их состояние (0,5 с), — иначе выбирать не из чего: все «не играют»
        try { SyncSessions(); } catch { }
        await Task.Delay(600);
        await ResolveMain();
        Attach();
        watch = new System.Threading.Timer(_ => Watch(), null, 2000, 2000);
    }

    // --- Плееры, которые видит Windows ---
    // В самой Windows (Windows.Media.MediaControl.dll) есть гонка: служба меняет у сессии объект «состояние воспроизведения» (и «время»)
    // без блокировки — берёт старый, обнуляет, освобождает, кладёт новый и только потом присылает событие. GetPlaybackInfo/GetTimelineProperties
    // читают его тоже без блокировки: попали в эту долю секунды — получили уже освобождённый объект, и позже программа падает
    // («куча повреждена» 0xc0000374 или нарушение доступа). Так TuneDock падал примерно раз в неделю (2, 8, 20, 23 декабря; видно по снимкам
    // памяти), то же ловили BetterTrumpet и Lyricify. Обходим, как они: читаем эти два объекта только в событиях самой сессии — события
    // одной сессии Windows обрабатывает по очереди, и пока идёт наше, объект никто не меняет, — и держим копию; везде остальное
    // (выбор плеера, сторож, Refresh) — только копии. Вне событий читаем лишь в двух редких случаях: плеер молчит (ReadOnceQuiet)
    // и сторож чинит пропущенное Windows событие (Requery)
    sealed record PlayState(GlobalSystemMediaTransportControlsSessionPlaybackStatus Status, MediaPlaybackAutoRepeatMode? Repeat, bool? ShuffleActive,
        bool CanShuffle, bool CanRepeat, bool CanSeek)
    {
        public bool Playing => Status == GlobalSystemMediaTransportControlsSessionPlaybackStatus.Playing;
        // «Открыт»: песня загружена, а играет она или нет, Windows ещё не сказала (см. Sounding)
        public bool Opened => Status == GlobalSystemMediaTransportControlsSessionPlaybackStatus.Opened;
    }
    sealed record TimeState(TimeSpan Start, TimeSpan End, TimeSpan Position, DateTimeOffset Updated);

    sealed class Tracked
    {
        public readonly GlobalSystemMediaTransportControlsSession S;
        public readonly string Id;   // имя программы (SourceAppUserModelId; Windows отдаёт сохранённую строку — читать можно когда угодно)
        public Tracked? From;        // тот же плеер до того, как Windows пересоздала его объект (см. SyncSessions); только на один шаг назад
        volatile PlayState? play;
        volatile TimeState? time;
        volatile bool ownPlay, ownTime;   // копия прочитана у этого объекта, а не взята у прошлого
        // Чтения по очереди: иначе редкое чтение вне события, начатое раньше, могло записать старое состояние поверх нового из события
        readonly object readLock = new();
        // Сами объекты Windows тоже держим: пока они у нас, их освобождение службой при замене — не последнее
        object? heldInfo, heldTime;
        volatile bool stopped;
        readonly Windows.Foundation.TypedEventHandler<GlobalSystemMediaTransportControlsSession, MediaPropertiesChangedEventArgs> onMedia;
        readonly Windows.Foundation.TypedEventHandler<GlobalSystemMediaTransportControlsSession, PlaybackInfoChangedEventArgs> onPlayback;
        readonly Windows.Foundation.TypedEventHandler<GlobalSystemMediaTransportControlsSession, TimelinePropertiesChangedEventArgs> onTimeline;

        public Tracked(GlobalSystemMediaTransportControlsSession s, string id, Tracked? prev)
        {
            S = s; Id = id;
            if (prev != null)
            {
                play = prev.play; time = prev.time; PlayedAt = prev.PlayedAt;
                From = prev; prev.From = null;   // цепочку не тянем: иначе все прошлые объекты жили бы вечно
            }
            onMedia = (_, _) => OnEvent(0);
            onPlayback = (_, _) => OnEvent(1);
            onTimeline = (_, _) => OnEvent(2);
            try
            {
                S.MediaPropertiesChanged += onMedia;
                S.PlaybackInfoChanged += onPlayback;
                S.TimelinePropertiesChanged += onTimeline;
            }
            catch { Stop(); throw; }   // сессия закрылась, пока подписывались
            _ = ReadOnceQuiet();
        }

        bool Shown => ReferenceEquals(shownT, this);
        bool HasTwin => Array.Exists(tracked, x => x != this && x.Id == Id);
        public PlayState? Play => play;
        public TimeState? Time => time;
        public bool Playing => play?.Playing == true;
        public DateTime PlayedAt { get; private set; }   // когда последний раз знали, что играет (по Clock.Now): какой из двух плееров играл последним

        // Событие сессии: 0 — сменились данные трека, 1 — пауза/игра/кнопки, 2 — время. В любом событии этой сессии читать безопасно —
        // поэтому недостающую копию (объект только что создан) берём здесь же, а не потом вне события.
        // Экран обновляем только для показанного плеера; копию снимаем у всех — по ней выбираем, какой показывать
        void OnEvent(int kind)
        {
            if (noEvents || stopped) return;   // проверка сторожа: делаем вид, что событий нет совсем
            var was = Playing;
            if (kind == 1 || !ownPlay) ReadPlay();
            if (kind == 2 || !ownTime) ReadTime();
            if (Shown) _ = Refresh(kind == 0);   // пауза и время не меняют обложку — её перечитываем только на «сменились данные трека»
            else if (!was && Playing) _ = Task.Run(Woke);   // не в событии Windows: обработчик должен вернуться быстро
            // У не показанного играющего двойника (то же имя программы) сменилась песня — возможно, Windows теперь считает главным его
            // (или его название только что появилось и теперь его можно узнать, см. ResolveMain)
            else if (kind == 0 && Playing && HasTwin) _ = Task.Run(MainChanged);
        }

        // offEvent — чтение вне события (ReadOnceQuiet, Requery): если прямо сейчас читает событие, не ждём его, а пропускаем —
        // его копия свежее, а дождавшись, мы читали бы как раз в момент следующей замены объекта. ifMissing — только если копии ещё нет.
        // Возвращает, прочитали ли
        bool ReadPlay(bool offEvent = false, bool ifMissing = false)
        {
            if (offEvent) { if (!Monitor.TryEnter(readLock)) return false; }
            else Monitor.Enter(readLock);
            try
            {
                if (ifMissing && ownPlay) return false;
                var i = S.GetPlaybackInfo();
                var c = i.Controls;   // один раз: каждое обращение — новый объект Windows
                heldInfo = (i, c);
                var was = Playing;
                play = new(i.PlaybackStatus, i.AutoRepeatMode, i.IsShuffleActive, c.IsShuffleEnabled, c.IsRepeatEnabled, c.IsPlaybackPositionEnabled);
                ownPlay = true;
                if (play.Playing || was) PlayedAt = Clock.Now;   // и в момент остановки: «последний раз играл» — это сейчас
                return true;
            }
            catch { return false; }   // сессия закрылась
            finally { Monitor.Exit(readLock); }
        }

        bool ReadTime(bool offEvent = false, bool ifMissing = false)
        {
            if (offEvent) { if (!Monitor.TryEnter(readLock)) return false; }
            else Monitor.Enter(readLock);
            try
            {
                if (ifMissing && ownTime) return false;
                var t = S.GetTimelineProperties();
                heldTime = t;
                time = new(t.StartTime, t.EndTime, t.Position, t.LastUpdatedTime);
                ownTime = true;
                return true;
            }
            catch { return false; }
            finally { Monitor.Exit(readLock); }
        }

        // Показанный плеер — один из двух с одинаковым именем (встроенные YouTube Music и Spotify), и Windows пересоздала их объекты:
        // по имени не понять, какой из новых — он. Узнаём по песне (TryGetMediaPropertiesAsync читать вне событий можно), иначе после
        // любой смены списка виджет мог перескочить с YouTube Music на стоящий на паузе Spotify
        public async Task Adopt(Tracked sh)
        {
            try
            {
                var p = await S.TryGetMediaPropertiesAsync().AsTask().WaitAsync(TimeSpan.FromSeconds(1)).ConfigureAwait(false);
                if (p.Title + "|" + p.Artist != lastTrack) return;
                lock (trackLock)
                {
                    // пока спрашивали, всё могло поменяться: показали другой, этот ушёл из списка или его уже узнали
                    if (stopped || From != null || shownT != sh || !Array.Exists(tracked, x => x == this)) return;
                    // та же песня у обоих (YouTube Music и Spotify на одной песне) — не угадываем: не узнаём ни один
                    var rival = Array.Find(tracked, x => x != this && x.From == sh);
                    if (rival != null) { rival.From = null; return; }
                    From = sh; sh.From = null;
                }
                lock (readLock) if (PlayedAt < sh.PlayedAt) PlayedAt = sh.PlayedAt;
            }
            catch { }   // плеер не ответил или закрылся
        }

        // Плеер может часами не присылать событий (на паузе) — тогда один раз читаем сами. Не сразу: только что появившаяся сессия
        // как раз обновляется, а через полсекунды молчания — почти наверняка нет. Не в UI-потоке: там Start, а выбор плеера зовёт Windows
        async Task ReadOnceQuiet()
        {
            await Task.Delay(500).ConfigureAwait(false);
            if (stopped) return;
            var was = Playing;
            var read = ReadPlay(offEvent: true, ifMissing: true) | ReadTime(offEvent: true, ifMissing: true);   // оба, без короткого «или»
            if (!read || noEvents) return;
            if (Shown) _ = Refresh(false);
            else if (!was && Playing) await Woke();
        }

        // Сторож нашёл, что Windows не прислала событие показанного плеера, — перечитываем сами (вне события, но только при починке,
        // а её сторож делает раз на каждое новое расхождение)
        public void Requery()
        {
            if (stopped) return;
            ReadPlay(offEvent: true);
            ReadTime(offEvent: true);
        }

        // Не показанный плеер заиграл. Раньше выбор плеера сам читал состояние в момент события Windows о смене плееров,
        // теперь оно известно только из событий самого плеера — выбираем заново, когда оно пришло (иначе новая песня встроенного
        // YouTube Music — у него на каждую песню новая сессия — появлялась бы на 1,5 с позже). Но, как сторож, не перескакиваем
        // на чужое видео в браузере, пока показанный на паузе: только если показанного больше нет, это та же программа или главный у Windows
        async Task Woke()
        {
            if (stopped) return;
            try
            {
                if (HasTwin) await ResolveMain().ConfigureAwait(false);   // какой из двух одноимённых главный — узнаём по песне
                if (stopped) return;   // пока ждали ответа, Windows пересоздала список — решит уже новый объект
                var sh = shownT;
                var gone = sh == null || !Array.Exists(tracked, x => x == sh);
                var isCurrent = Find(manager?.GetCurrentSession()) == this;
                if (!gone && sh!.Playing && !isCurrent) return;   // показанный играет, а этот Windows главным не считает — не трогаем
                if (gone || isCurrent || Id == Source) OnCurrentChanged();
            }
            catch { }   // служба Windows пропала
        }

        public void Stop()
        {
            stopped = true;
            // каждую отписку отдельно: упала первая — остальные всё равно пробуем
            try { S.MediaPropertiesChanged -= onMedia; } catch { }
            try { S.PlaybackInfoChanged -= onPlayback; } catch { }
            try { S.TimelinePropertiesChanged -= onTimeline; } catch { }
            heldInfo = heldTime = null;
        }
    }

    static volatile Tracked[] tracked = Array.Empty<Tracked>();   // меняем целиком, читаем без замка
    static readonly object trackLock = new();
    static volatile Tracked? shownT;   // показанный плеер (его S — это session)

    // Список плееров у Windows поменялся (или мог) — новых начинаем слушать, ушедших отпускаем
    static void SyncSessions()
    {
        lock (trackLock)   // и список читаем под замком: два одновременных обновления не применят списки в обратном порядке
        {
            // Список читаем целиком заранее: Windows меняет его своим потоком, и перебор «на ходу» может упасть посреди (E_CHANGED_STATE)
            GlobalSystemMediaTransportControlsSession[] list;
            for (var i = 0; ; i++)
                try { list = manager!.GetSessions().ToArray(); break; }
                catch when (i < 2) { }
            var ids = list.Select(s => { try { return s.SourceAppUserModelId ?? ""; } catch { return ""; } }).ToArray();
            var old = tracked;
            var next = new List<Tracked>();
            for (var k = 0; k < list.Length; k++)
            {
                var s = list[k];
                var t = Array.Find(old, x => ReferenceEquals(x.S, s));
                if (t == null)
                {
                    // Windows при каждой смене списка пересоздаёт объекты ВСЕХ сессий (видно по коду MediaControl.dll). Тот же плеер
                    // (его имя встречается по одному разу и в старом, и в новом списке) — берём его прошлое состояние, пока своё не пришло:
                    // иначе на полсекунды все «не играют» и выбор плеера путается. Два плеера с одним именем (встроенные YouTube Music
                    // и Spotify) не угадываем — ждут своё состояние
                    var id = ids[k];
                    var prev = id != "" && ids.Count(x => x == id) == 1 && old.Count(x => x.Id == id) == 1 ? Array.Find(old, x => x.Id == id) : null;
                    try { t = new Tracked(s, id, prev); }
                    catch { continue; }   // закрылась, пока подписывались
                }
                next.Add(t);
            }
            foreach (var t in old) if (!next.Contains(t)) t.Stop();
            tracked = next.ToArray();
            var sh = shownT;
            if (sh != null && !next.Contains(sh) && !next.Exists(x => x.From == sh))
                foreach (var t in next)
                    if (t.Id == sh.Id && t.From == null) { var c = t; _ = Task.Run(() => c.Adopt(sh)); }   // не под замком: это запрос к плееру
        }
    }

    // Наш объект для сессии. GetSessions и события отдают одни и те же объекты (до следующей смены списка), а GetCurrentSession —
    // всегда отдельный объект (так устроена Windows) — его узнаём по имени программы. Если имя у двух одно (встроенные YouTube Music
    // и Spotify — оба msedgewebview2): играющий, иначе тот, что играл последним (главным Windows обычно и считает его), иначе показанный
    static Tracked? Find(GlobalSystemMediaTransportControlsSession? s)
    {
        if (s == null) return null;
        var all = tracked;
        var same = Array.Find(all, t => ReferenceEquals(t.S, s));
        if (same != null) return same;
        var id = s.SourceAppUserModelId;
        var m = mainT;
        if (m != null && m.Id == id && Array.Exists(all, t => t == m)) return m;   // уже узнали по песне (ResolveMain)
        return Best(all, id);
    }

    // Лучший из плееров с этим именем программы: играющий, иначе тот, что играл последним, иначе показанный
    static Tracked? Best(Tracked[] all, string id) =>
        all.Where(t => t.Id == id)
           .OrderByDescending(t => t.Playing).ThenByDescending(t => t.PlayedAt).ThenByDescending(t => t == shownT || t.From != null && t.From == shownT)
           .FirstOrDefault();

    // --- Выбор плеера вручную (меню правой кнопкой) ---
    // Имя программы, которую выбрали; null — выбираем сами. Помним до выхода из программы: иначе через неделю виджет показывал бы
    // стоящее видео, а почему — уже не вспомнить. Программу закрыли — показываем другую, откроют снова — вернёмся к ней
    public static string? Chosen => chosen;
    static volatile string? chosen;

    public static void Choose(string? id)
    {
        chosen = id;
        if (manager != null) _ = Task.Run(() => { switchId++; Attach(); });   // switchId — отложенная смена плеера отменяется
    }

    // Что показать в меню: по одной строчке на программу
    public static async Task<List<(string Id, string Song)>> Players()
    {
        var all = tracked;
        var list = all.Select(t => t.Id).Where(id => id != "").Distinct().Select(id => Best(all, id)!).ToArray();
        var songs = await Task.WhenAll(list.Select(t => Track(t.S)));
        return list.Select((t, i) => (t.Id, songs[i] is var (title, artist) ? artist == "" ? title : title + " — " + artist : "")).ToList();
    }

    // Какой из наших объектов Windows считает главным. GetCurrentSession — всегда отдельный объект Windows, сравнить с нашими
    // напрямую нельзя; обычно хватает имени программы, но у встроенных YouTube Music и Spotify оно одно (msedgewebview2) —
    // тогда сверяем песню (TryGetMediaPropertiesAsync читать вне событий можно). Раньше «играет ли главный» спрашивали у самого
    // объекта GetCurrentSession, теперь так нельзя (GetPlaybackInfo вне событий) — и без этого, когда играют оба, виджет
    // оставался на прежнем, хотя Windows (и пользователь) уже переключились на другой
    static volatile Tracked? mainT;
    static int mainSeq;
    static readonly object mainLock = new();   // номер запроса и запись ответа — вместе, иначе старый ответ мог перезаписать новый

    static void ForgetMain() { lock (mainLock) { mainSeq++; mainT = null; } }

    static async Task<Tracked?> ResolveMain()
    {
        int seq;
        lock (mainLock) seq = ++mainSeq;
        Tracked? found = null;
        try
        {
            var c = manager?.GetCurrentSession();
            if (c != null)
            {
                var id = c.SourceAppUserModelId;
                var same = Array.FindAll(tracked, t => t.Id == id);
                if (same.Length == 1) found = same[0];
                else if (same.Length > 1)
                {
                    var want = await Song(c).ConfigureAwait(false);
                    var songs = await Task.WhenAll(same.Select(t => Song(t.S))).ConfigureAwait(false);
                    var hits = same.Where((t, i) => want != null && songs[i] == want).ToArray();
                    if (hits.Length == 1) found = hits[0];   // одна и та же песня у обоих — не угадываем
                }
            }
        }
        catch { }   // служба Windows пропала
        lock (mainLock) if (seq == mainSeq) mainT = found;   // пока ждали ответа, спросили заново — устаревший ответ не записываем
        return found;
    }

    // Windows сменила главный плеер (или список). Если главным стал другой из двух одноимённых и он играет — выбираем заново:
    // Pick в OnCurrentChanged мог успеть выбрать раньше, чем мы узнали, какой из них главный
    static async Task MainChanged()
    {
        await ResolveMain().ConfigureAwait(false);
        var m = mainT;   // не свой ответ, а записанный: пока ждали, могли спросить заново (по нему же выберет и Pick)
        if (m != null && m.Playing && m != shownT && Array.Exists(tracked, t => t == m)) OnCurrentChanged();
    }

    static async Task<string?> Song(GlobalSystemMediaTransportControlsSession s) =>
        await Track(s).ConfigureAwait(false) is var (title, artist) ? title + "|" + artist : null;   // без названия не сравниваем

    // Песня плеера; null — названия нет или плеер не ответил
    static async Task<(string Title, string Artist)?> Track(GlobalSystemMediaTransportControlsSession s)
    {
        try
        {
            var p = await s.TryGetMediaPropertiesAsync().AsTask().WaitAsync(TimeSpan.FromSeconds(1)).ConfigureAwait(false);
            return string.IsNullOrEmpty(p.Title) ? null : (p.Title, p.Artist ?? "");
        }
        catch { return null; }
    }

    // Сторож. Windows иногда не присылает событие о смене песни (или плеер тихо закрыл свою сессию и открыл новую,
    // а событие о новой не пришло) — и на экране минутами висела прошлая песня, хотя играла уже другая.
    // Раз в 2 с сверяем показанное с Windows. Чиним, только если одно и то же расхождение держится 3 проверки подряд (4+ с):
    // обычная смена песни (пауза между сессиями + 1,5 с ожидания в OnCurrentChanged + чтение обложки) столько не длится
    static System.Threading.Timer? watch;   // держим ссылку, иначе таймер соберёт сборщик мусора
    static int watching, misses, watchLogs;
    static string? missKey, fixedKey;
    static DateTime watchPause;

    static async void Watch()
    {
        if (manager == null || Clock.Now < watchPause || Interlocked.Exchange(ref watching, 1) == 1) return;   // прошлая проверка ещё идёт
        try
        {
            if (gate.CurrentCount == 0) return;   // обновление уже идёт — оно и поправит
            var (key, fix) = await Mismatch();
            if (key == null || key == fixedKey)   // всё сходится — или это расхождение уже чинили, и починка не помогла: не крутимся по кругу
            {
                misses = 0; missKey = null;
                if (key == null) fixedKey = null;
                return;
            }
            if (key != missKey) { missKey = key; misses = 1; return; }
            if (++misses < 3) return;
            misses = 0; missKey = null;
            // «пересоздан» не запоминаем как «уже чинили»: новое пересоздание сразу после починки — новый случай, его тоже надо чинить
            // (зациклиться не может: Attach выбирает из только что прочитанного списка)
            fixedKey = key.StartsWith("«плеер пересоздан»") ? null : key;
            if (watchLogs++ < 3)   // чтобы было видно, что события Windows пропадают, но журнал не засорять
                App.Log(new Exception($"Песня на экране не обновилась сама: показано «{rawTitle}»{(IsPlaying ? ", играет" : "")}, у Windows {key} — обновили"));
            if (fix) Attach();
            else
            {
                shownT?.Requery();   // раз событие о песне пропало — пауза и время у копии тоже могут быть прошлые
                _ = Refresh();
            }
        }
        catch (TimeoutException) { watchPause = Clock.Now.AddSeconds(30); }   // служба Windows подвисла — не засыпаем её запросами
        catch { }
        finally { watching = 0; }
    }

    // Чем показанное расходится с Windows: null — ничем; иначе описание и что делать (true — подключиться заново, false — перечитать)
    static async Task<(string?, bool)> Mismatch()
    {
        var tr = shownT;
        var shown = tr?.S;
        // Показанный уже не в списке (Windows пересоздала объекты, а событие о смене списка не пришло — заметили сами ниже):
        // его копия больше не обновляется — подключаемся заново (к нему же, пересозданному)
        if (tr != null && !Array.Exists(tracked, t => t == tr)) return ("«плеер пересоздан»", true);
        if (tr != null && shown != null)
        {
            // показанный плеер: живой ли и не пропустили ли мы его собственные события
            GlobalSystemMediaTransportControlsSessionMediaProperties props;
            try { props = await shown.TryGetMediaPropertiesAsync().AsTask().WaitAsync(TimeSpan.FromSeconds(3)); }
            catch (TimeoutException) { throw; }
            catch { return ("«плеер закрылся»", true); }   // сессия закрыта — чтение из неё падает
            var playing = tr.Playing || Sounding(tr);   // копия из событий плеера, а не GetPlaybackInfo (см. Tracked)
            var song = props.Title + "|" + props.Artist;
            if (!string.IsNullOrEmpty(props.Title) && song != lastTrack) return ($"«{props.Title}»{(playing ? ", играет" : "")}", false);   // «пустую» между песнями не считаем
            // Пауза/игра — тоже по копии: так ловим только пропущенное нами обновление экрана. Если Windows не прислала само
            // событие о паузе, сторож его не увидит — спрашивать её каждые 2 с ради этого и было причиной падений
            if (playing != IsPlaying) return ($"«{props.Title}»{(playing ? ", играет" : ", пауза")}", false);
            if (playing) return (null, false);   // показанный играет и всё совпадает — другие плееры не трогаем
        }
        // Показанный стоит (или его нет). Другая играющая песня считается, только если её считает главной сама Windows
        // или она из той же программы (плеер сменил сессию): иначе после паузы виджет перескакивал бы на чужое видео в браузере.
        // Список плееров поменялся, а событие об этом не пришло — начинаем слушать новых (что играют, узнаем через полсекунды —
        // на следующей проверке). Сравниваем сами объекты, а не имена: у новой сессии YouTube Music то же имя, что у прежней
        var known = tracked;
        var list = manager!.GetSessions().ToArray();
        if (list.Length != known.Length || list.Any(s => !Array.Exists(known, t => ReferenceEquals(t.S, s))))
        {
            SyncSessions();
            if (tr != null && !Array.Exists(tracked, t => t == tr)) return ("«плеер пересоздан»", true);
        }
        var current = Find(manager.GetCurrentSession());
        // Показанный выбрали вручную — чужие программы не считаем, даже если они играют
        var other = current?.Playing == true && (chosen == null || tr?.Id != chosen || current.Id == chosen) ? current.S
                  : Array.Find(tracked, t => t.Playing && (tr == null || t.Id == tr.Id))?.S;
        if (other == null) return (null, false);
        var p = await other.TryGetMediaPropertiesAsync().AsTask().WaitAsync(TimeSpan.FromSeconds(3));
        if (string.IsNullOrEmpty(p.Title) || shown != null && p.Title + "|" + p.Artist == lastTrack && IsPlaying) return (null, false);
        return ($"играет «{p.Title}»", true);
    }

#if DEBUG
    // для проверки сторожа: TUNEDOCK_TEST_NOEVENTS=1 — делаем вид, что Windows не присылает события
    static readonly bool noEvents = Environment.GetEnvironmentVariable("TUNEDOCK_TEST_NOEVENTS") == "1";
#else
    static readonly bool noEvents = false;
#endif

    static int switchId;   // номер последней смены плеера: старое отложенное решение не перебивает новое

    // Windows сменила «главный» плеер (или список плееров). Между песнями встроенный YouTube Music на миг замолкает,
    // и Windows успевает назвать главным другой плеер (например, видео на паузе в Edge) — экран моргал.
    // Поэтому на плеер, который ничего не играет, переходим не сразу, а через 1,5 с, если он всё ещё главный.
    // Так же ждём, если плееров не осталось вовсе: встроенный YouTube Music при смене песни на миг закрывает свою
    // сессию и открывает новую — без ожидания на 0,2–1,3 с мелькало «ничего не играет»
    static void OnCurrentChanged()
    {
        if (noEvents) return;
        var id = ++switchId;
        try { SyncSessions(); } catch { }   // новый плеер — слушаем его до выбора, иначе его состояние неизвестно
        Tracked? next = null;
        try { next = Pick(); } catch { }   // тот же выбор, что сделает Attach
        // тот же плеер (или он же, пересозданный Windows) — ждать незачем: экран не моргнёт
        var sh = shownT;
        // Выбранный вручную плеер пропал — может, только на миг между песнями: и на играющий сразу не перескакиваем
        var lost = chosen != null && sh?.Id == chosen && next?.Id != chosen;
        if (sh != null && (lost || next == null || !next.Playing && next != sh && next.From != sh))
        {
            Later(id);
            return;
        }
        if (!Attach(false)) Later(id);
    }

    static void Later(int id) => _ = Task.Delay(1500).ContinueWith(_ => { if (id == switchId) Attach(); });

    // Какой плеер показывать: выбранный вручную; иначе главный, если играет; иначе любой играющий; иначе тот, что уже показан (если он ещё есть);
    // иначе главный или любой из той же программы. Состояние — по копиям из событий (не GetPlaybackInfo, см. Tracked)
    static Tracked? Pick()
    {
        var all = tracked;
        if (chosen is { } mine && Best(all, mine) is { } own) return own;
        var current = Find(manager!.GetCurrentSession());
        if (current?.Playing == true) return current;
        var playing = Array.Find(all, t => t.Playing);
        if (playing != null) return playing;
        var sh = shownT;
        var same = sh == null ? null : Array.Find(all, t => t == sh || t.From == sh);
        if (same != null) return same;
        var src = Source;   // запомненное имя: показанная сессия уже закрылась
        if (current != null && src != null && current.Id == src) return current;
        return Array.Find(all, t => src != null && t.Id == src) ?? current;
    }

    // Attach зовут из разных потоков (UI, события Windows, отложенная смена) — по одному
    static readonly object attachLock = new();

    // empty = false — «ничего не играет» сразу не показывать: плеер мог закрыться уже после выбора в OnCurrentChanged
    // (смена песни), тогда вернём false и подождём, как и там
    static bool Attach(bool empty = true)
    {
        lock (attachLock)
        {
            // события слушаем у всех плееров (Tracked) — здесь только выбираем, какой показывать
            try { SyncSessions(); } catch { }   // список не прочитался — выбираем из прошлого
            Tracked? t;
            try { t = Pick(); }
            catch { t = null; }   // служба Windows пропала посреди вызова — считаем, что ничего не играет
            if (t == null && shownT != null && !empty) return false;
            shownT = t;
            session = t?.S;
        }
        // вне замка: Refresh может сразу дёрнуть UI-поток (обложка собирается через Dispatcher.Invoke), а Start зовёт Attach из UI-потока — была бы взаимная блокировка
        _ = Refresh();
        return true;
    }

    // При смене песни события приходят пачкой из разных потоков — обновляем по одному, иначе потоки путают трек и обложку
    static readonly SemaphoreSlim gate = new(1, 1);

    // cover = false — перепроверка ♥: обложку не трогаем (иначе каждая перепроверка откладывала бы возврат обложки того же альбома)
    static async Task Refresh(bool media = true, bool cover = true)
    {
        // прошлое обновление зависло — пропускаем, следующее событие обновит
        if (!await gate.WaitAsync(TimeSpan.FromSeconds(3))) return;
        var trackChanged = false;
        try
        {
            var tr = shownT;   // запоминаем плеер: Attach может подменить его из другого потока
            var s = tr?.S;
            if (s == null)
            {
                rawTitle = null; Source = null; Artist = ""; Cover = null; coverBytes = Array.Empty<byte>(); IsPlaying = false;
                Duration = TimeSpan.Zero; CanSeek = CanShuffle = CanRepeat = IsEmbedded = IsSpotify = false; Liked = null;
                spotifySession = null;
            }
            else
            {
                // плеер завис — не ждём вечно, иначе gate останется занят и все следующие обновления пропадут
                var props = await s.TryGetMediaPropertiesAsync().AsTask().WaitAsync(TimeSpan.FromSeconds(3));

                // Между песнями плеер на долю секунды присылает «пустую» песню — без названия и обложки.
                // Её не показываем: держим прошлую песню до 2 с. Пусто дольше — значит, у трека правда нет названия
                var hold = false;
                if (string.IsNullOrEmpty(props.Title) && !string.IsNullOrEmpty(rawTitle))
                {
                    if (emptySince == null)
                    {
                        emptySince = Clock.Now;
                        _ = Task.Delay(2100).ContinueWith(_ => Refresh());   // проверим ещё раз, когда 2 с пройдут
                    }
                    hold = Clock.Now - emptySince < TimeSpan.FromSeconds(2);
                }
                else emptySince = null;

                var song = lastTrack;
                if (!hold) trackChanged = await UpdateTrack(props, media, cover);   // UpdateTrack сам говорит, началась ли новая песня

                // Состояние и время — копии из событий плеера (не GetPlaybackInfo/GetTimelineProperties: из-за них TuneDock падал, см. Tracked).
                // Копии ещё нет (плеер только появился) — «не играет»; через полсекунды Tracked прочитает сам и обновит экран
                var play = tr?.Play;
                var tl = tr?.Time;
                Source = s.SourceAppUserModelId;
                // У встроенных YouTube Music и Spotify (оба WebView2) Windows пишет один источник msedgewebview2 — Spotify узнаём
                // по песне в заголовке его страницы. Всё, что делается только для YouTube Music (повтор и ♥ со страницы,
                // уборка и сторож звука в PlayerWindow), на песню Spotify не действует, даже когда открыты оба.
                // Windows пишет «играет», а заголовок Spotify — «на паузе»: играет не он (та же песня в YouTube Music).
                // Та же сессия с той же песней заново решается, только когда и Windows, и заголовок Spotify говорят «играет».
                // На паузе — чья была, пока играла (иначе YouTube Music, поставленный на паузу на песне, которую Spotify играл последней,
                // стал бы «Spotify»). И когда они расходятся: на паузе заголовок Spotify меняется раньше, чем Windows пишет «пауза», —
                // тогда Spotify на всю паузу стал бы «не Spotify», и кнопки повтора и громкость ушли бы к YouTube Music
                var playingNow = play?.Playing == true;
                if ((playingNow && SpotifyWindow.TitlePlaying) || !ReferenceEquals(s, spotifySession) || lastTrack != spotifyTrack)
                    IsSpotify = Source.Contains("msedgewebview2") && SpotifyWindow.Owns(rawTitle, Artist) && (!playingNow || SpotifyWindow.TitlePlaying);
                spotifySession = play == null ? null : s;   // состояние ещё не пришло — решение не окончательное, следующий Refresh решит заново
                spotifyTrack = lastTrack;
                IsEmbedded = Source.Contains("msedgewebview2") && PlayerWindow.IsRunning && !IsSpotify;
                // Браузер (и наш встроенный YouTube Music) не сообщает Windows режим повтора и ♥ —
                // у встроенного берём их прямо со страницы, иначе кнопка повтора всегда была бы серой.
                // Читаем до IsPlaying: пока ждём страницу, полоска не должна считать время по старой позиции
                var clicks = likeClicks;
                var page = IsEmbedded ? await PlayerWindow.PageState() : default;
                // Spotify сейчас играет, а на странице YouTube Music другая песня — это Spotify, но мы его не узнали
                // (реклама или заголовок, которого мы не видели, либо заголовок ещё не сменился) — кнопки YouTube Music его не трогают.
                // Spotify на паузе — не проверяем: YouTube Music, сменив песню, пишет её на страницу чуть позже Windows, а ♥ новой песни потерялся бы
                if (IsEmbedded && SpotifyWindow.TitlePlaying && SpotifyWindow.IsRunning && page.Known && page.Title != rawTitle) { IsEmbedded = false; page = default; }
                Repeat = IsEmbedded && play?.CanRepeat != true ? page.Repeat : play?.Repeat ?? MediaPlaybackAutoRepeatMode.None;
                // ♥: играет не наш YouTube Music (или на странице другая песня — например, звук из другой программы на WebView2) — кнопки нет.
                // Страница не ответила, сердечко ещё от прошлой песни, «пустая» песня между треками или ♥ нажали, пока читали, —
                // оставляем как было: поправит перепроверка
                if (lastTrack != song) songAt = Clock.Now;
                if (!IsEmbedded) Liked = null;
                else if (page.Known && !hold && clicks == likeClicks) Liked = page.Title == rawTitle ? page.Liked : null;
                else if (!page.Known && Clock.Now - songAt > TimeSpan.FromSeconds(5)) Liked = null;   // так и не узнали — лучше без кнопки, чем с чужим состоянием
                // Новая песня: сердечко на странице переключается на неё чуть позже, чем Windows узнаёт название, — перечитаем
                if (IsEmbedded && lastTrack != song) RecheckLike();
                IsPlaying = playingNow || Sounding(tr);
                CanShuffle = play?.CanShuffle == true;
                CanRepeat = play?.CanRepeat == true;
                Shuffle = play?.ShuffleActive ?? false;

                Duration = tl == null ? TimeSpan.Zero : tl.End - tl.Start;
                position = tl?.Position ?? TimeSpan.Zero;
                // плеер пишет время обновления по часам Windows — переводим «сколько прошло» в наши часы (не пишет — значит «сейчас»)
                var age = tl != null && tl.Updated.Year > 2000 ? DateTimeOffset.Now - tl.Updated : TimeSpan.Zero;
                if (age > Duration) age = Duration;   // дольше песни — полоска и так в конце; «возраст» в годы (часы поправили после севшей батарейки) уронил бы вычитание
                positionAt = Clock.Now - (age > TimeSpan.Zero ? age : TimeSpan.Zero);
                CanSeek = play?.CanSeek == true && Duration > TimeSpan.Zero;
            }
        }
        catch { }   // плеер закрылся посреди запроса — просто ждём следующего события
        finally { gate.Release(); }
        // события — уже после Release: обработчики сами переходят в UI-поток (BeginInvoke) — их ошибки ловит DispatcherUnhandledException
        if (trackChanged) TrackChanged?.Invoke();
        Changed?.Invoke();
    }

    static DateTime? emptySince;      // с какого момента плеер присылает «пустую» песню

    // Название, исполнитель и обложка (вызывается из Refresh, внутри gate).
    // Возвращает true, если началась другая песня — Refresh сообщит о ней после Release
    static async Task<bool> UpdateTrack(GlobalSystemMediaTransportControlsSessionMediaProperties props, bool media, bool cover)
    {
        rawTitle = props.Title ?? "";
        Artist = props.Artist;

        // Новая песня: запоминаем старую обложку — браузер присылает новую на пару секунд позже
        var track = rawTitle + "|" + Artist;   // сравниваем без перевода, иначе смена языка = «новая песня»
        var newTrack = track != lastTrack;
        var changed = newTrack && lastTrack != "";   // самая первая песня — не «смена»; сообщим в конце, когда обложка уже загрузится
        if (newTrack)
        {
            staleBytes = coverBytes;
            staleUntil = Clock.Now.AddSeconds(5);
            lastTrack = track;
        }

        // Обложку перечитываем, только когда сменились данные трека (или её пока нет);
        // заменяем, только если картинка правда другая — иначе она бы мигала
        if (media || newTrack || cover && Cover == null)
        {
            try { await LoadCover(props.Thumbnail); }
            // обложка не прочиталась — остальное (пауза, время) всё равно обновляем; у той же песни старую обложку оставляем
            catch { if (newTrack) { Cover = null; coverBytes = Array.Empty<byte>(); } }
        }
        return changed;
    }

    // Какая программа играет (как её называет Windows: "Spotify.exe", "MSEdge", "Chrome"...) — для громкости только музыки
    public static string? Source { get; private set; }

    static byte[] coverBytes = Array.Empty<byte>(), staleBytes = Array.Empty<byte>();
    static DateTime staleUntil;
    static int coverCheckId;   // номер последней перепроверки обложки: каждое событие в «чужое» окно запускало свою цепочку — оставляем одну, как switchId
    static BitmapImage? decoded;   // картинка из coverBytes: держим и после «чужой» обложки, чтобы тот же альбом не собирать заново

    static async Task LoadCover(Windows.Storage.Streams.IRandomAccessStreamReference? thumb)
    {
        if (thumb == null) { Cover = null; coverBytes = Array.Empty<byte>(); return; }
        // читаем картинку не дольше 3 секунд (зависший плеер не должен блокировать обновления); исключение поймает catch в Refresh
        var data = await ReadBytes(thumb).WaitAsync(TimeSpan.FromSeconds(3));

        // Песня уже другая, а картинка ещё от прошлой — показываем пустую обложку, а не чужую.
        // На паузе браузер новую обложку не присылает вовсе, поэтому пока не играет — старую картинку чужой и считаем
        // (иначе через 5 с она «застревала» у новой песни). Минуту спустя — сдаёмся: значит, это правда тот же альбом
        var stale = Clock.Now < staleUntil || (!IsPlaying && Clock.Now < staleUntil.AddSeconds(60));
        if (stale && staleBytes.Length > 0 && data.AsSpan().SequenceEqual(staleBytes))
        {
            Cover = null;
            // вдруг это правда та же обложка (тот же альбом) — перепроверим чуть позже
            var id = ++coverCheckId;
            _ = Task.Delay(5200).ContinueWith(_ => { if (id == coverCheckId) _ = Refresh(); });
            return;
        }
        // та же картинка (или тот же альбом после «чужой» обложки) — тот же объект, фон не перерисовывается
        if (decoded != null && data.Length > 0 && data.AsSpan().SequenceEqual(coverBytes)) { Cover = decoded; return; }

        // BitmapImage — объект WPF: созданный в фоновом потоке, он заводит там свой Dispatcher со скрытым окном,
        // который никто не закрывает (утечка). Поэтому собираем картинку в UI-потоке — она маленькая, это быстро
        var img = System.Windows.Application.Current?.Dispatcher.Invoke(() =>
        {
            var b = new BitmapImage();
            b.BeginInit();
            b.CacheOption = BitmapCacheOption.OnLoad;
            // больше 300 пикселей обложка нигде не нужна — меньше памяти (по высоте, чтобы широкие картинки не размылись)
            b.DecodePixelHeight = 300;
            b.StreamSource = new MemoryStream(data);
            b.EndInit();
            b.Freeze();   // чтобы картинку можно было читать из любого потока
            return b;
        });
        if (img == null) return;   // приложение закрывается
        Cover = decoded = img;
        coverBytes = data;
    }

    // Читаем картинку целиком; общие поля не трогаем — если зависнет и мы её бросим, она ничего не испортит
    static async Task<byte[]> ReadBytes(Windows.Storage.Streams.IRandomAccessStreamReference thumb)
    {
        using var stream = (await thumb.OpenReadAsync()).AsStream();
        using var bytes = new MemoryStream();
        await stream.CopyToAsync(bytes);
        return bytes.ToArray();
    }

    // Кнопки: плеер мог закрыться, а мы ещё держим старую сессию — тогда вызов падает сразу, глушим
    static void Safe(Action a) { try { a(); } catch { } }
    public static void PlayPause()
    {
        // «Открыт», но звучит: «переключить» Windows поняла бы как «играть», и пауза не нажалась бы
        if (session is { } s) Safe(() => _ = Sounding(shownT) ? s.TryPauseAsync() : s.TryTogglePlayPauseAsync());
        else Resume.Start();   // ничего не играет — включаем прошлую песню
    }
    public static void Next() => Safe(() => _ = session?.TrySkipNextAsync());
    public static void Previous() => Safe(() => _ = session?.TrySkipPreviousAsync());
    public static void Seek(TimeSpan to) => Safe(() => _ = session?.TryChangePlaybackPositionAsync(to.Ticks));

    // Сейчас играет наш встроенный YouTube Music (у него Windows пишет источник msedgewebview2; не встроенный Spotify — см. Refresh)
    public static bool IsEmbedded { get; private set; }
    // Сейчас играет наш встроенный Spotify (источник тоже msedgewebview2). Повтора и ♥ у него нет: страницу Spotify программа не трогает
    public static bool IsSpotify { get; private set; }
    static GlobalSystemMediaTransportControlsSession? spotifySession;   // для какой сессии и песни решали «Spotify или нет» (см. Refresh)
    static string spotifyTrack = "";
    // Можно ли нажать «повтор»/«перемешать»: сам плеер умеет или играет наш встроенный YouTube Music
    public static bool ShuffleAvailable => CanShuffle || IsEmbedded;
    public static bool RepeatAvailable => CanRepeat || IsEmbedded;

    // Первая песня после запуска: Windows иногда надолго оставляет встроенный YouTube Music в состоянии «открыт», хотя музыка уже
    // звучит, — кнопка показывала «играть». Звук своей страницы мы слышим сами: звучит — значит, играет
    static bool Sounding(Tracked? t) => t?.Play?.Opened == true && IsEmbedded && PlayerWindow.Sounds;

    // Перечитать, что играет: встроенный Spotify сменил песню в заголовке страницы позже, чем Windows сообщила о ней
    public static void Recheck() => _ = Task.Run(() => Refresh(false, false));

    // В YouTube Music «перемешать» — разовое действие, состояния у него нет. Запоминаем сами:
    // «очередь сейчас перемешана». Сбрасывается, когда включили другой плейлист или песню (PlayerWindow.Play)
    public static bool ShuffledByUs { get; set; }

    public static void ToggleShuffle()
    {
        if (CanShuffle) Safe(() => _ = session?.TryChangeShuffleActiveAsync(!Shuffle));
        else
        {
            PlayerWindow.Click(".shuffle");
            ShuffledByUs = true;   // повторное нажатие перетасует ещё раз — кнопка остаётся гореть
            Changed?.Invoke();
        }
    }

    // ♥ у песни встроенного YouTube Music: true — в «Понравившихся», false — нет, null — кнопки нет (играет другой плеер)
    public static bool? Liked { get; private set; }

    static int likeCheckId;   // номер последней перепроверки ♥: новая цепочка отменяет старую, как coverCheckId
    static int likeClicks;    // сколько раз нажали ♥: ответ страницы, прочитанный до нажатия, кнопку уже не перекрашивает
    static DateTime songAt;   // когда началась текущая песня (по Clock.Now)

    // Сердечко сайт переключает на новую песню примерно через 0,6 с — первая перепроверка чуть позже
    static void RecheckLike()
    {
        var id = ++likeCheckId;
        foreach (var ms in new[] { 700, 1500, 4000 })
            _ = Task.Delay(ms).ContinueWith(_ => { if (id == likeCheckId) _ = Refresh(false, false); });
    }

    // Нажимаем сердечко на странице, кнопку перекрашиваем сразу, а что стало на странице — читаем чуть позже
    public static void ToggleLike()
    {
        if (!IsEmbedded || Liked is not bool liked) return;
        likeClicks++;
        PlayerWindow.Like(liked, RawTitle);
        Liked = !liked;
        Changed?.Invoke();
        RecheckLike();
    }

    // Выкл → весь плейлист → одна песня → выкл
    public static void CycleRepeat()
    {
        if (!CanRepeat)
        {
            // нажимаем кнопку на странице YouTube Music и через мгновение читаем, что там стало
            PlayerWindow.Click(".repeat");
            _ = Task.Delay(300).ContinueWith(_ => Refresh(false));
            return;
        }
        var next = Repeat switch
        {
            MediaPlaybackAutoRepeatMode.None => MediaPlaybackAutoRepeatMode.List,
            MediaPlaybackAutoRepeatMode.List => MediaPlaybackAutoRepeatMode.Track,
            _ => MediaPlaybackAutoRepeatMode.None
        };
        Safe(() => _ = session?.TryChangeAutoRepeatModeAsync(next));
    }
}
