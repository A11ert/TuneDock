using System.ComponentModel;
using System.Diagnostics;
using System.IO;
using System.Windows;
using Microsoft.Web.WebView2.Core;

namespace TuneDock;

// Встроенный Spotify: обычный сайт open.spotify.com в своём WebView2, как встроенный YouTube Music (PlayerWindow).
// Приложение Spotify и ключ API не нужны, работает и бесплатный аккаунт. Включается в настройках, по умолчанию выключен.
// Страницу программа НЕ трогает: никаких скриптов, чтения страницы, кликов за человека — правила Spotify запрещают автоматизацию.
// Только открываем адреса и берём то, что даёт сам WebView2 (заголовок страницы, cookie для выхода, память).
// Название, обложку и кнопки Windows получает от самого сайта (у сессии источник msedgewebview2, как у YouTube Music).
// Звук этого WebView2 не выключаем (IsMuted): тогда сессия Spotify пропадает из Windows — ни названия, ни кнопок
public partial class SpotifyWindow : Window
{
    static SpotifyWindow? instance;
    readonly Task ready;
    string first;   // страница, с которой запускаемся (песня, на которую нажали); "" — её уже открыли
    bool dead;   // WebView2 не запустился, его процесс браузера закрылся или Spotify выключили (Stop) — это окно выбрасываем

    // Свой профиль, отдельно от YouTube Music: вход в Spotify запоминается между запусками
    public static readonly string Folder = Path.Combine(YouTube.Folder, "spotify-webview");

    // Вход идёт на этих сайтах: их «новое окно» открываем здесь же, иначе вход ушёл бы в обычный браузер и Spotify о нём не узнал бы
    static readonly HashSet<string> SignInHosts = new(StringComparer.OrdinalIgnoreCase)
        { "accounts.spotify.com", "challenge.spotify.com", "accounts.google.com", "appleid.apple.com", "www.facebook.com", "m.facebook.com" };

    SpotifyWindow(string url)
    {
        first = url;
        InitializeComponent();
        StateChanged += (_, _) => { if (!dead) Memory(Parked); };   // свёрнутое окно никто не видит — как за экраном
        Settings.Changed += StopIfOff;
        Closed += (_, _) => Settings.Changed -= StopIfOff;
        MoveAway();
        Show();   // окно должно существовать, чтобы WebView2 запустился, но его не видно
        ready = Init();
    }

    async Task Init()
    {
        var env = await CoreWebView2Environment.CreateAsync(null, Folder,
            new CoreWebView2EnvironmentOptions("--autoplay-policy=no-user-gesture-required"));
        await Web.EnsureCoreWebView2Async(env);
        var core = Web.CoreWebView2;
        // Процесс браузера упал или его завершили в диспетчере задач — этот WebView2 уже не оживёт, новое окно создаст следующий Get()
        core.ProcessFailed += (_, e) =>
        {
            if (e.ProcessFailedKind == CoreWebView2ProcessFailedKind.BrowserProcessExited) dead = true;
        };
        core.NewWindowRequested += (_, e) =>
        {
            e.Handled = true;   // своё окно без адресной строки не создаём
            // Окно открыл не человек (скрипт сайта или реклама по таймеру, пока окно за экраном) — ничего не открываем:
            // у WebView2 нет блокировщика всплывающих окон, как в Edge
            if (!e.IsUserInitiated) return;
            if (!Uri.TryCreate(e.Uri, UriKind.Absolute, out var uri) || uri.Scheme is not ("https" or "http")) return;
            if (SignInHosts.Contains(uri.Host)) core.Navigate(e.Uri);
            else try { Process.Start(new ProcessStartInfo(e.Uri) { UseShellExecute = true }); } catch { }   // остальные ссылки — в обычном браузере, там видно адрес
        };
        // Окно за экраном, вопроса «Покинуть сайт?» никто не увидит, а пока на него не ответят, страница стоит — уходим без вопроса.
        // Остальные окна сайта (alert, confirm) не показываем: без ответа они так же остановили бы страницу (как в PlayerWindow)
        core.Settings.AreDefaultScriptDialogsEnabled = false;
        core.ScriptDialogOpening += (_, e) =>
        {
            if (e.Kind == CoreWebView2ScriptDialogKind.Beforeunload) e.Accept();
        };
        core.DocumentTitleChanged += (_, _) => OnTitle(core.DocumentTitle);
        // По звуку встроенные YouTube Music и Spotify не играют вместе (OnePlayer): заиграл Spotify — YouTube Music на паузу
        OnePlayer.Reset(true);
        try { core.IsDocumentPlayingAudioChanged += (_, _) => OnePlayer.Changed(true, core.IsDocumentPlayingAudio); } catch { }
        core.Navigate(first);
        Memory(Parked);
    }

