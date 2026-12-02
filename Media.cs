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
    public static string Artist { get; private set; } = "";
    public static BitmapImage? Cover { get; private set; }
    public static bool IsPlaying { get; private set; }

    // Перемотка
    public static TimeSpan Duration { get; private set; }
    public static bool CanSeek { get; private set; }
    static TimeSpan position;
    static long positionTick;

    // Повтор и перемешивание (умеют не все плееры — браузеры, например, нет)
    public static bool CanShuffle { get; private set; }
    public static bool CanRepeat { get; private set; }
    public static bool Shuffle { get; private set; }
    public static MediaPlaybackAutoRepeatMode Repeat { get; private set; }

    public static event Action? Changed;        // любая смена (из фонового потока)
    public static event Action? TrackChanged;   // началась другая песня

    // Плеер присылает позицию редко, поэтому досчитываем сами, пока играет (монотонные часы не боятся скачков времени)
    public static TimeSpan Position
    {
        get
        {
            if (!IsPlaying) return position < TimeSpan.Zero ? TimeSpan.Zero : position;
            var now = position + TimeSpan.FromMilliseconds(Environment.TickCount64 - positionTick);
            if (now < TimeSpan.Zero) return TimeSpan.Zero;
            return Duration > TimeSpan.Zero && now > Duration ? Duration : now;
        }
    }

    public static async Task Start()
    {
        // При автозапуске (сразу после входа в Windows) служба «что играет» может быть ещё не готова — пробуем несколько раз
        for (var i = 0; i < 5 && manager == null; i++)
        {
            try { manager = await GlobalSystemMediaTransportControlsSessionManager.RequestAsync(); }
            catch { await Task.Delay(3000); }
        }
        // так и не дала доступ (например, Windows N без службы) — плеер просто покажет «ничего не играет»
        if (manager == null) return;
        try
        {
            manager.CurrentSessionChanged += (_, _) => OnCurrentChanged();
            manager.SessionsChanged += (_, _) => OnCurrentChanged();   // плеер закрылся/открылся, а «главный» не сменился — иначе висел бы старый трек
        }
        catch { }
        Attach();
    }

    static int switchId;   // номер последней смены плеера: старое отложенное решение не перебивает новое

    // Windows сменила «главный» плеер (или список плееров). Между песнями встроенный YouTube Music на миг замолкает,
    // и Windows успевает назвать главным другой плеер (например, видео на паузе в Edge) — экран моргал.
    // Поэтому на плеер, который ничего не играет, переходим не сразу, а через 1,5 с, если он всё ещё главный.
    // Так же ждём, если плееров не осталось вовсе: встроенный YouTube Music при смене песни на миг закрывает свою
    // сессию и открывает новую — без ожидания на 0,2–1,3 с мелькало «ничего не играет»
    static void OnCurrentChanged()
    {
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
        // вне замка: Refresh может сразу дёрнуть UI-поток (Dispatcher.Invoke), а Start зовёт Attach из UI-потока — была бы взаимная блокировка
        _ = Refresh();
    }

    // Пауза и время не меняют обложку — её перечитываем только на событие «сменились данные трека»
    static void OnMedia(GlobalSystemMediaTransportControlsSession s, MediaPropertiesChangedEventArgs e) => _ = Refresh(true);
    static void OnPlayback(GlobalSystemMediaTransportControlsSession s, PlaybackInfoChangedEventArgs e) => _ = Refresh(false);
    static void OnTimeline(GlobalSystemMediaTransportControlsSession s, TimelinePropertiesChangedEventArgs e) => _ = Refresh(false);

    // При смене песни события приходят пачкой из разных потоков — обновляем по одному, иначе потоки путают трек и обложку
    static readonly SemaphoreSlim gate = new(1, 1);

    static async Task Refresh(bool media = true)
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
                Duration = TimeSpan.Zero; position = TimeSpan.Zero; emptySinceTick = null;
                CanSeek = CanShuffle = CanRepeat = IsEmbedded = false;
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
                    if (emptySinceTick == null)
                    {
                        emptySinceTick = Environment.TickCount64;
                        _ = Task.Delay(2100).ContinueWith(_ => Refresh());   // проверим ещё раз, когда 2 с пройдут
                    }
                    hold = Environment.TickCount64 - emptySinceTick.Value < 2000;
                }
                else emptySinceTick = null;

                if (!hold) trackChanged = await UpdateTrack(props, media);   // UpdateTrack сам говорит, началась ли новая песня

                var info = s.GetPlaybackInfo();
                Source = s.SourceAppUserModelId;
                IsEmbedded = Source.Contains("msedgewebview2") && PlayerWindow.IsRunning;
                // Браузер (и наш встроенный YouTube Music) не сообщает Windows режим повтора —
                // у встроенного берём его прямо со страницы, иначе кнопка всегда была бы серой.
                // Читаем до IsPlaying: пока ждём страницу, полоска не должна считать время по старой позиции
                Repeat = IsEmbedded && !info.Controls.IsRepeatEnabled
                    ? await PlayerWindow.RepeatMode()
                    : info.AutoRepeatMode ?? MediaPlaybackAutoRepeatMode.None;
                IsPlaying = info.PlaybackStatus == GlobalSystemMediaTransportControlsSessionPlaybackStatus.Playing;
                CanShuffle = info.Controls.IsShuffleEnabled;
                CanRepeat = info.Controls.IsRepeatEnabled;
                Shuffle = info.IsShuffleActive ?? false;

                var time = s.GetTimelineProperties();
                Duration = time.EndTime - time.StartTime;
                // некоторые плееры не пишут время обновления — тогда считаем от текущего момента
                var elapsed = IsPlaying && time.LastUpdatedTime.Year > 2000
                    ? DateTimeOffset.Now - time.LastUpdatedTime
                    : TimeSpan.Zero;
                if (elapsed < TimeSpan.Zero) elapsed = TimeSpan.Zero;
                position = time.Position + elapsed;
                positionTick = Environment.TickCount64;
                CanSeek = info.Controls.IsPlaybackPositionEnabled && Duration > TimeSpan.Zero;
            }
        }
        catch { }   // плеер закрылся посреди запроса — просто ждём следующего события
        finally { gate.Release(); }
        // события — уже после Release: обработчики ждут UI-поток (Dispatcher.Invoke)
        if (trackChanged) TrackChanged?.Invoke();
        Changed?.Invoke();
    }

    static long? emptySinceTick;      // с какого момента плеер присылает «пустую» песню

    // Название, исполнитель и обложка (вызывается из Refresh, внутри gate).
    // Возвращает true, если началась другая песня — Refresh сообщит о ней после Release
    static async Task<bool> UpdateTrack(GlobalSystemMediaTransportControlsSessionMediaProperties props, bool media)
    {
        rawTitle = props.Title ?? "";
        Artist = props.Artist ?? "";

        // Новая песня: запоминаем старую обложку — браузер присылает новую на пару секунд позже
        var track = rawTitle + "|" + Artist;   // сравниваем без перевода, иначе смена языка = «новая песня»
        var newTrack = track != lastTrack;
        var changed = newTrack && lastTrack != "";   // самая первая песня — не «смена»; сообщим в конце, когда обложка уже загрузится
        if (newTrack)
        {
            staleBytes = coverBytes;
            staleUntilTick = Environment.TickCount64 + 5000;
            lastTrack = track;
        }

        // Обложку перечитываем, только когда сменились данные трека (или её пока нет);
        // заменяем, только если картинка правда другая — иначе она бы мигала
        if (media || newTrack || Cover == null)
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
    static long staleUntilTick;

    static async Task LoadCover(Windows.Storage.Streams.IRandomAccessStreamReference? thumb)
    {
        if (thumb == null) { Cover = null; coverBytes = Array.Empty<byte>(); return; }
        // читаем картинку не дольше 3 секунд (зависший плеер не должен блокировать обновления); исключение поймает catch в Refresh
        var data = await ReadBytes(thumb).WaitAsync(TimeSpan.FromSeconds(3));

        // Песня уже другая, а картинка ещё от прошлой — показываем пустую обложку, а не чужую.
        // На паузе браузер новую обложку не присылает вовсе, поэтому пока не играет — старую картинку чужой и считаем
        // (иначе через 5 с она «застревала» у новой песни). Минуту спустя — сдаёмся: значит, это правда тот же альбом
        var nowTick = Environment.TickCount64;
        var stale = nowTick < staleUntilTick || (!IsPlaying && nowTick < staleUntilTick + 60_000);
        if (stale && staleBytes.Length > 0 && data.AsSpan().SequenceEqual(staleBytes))
        {
            Cover = null;
            // вдруг это правда та же обложка (тот же альбом) — перепроверим чуть позже
            _ = Task.Delay(5200).ContinueWith(_ => Refresh());
            return;
        }
        if (Cover != null && data.AsSpan().SequenceEqual(coverBytes)) return;   // та же картинка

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
        Cover = img;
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

    // Можно ли нажать «повтор»/«перемешать»: сам плеер умеет или играет наш встроенный YouTube Music
    // Сейчас играет наш встроенный YouTube Music (у него Windows пишет источник msedgewebview2)
    public static bool IsEmbedded { get; private set; }
    public static bool ShuffleAvailable => CanShuffle || IsEmbedded;
    public static bool RepeatAvailable => CanRepeat || IsEmbedded;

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
