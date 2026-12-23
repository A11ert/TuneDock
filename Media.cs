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
    public static string Title => rawTitle == null ? Loc.T("NothingPlaying") : rawTitle == "" ? Loc.T("Untitled") : rawTitle;
    public static bool HasPlayer => rawTitle != null;   // есть ли плеер/песня (а не «ничего не играет»)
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
            manager.CurrentSessionChanged += (_, _) => OnCurrentChanged();
            manager.SessionsChanged += (_, _) => OnCurrentChanged();   // плеер закрылся/открылся, а «главный» не сменился — иначе висел бы старый трек
        }
        catch (Exception e) { App.Log(e); }
        Attach();
        watch = new System.Threading.Timer(_ => Watch(), null, 2000, 2000);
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
            misses = 0; missKey = null; fixedKey = key;
            if (watchLogs++ < 3)   // чтобы было видно, что события Windows пропадают, но журнал не засорять
                App.Log(new Exception($"Песня на экране не обновилась сама: показано «{rawTitle}»{(IsPlaying ? ", играет" : "")}, у Windows {key} — обновили"));
            if (fix) Attach(); else _ = Refresh();
        }
        catch (TimeoutException) { watchPause = Clock.Now.AddSeconds(30); }   // служба Windows подвисла — не засыпаем её запросами
        catch { }
        finally { watching = 0; }
    }

    // Чем показанное расходится с Windows: null — ничем; иначе описание и что делать (true — подключиться заново, false — перечитать)
    static async Task<(string?, bool)> Mismatch()
    {
        var shown = session;
        if (shown != null)
        {
            // показанный плеер: живой ли и не пропустили ли мы его собственные события
            GlobalSystemMediaTransportControlsSessionMediaProperties props;
            bool playing;
            try
            {
                playing = shown.GetPlaybackInfo().PlaybackStatus == GlobalSystemMediaTransportControlsSessionPlaybackStatus.Playing;
                props = await shown.TryGetMediaPropertiesAsync().AsTask().WaitAsync(TimeSpan.FromSeconds(3));
            }
            catch (TimeoutException) { throw; }
            catch { return ("«плеер закрылся»", true); }   // сессия закрыта — чтение из неё падает
            var song = props.Title + "|" + props.Artist;
            if (!string.IsNullOrEmpty(props.Title) && song != lastTrack) return ($"«{props.Title}»{(playing ? ", играет" : "")}", false);   // «пустую» между песнями не считаем
            if (playing != IsPlaying) return ($"«{props.Title}»{(playing ? ", играет" : ", пауза")}", false);
            if (playing) return (null, false);   // показанный играет и всё совпадает — другие плееры не трогаем
        }
        // Показанный стоит (или его нет). Другая играющая песня считается, только если её считает главной сама Windows
        // или она из той же программы (плеер сменил сессию): иначе после паузы виджет перескакивал бы на чужое видео в браузере
        var current = manager!.GetCurrentSession();
        var other = current != null && IsPlayingNow(current) ? current
                  : manager.GetSessions().FirstOrDefault(s => IsPlayingNow(s) && (shown == null || s.SourceAppUserModelId == shown.SourceAppUserModelId));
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
        GlobalSystemMediaTransportControlsSession? next = null;
        try { next = Pick(); } catch { }   // тот же выбор, что сделает Attach
        if (session != null && (next == null || !IsPlayingNow(next)))
        {
            _ = Task.Delay(1500).ContinueWith(_ => { if (id == switchId) Attach(); });
            return;
        }
        Attach();
    }

    static bool IsPlayingNow(GlobalSystemMediaTransportControlsSession s)
    {
        try { return s.GetPlaybackInfo().PlaybackStatus == GlobalSystemMediaTransportControlsSessionPlaybackStatus.Playing; }
        catch { return false; }
    }

    // Какой плеер показывать: главный, если играет; иначе любой играющий; иначе тот, что уже показан (если он ещё есть)
    static GlobalSystemMediaTransportControlsSession? Pick()
    {
        var current = manager!.GetCurrentSession();
        if (current != null && IsPlayingNow(current)) return current;
        var all = manager.GetSessions();
        var playing = all.FirstOrDefault(IsPlayingNow);
        if (playing != null) return playing;
        var shown = Source;   // запомненное имя: старая сессия могла уже закрыться, и чтение из неё падает
        // У встроенных YouTube Music и Spotify одно имя (msedgewebview2): из двух на паузе берём главную у Windows — обычно ту, что играла последней
        if (current != null && shown != null && current.SourceAppUserModelId == shown) return current;
        return all.FirstOrDefault(s => shown != null && s.SourceAppUserModelId == shown) ?? current;
    }

    // Attach зовут из разных потоков (UI, события Windows, отложенная смена) — по одному, иначе подписка удваивается
    static readonly object attachLock = new();

    static void Attach()
    {
        lock (attachLock)
        {
            if (session != null)
            {
                // старый плеер мог уже закрыться — тогда отписка падает, это не страшно
                try
                {
                    session.MediaPropertiesChanged -= OnMedia;
                    session.PlaybackInfoChanged -= OnPlayback;
                    session.TimelinePropertiesChanged -= OnTimeline;
                }
                catch { }
            }
            try
            {
                session = Pick();
                if (session != null)
                {
                    session.MediaPropertiesChanged += OnMedia;
                    session.PlaybackInfoChanged += OnPlayback;
                    session.TimelinePropertiesChanged += OnTimeline;
                }
            }
            catch { session = null; }   // служба Windows пропала посреди вызова — считаем, что ничего не играет
        }
        // вне замка: Refresh может сразу дёрнуть UI-поток (обложка собирается через Dispatcher.Invoke), а Start зовёт Attach из UI-потока — была бы взаимная блокировка
        _ = Refresh();
    }

    // Пауза и время не меняют обложку — её перечитываем только на событие «сменились данные трека»
    static void OnMedia(GlobalSystemMediaTransportControlsSession s, MediaPropertiesChangedEventArgs e) { if (!noEvents) _ = Refresh(true); }
    static void OnPlayback(GlobalSystemMediaTransportControlsSession s, PlaybackInfoChangedEventArgs e) { if (!noEvents) _ = Refresh(false); }
    static void OnTimeline(GlobalSystemMediaTransportControlsSession s, TimelinePropertiesChangedEventArgs e) { if (!noEvents) _ = Refresh(false); }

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
            var s = session;   // запоминаем сессию: Attach может подменить её из другого потока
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

                var info = s.GetPlaybackInfo();
                Source = s.SourceAppUserModelId;
                // У встроенных YouTube Music и Spotify (оба WebView2) Windows пишет один источник msedgewebview2 — Spotify узнаём
                // по песне в заголовке его страницы. Всё, что делается только для YouTube Music (повтор и ♥ со страницы,
                // уборка и сторож звука в PlayerWindow), на песню Spotify не действует, даже когда открыты оба.
                // Windows пишет «играет», а заголовок Spotify — «на паузе»: играет не он (та же песня в YouTube Music).
                // Та же сессия с той же песней заново решается, только когда и Windows, и заголовок Spotify говорят «играет».
                // На паузе — чья была, пока играла (иначе YouTube Music, поставленный на паузу на песне, которую Spotify играл последней,
                // стал бы «Spotify»). И когда они расходятся: на паузе заголовок Spotify меняется раньше, чем Windows пишет «пауза», —
                // тогда Spotify на всю паузу стал бы «не Spotify», и кнопки повтора и громкость ушли бы к YouTube Music
                var playingNow = info.PlaybackStatus == GlobalSystemMediaTransportControlsSessionPlaybackStatus.Playing;
                if ((playingNow && SpotifyWindow.TitlePlaying) || !ReferenceEquals(s, spotifySession) || lastTrack != spotifyTrack)
                    IsSpotify = Source.Contains("msedgewebview2") && SpotifyWindow.Owns(rawTitle, Artist) && (!playingNow || SpotifyWindow.TitlePlaying);
                spotifySession = s; spotifyTrack = lastTrack;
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
                Repeat = IsEmbedded && !info.Controls.IsRepeatEnabled ? page.Repeat : info.AutoRepeatMode ?? MediaPlaybackAutoRepeatMode.None;
                // ♥: играет не наш YouTube Music (или на странице другая песня — например, звук из другой программы на WebView2) — кнопки нет.
                // Страница не ответила, сердечко ещё от прошлой песни, «пустая» песня между треками или ♥ нажали, пока читали, —
                // оставляем как было: поправит перепроверка
                if (lastTrack != song) songAt = Clock.Now;
                if (!IsEmbedded) Liked = null;
                else if (page.Known && !hold && clicks == likeClicks) Liked = page.Title == rawTitle ? page.Liked : null;
                else if (!page.Known && Clock.Now - songAt > TimeSpan.FromSeconds(5)) Liked = null;   // так и не узнали — лучше без кнопки, чем с чужим состоянием
                // Новая песня: сердечко на странице переключается на неё чуть позже, чем Windows узнаёт название, — перечитаем
                if (IsEmbedded && lastTrack != song) RecheckLike();
                IsPlaying = info.PlaybackStatus == GlobalSystemMediaTransportControlsSessionPlaybackStatus.Playing;
                CanShuffle = info.Controls.IsShuffleEnabled;
                CanRepeat = info.Controls.IsRepeatEnabled;
                Shuffle = info.IsShuffleActive ?? false;

                var time = s.GetTimelineProperties();
                Duration = time.EndTime - time.StartTime;
                position = time.Position;
                // плеер пишет время обновления по часам Windows — переводим «сколько прошло» в наши часы (не пишет — значит «сейчас»)
                var age = time.LastUpdatedTime.Year > 2000 ? DateTimeOffset.Now - time.LastUpdatedTime : TimeSpan.Zero;
                if (age > Duration) age = Duration;   // дольше песни — полоска и так в конце; «возраст» в годы (часы поправили после севшей батарейки) уронил бы вычитание
                positionAt = Clock.Now - (age > TimeSpan.Zero ? age : TimeSpan.Zero);
                CanSeek = info.Controls.IsPlaybackPositionEnabled && Duration > TimeSpan.Zero;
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
    public static void PlayPause() => Safe(() => _ = session?.TryTogglePlayPauseAsync());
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