    // Песня встроенного Spotify — для фоновых потоков (Media). Пока играет, Spotify пишет в заголовок страницы «Песня • Исполнитель»;
    // на паузе и при переходах заголовок другой («… | Spotify», «Spotify – Web Player») — тогда помним прошлую песню
    static volatile string? playing;
    // Заголовок прямо сейчас «Песня • Исполнитель» — Spotify играет, а не стоит на паузе
    public static volatile bool TitlePlaying;

    void OnTitle(string title)
    {
        var now = title.Contains(" • ") && !title.EndsWith("| Spotify");
        if (now == TitlePlaying && (!now || title == playing)) return;
        if (TitlePlaying && !now) OnePlayer.SpotifyTitleOff();   // поставили на паузу (или переход между песнями)
        TitlePlaying = now;
        if (now) playing = title;
        // Windows могла сообщить новую песню (или «играет») раньше, чем сменился заголовок, — тогда Media не узнал бы в ней Spotify до следующего события
        Media.Recheck();
    }

    // Песня, которую Windows видит у msedgewebview2, — из встроенного Spotify, а не из YouTube Music или другой программы на WebView2.
    // Сверяем и исполнителя: у разных песен бывает одно название («Intro», «Home»). Исполнителей Spotify может писать по-своему
    // (через запятую) — поэтому просто «есть в заголовке». Из любого потока
    public static bool Owns(string? rawTitle, string artist) =>
        IsRunning && playing is { } p && p.StartsWith((rawTitle ?? "") + " • ", StringComparison.OrdinalIgnoreCase)
        && (artist == "" || p.Contains(artist, StringComparison.OrdinalIgnoreCase));

    bool Parked => Left < -10000 || WindowState == WindowState.Minimized;   // окно за экраном или свёрнуто — страницу никто не видит

    // Страницу никто не видит — разрешаем браузеру отдать лишнюю память (кэши картинок и т.п.), музыке это не мешает (проверено: час за экраном).
    // Саму страницу, в отличие от PlayerWindow, не прячем: спрятанный Spotify не проверяли
    void Memory(bool low)
    {
        try
        {
            if (Web.CoreWebView2 != null)
                Web.CoreWebView2.MemoryUsageTargetLevel = low ? CoreWebView2MemoryUsageTargetLevel.Low : CoreWebView2MemoryUsageTargetLevel.Normal;
        }
        catch { }   // старый WebView2 Runtime без этой настройки или браузер упал — просто не экономим
    }

    static SpotifyWindow Get(string url = "https://open.spotify.com/")
    {
        // прошлый запуск WebView2 не удался или браузер закрылся — пробуем заново
        if (instance != null && (instance.ready.IsFaulted || instance.dead))
        {
            instance.dead = true;
            try { instance.Close(); } catch { }   // мёртвое окно могли уже закрыть — второй Close не нужен
            instance = null;
        }
        return instance ??= new SpotifyWindow(url);
    }

    // Дождаться запуска WebView2 (если не запустился — тут будет ошибка). url — с какой страницы запуститься, если ещё не запущен:
    // песня открывается сразу, без загрузки главной страницы перед ней
    public static Task Ready(string? url = null) => (url == null ? Get() : Get(url)).ready;

    // не запустился, закрылся или выключен — встроенного Spotify нет. Читаем поле один раз: Stop обнуляет его из UI-потока
    public static bool IsRunning => instance is { } s && !s.ready.IsFaulted && !s.dead;

    // Все процессы встроенного Spotify (звук идёт из одного из них) — для громкости только музыки. Только из UI-потока
    public static HashSet<int> ProcessIds()
    {
        try
        {
            var env = instance?.Web.CoreWebView2?.Environment;
            return env == null ? new() : env.GetProcessInfos().Select(p => p.ProcessId).ToHashSet();
        }
        catch { return new(); }   // WebView2 закрылся посреди запроса
    }

    // Выйти из Spotify внутри программы: стираем весь профиль — cookie и всё, что сайт хранит (и Google/Apple/Facebook, если входили через них).
    // Папку можно стереть только у закрытого браузера, поэтому Spotify закрываем (музыка при выходе всё равно остановилась бы).
    // Браузер на ~600 МБ ради выхода не запускаем; следующий запуск из «Моей музыки» откроет Spotify уже без входа
    public static async void SignOut()
    {
        Stop();
        playing = null; TitlePlaying = false;
        // закрытый браузер ещё секунду-две выходит и держит файлы — ждём его
        for (var i = 0; i < 10; i++)
            try { if (Directory.Exists(Folder)) Directory.Delete(Folder, true); return; }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException) { await Task.Delay(500); }
        // Файлы так и не отпустили — стираем данные сайта через сам браузер и снова закрываем его
        try { var s = Get(); await s.ready; await s.Web.CoreWebView2.Profile.ClearBrowsingDataAsync(); }
        catch { }   // WebView2 не запустился — и входа в нём нет
        Stop();
    }

    // Встроенный Spotify выключили в настройках — закрываем по-настоящему
    void StopIfOff()
    {
        if (!Settings.Current.SpotifyPlayer && instance == this) Stop();
    }

    // Закрыть по-настоящему: музыка останавливается, браузер Spotify уходит из памяти. Профиль (вход) остаётся
    public static void Stop()
    {
        var s = instance;
        if (s == null) return;
        instance = null;
        playing = null; TitlePlaying = false;
        OnePlayer.Reset(true);   // замолчал насовсем — следующий запуск начнёт с чистого листа
        s.dead = true;   // OnClosing больше не прячет окно
        try { s.Web.Dispose(); } catch { }   // освобождаем WebView2 сразу, а не при выходе из программы: процесс браузера закроется, музыка смолкнет
        try { s.Close(); } catch { }
    }

    // Открыть страницу песни или плейлиста, не показывая окно: сайт сам начинает играть. false — в Spotify здесь не вошли
    // (вход в настройках — только для списка плейлистов, он в обычном браузере; этот WebView2 о нём не знает)
    public static async Task<bool> Play(string url)
    {
        var s = Get();
        await s.ready;
        var core = s.Web.CoreWebView2;
        var signedIn = (await core.CookieManager.GetCookiesAsync("https://open.spotify.com")).Any(c => c.Name == "sp_dc");   // есть у всех, кто вошёл
        if (s.first != url) core.Navigate(url);   // с неё и запустились — уже открыта
        s.first = "";
        return signedIn;
    }

    // Показать Spotify (войти, выбрать музыку)
    public static void Open()
    {
        var s = Get();
        var area = SystemParameters.WorkArea;
        s.WindowState = WindowState.Normal;   // свёрнутое окно Activate() не разворачивает
        s.Width = Math.Min(1100, area.Width);   // на маленьком экране окно не уходит за край
        s.Height = Math.Min(740, area.Height);
        s.Left = area.Left + (area.Width - s.Width) / 2;
        s.Top = area.Top + (area.Height - s.Height) / 2;
        s.WindowStyle = WindowStyle.SingleBorderWindow;   // обычное окно с рамкой, пока его видно
        s.ShowInTaskbar = true;
        s.Memory(false);
        s.Activate();
    }

    // Убрать за край экрана: музыка продолжает играть
    void MoveAway()
    {
        WindowState = WindowState.Normal;   // развёрнутое/свёрнутое окно игнорирует Left/Top
        Left = -20000;
        Top = 0;
        ShowInTaskbar = false;
        WindowStyle = WindowStyle.ToolWindow;   // tool window не показывается в Alt+Tab
        Memory(true);   // до запуска WebView2 (вызов из конструктора) ничего не делает
    }

    // Крестик не закрывает окно, а прячет его (иначе музыка остановится). По-настоящему — при выходе из программы и в Stop
    protected override void OnClosing(CancelEventArgs e)
    {
        if (PlayerWindow.Quitting || dead) return;
        e.Cancel = true;
        MoveAway();
        // окно уехало за экран, но осталось активным: клавиши шли бы в спрятанный Spotify. Прячем на миг — Windows отдаёт фокус
        // окну под нами; показываем снова без фокуса (ShowActivated=False), музыка играет дальше (как в PlayerWindow)
        Dispatcher.BeginInvoke(() => { Hide(); Show(); });
    }
}
