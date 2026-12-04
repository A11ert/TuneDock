using System.ComponentModel;
using System.Diagnostics;
using System.IO;
using System.Windows;
using Microsoft.Web.WebView2.Core;

namespace TuneDock;

// Встроенный YouTube Music: музыка играет внутри программы, а не во вкладке браузера
public partial class PlayerWindow : Window
{
    static PlayerWindow? instance;
    readonly Task ready;

    PlayerWindow()
    {
        InitializeComponent();
        // Свёрнутое окно WebView2 не замечает (он дочернее окно, IsVisible остаётся true) и рисует страницу дальше — прячем её, как за экраном.
        // Окно за экраном (Left < -10000) не трогаем: там страницу прячут/показывают Init, Play, KickPlay и Tidy (раз в 5 минут на секунду).
        // Прячем, только если встроенный плеер уже играл (его сессия в Windows есть): спрятанная страница, которая ни разу
        // не играла, музыку не загрузит — кликнули песню на странице и сразу свернули, а она так и не пошла бы
        StateChanged += (_, _) => { if (!dead && Left > -10000 && Web.CoreWebView2 != null) HidePage(WindowState == WindowState.Minimized && Media.IsEmbedded); };
        tidy.Tick += (_, _) => Tidy();
        Closed += (_, _) => { closed = true; tidy.Stop(); };
        MoveAway();
        Show();   // окно должно существовать, чтобы WebView2 запустился, но его не видно
        ready = Init();
    }

    async Task Init()
    {
        // Отдельный профиль программы: вход в YouTube Music запоминается между запусками
        var env = await CoreWebView2Environment.CreateAsync(null,
            Path.Combine(YouTube.Folder, "webview"),
            new CoreWebView2EnvironmentOptions("--autoplay-policy=no-user-gesture-required"));
        await Web.EnsureCoreWebView2Async(env);
        // Процесс браузера упал или его завершили в диспетчере задач — этот WebView2 уже не оживёт.
        // Web здесь не трогаем (он уже закрыт), новый плеер создаст следующий Get()
        Web.CoreWebView2.ProcessFailed += (_, e) =>
        {
            if (e.ProcessFailedKind == CoreWebView2ProcessFailedKind.BrowserProcessExited) dead = true;
        };
        // Ссылки «в новом окне» открываем в обычном браузере — там видно адрес сайта
        Web.CoreWebView2.NewWindowRequested += (_, e) =>
        {
            e.Handled = true;   // своё окно без адресной строки не создаём
            if (e.Uri.StartsWith("https://") || e.Uri.StartsWith("http://"))
                try { Process.Start(new ProcessStartInfo(e.Uri) { UseShellExecute = true }); } catch { }
        };
        Web.CoreWebView2.Navigate("https://music.youtube.com/");
        if (Left < -10000) HidePage(true);   // окно за экраном — страницу не рисуем
        tidy.Start();
    }

    // YouTube Music убирает со страницы старые песни, только когда страницу видно (уборку откладывает до следующего кадра),
    // а спрятанная страница кадров не рисует: каждая песня оставляла ~7 тыс. элементов, за 4 часа музыки набегало 2 ГБ.
    // Раз в 5 минут «показываем» спрятанную страницу на секунду — окно всё равно за экраном или свёрнуто, а уборка проходит
    readonly System.Windows.Threading.DispatcherTimer tidy = new() { Interval = TimeSpan.FromMinutes(5) };
    bool closed;
    int pageChanges;   // сколько раз показывали / прятали страницу: пока она «показана» для уборки, её мог показать кто-то ещё

    async void Tidy()
    {
        try
        {
            // страницу и так видно — уборка идёт сама. Встроенный плеер не играл (его сессии в Windows нет) — убирать нечего,
            // а показ запустил бы песню, которая застряла в спрятанной странице (нажали песню и сразу закрыли окно), через несколько минут сам
            if (dead || closed || Web.CoreWebView2 == null || Web.Visibility == Visibility.Visible || !Media.IsEmbedded) return;
            HidePage(false);
            var mine = pageChanges;
            await Task.Delay(1000);
            // за эту секунду страницу никто не трогал (не включили песню, не открыли окно) — прячем обратно
            if (!dead && !closed && pageChanges == mine) HidePage(true);
        }
        catch { }   // браузер плеера упал (CoreWebView2 бросает) — убирать нечего
    }

    // Спрятать / показать страницу: спрятанную страницу браузер не рисует, а музыка играет дальше
    // Спрятанной странице ещё и разрешаем отдать лишнюю память (браузер выгружает кэши картинок и т.п.) — музыке это не мешает
    void HidePage(bool hidden)
    {
        pageChanges++;
        Web.Visibility = hidden ? Visibility.Hidden : Visibility.Visible;
        try
        {
            if (Web.CoreWebView2 != null)
                Web.CoreWebView2.MemoryUsageTargetLevel = hidden ? CoreWebView2MemoryUsageTargetLevel.Low : CoreWebView2MemoryUsageTargetLevel.Normal;
        }
        catch { }   // старый WebView2 Runtime без этой настройки — просто не экономим
    }

    // Вошёл ли пользователь в YouTube Music внутри программы (у вошедших есть cookie SAPISID)
    public static async Task<bool> IsSignedIn() => YouTube.Sapisid(await Cookies()) != null;

    // Cookie YouTube Music из встроенного плеера (имя → значение). Браузером управляем только из UI-потока
    public static async Task<Dictionary<string, string>> Cookies()
    {
        var p = Get();
        await p.ready;
        return await p.Dispatcher.InvokeAsync(async () =>
        {
            var list = await p.Web.CoreWebView2.CookieManager.GetCookiesAsync("https://music.youtube.com");
            var result = new Dictionary<string, string>();
            foreach (var c in list) result.TryAdd(c.Name, c.Value);   // одинаковые имена с разных доменов — берём первое
            return result;
        }).Task.Unwrap();
    }

    // Выйти из YouTube Music внутри программы: стираем cookie и перезагружаем страницу
    public static async void SignOut()
    {
        account = null;   // вышли — номер входа и бренд-аккаунт прошлого аккаунта больше не годятся; страницу нового входа снова ждём
        try
        {
            var p = Get();   // плеер ещё не запускался — запускаем, иначе cookie останутся в его профиле
            await p.ready;
            p.Web.CoreWebView2.CookieManager.DeleteAllCookies();
            p.Web.CoreWebView2.Navigate("https://music.youtube.com/");
        }
        catch { }   // WebView2 не запустился — и входа в нём нет
    }

    static int playId;   // номер последнего запуска: старые «пинки» не трогают новую песню

    // Иногда браузер не запускает музыку сам — «пинаем» плеер через пару секунд после загрузки
    async Task KickPlay(int id)
    {
        foreach (var wait in new[] { 2500, 3000 })
        {
            await Task.Delay(wait);
            if (id != playId) return;   // уже включили другое — этот пинок устарел
            // пинаем, только если песня ещё не начиналась (а не если её поставили на паузу).
            // Песня уже идёт сама — сразу снова не рисуем страницу; не началась — пинаем и ждём дальше, как раньше
            // (проверяем ДО пинка: после v.play() paused сразу false, и страница спряталась бы раньше, чем музыка пошла)
            var playing = await Web.CoreWebView2.ExecuteScriptAsync(
                "(() => { const v = document.querySelector('video'); if (v && v.paused && v.currentTime < 1) { v.play(); return false; } return !!v; })()");
            if (playing == "true")
            {
                // за экраном или свёрнуто — не рисуем; открытое окно страницу показывает, спрячет MoveAway
                if (id == playId && (Left < -10000 || WindowState == WindowState.Minimized)) HidePage(true);
                return;
            }
        }
        // Музыка пошла (или уже играла и её поставили на паузу) и окно за экраном — снова не рисуем страницу.
        // Ещё не начиналась (медленно грузится, нет сети) — проверяем снова: первые ~2 минуты каждые 5 с, потом каждые 30 с,
        // пока не пойдёт музыка, не включат другое или не откроют окно. Ошибка скрипта = браузер закрылся, тогда прятать нечего.
        // Сами по времени не прячем: спрятанная страница, которая ни разу не играла, музыку не загрузит (кнопка Play в мини не сработала бы)
        for (int i = 0; ; i++)
        {
            var started = await Web.CoreWebView2.ExecuteScriptAsync(
                "(() => { const v = document.querySelector('video'); return !!(v && (!v.paused || v.currentTime > 0)); })()");
            if (id != playId || (Left > -10000 && WindowState != WindowState.Minimized) || dead) return;   // пока ждали ответ, включили другое, окно открыли (не свёрнутым) или браузер плеера закрылся
            if (started == "true") { HidePage(true); return; }
            await Task.Delay(i < 24 ? 5000 : 30000);
        }
    }

    bool dead;   // WebView2 не запустился или его процесс браузера закрылся — это окно выбрасываем

    static PlayerWindow Get()
    {
        // прошлый запуск WebView2 не удался (старый процесс ещё не закрылся, только что поставили WebView2)
        // или браузер плеера закрылся — пробуем заново
        if (instance != null && (instance.ready.IsFaulted || instance.dead))
        {
            instance.dead = true;
            try { instance.Close(); } catch { }   // мёртвое окно могли уже закрыть крестиком — второй Close не нужен
            instance = null;
        }
        return instance ??= new PlayerWindow();
    }

    // Все процессы встроенного плеера (звук идёт из одного из них) — для громкости только музыки. Только из UI-потока
    public static HashSet<int> ProcessIds()
    {
        try
        {
            var env = instance?.Web.CoreWebView2?.Environment;
            return env == null ? new() : env.GetProcessInfos().Select(p => p.ProcessId).ToHashSet();
        }
        catch { return new(); }   // WebView2 закрылся посреди запроса
    }

    // не запустился или закрылся — считаем, что встроенного плеера нет (кнопки повтора/перемешать не шлём в пустоту)
    public static bool IsRunning => instance != null && !instance.ready.IsFaulted && !instance.dead;

    // Окно YouTube Music сейчас на экране (Open), а не за краем (MoveAway прячет его из панели задач)
    public static bool Shown => instance is { IsVisible: true, ShowInTaskbar: true };

    // Нажать кнопку в плеере YouTube Music (повтор / перемешать) — Windows этого не умеет за браузер
    // Режим повтора на странице YouTube Music: у панели плеера есть атрибут repeat-mode = NONE / ALL / ONE.
    // Браузер не передаёт его в Windows, поэтому читаем сами. Страницей можно управлять только из UI-потока
    public static async Task<Windows.Media.MediaPlaybackAutoRepeatMode> RepeatMode()
    {
        try
        {
            var p = instance;
            if (p == null) return Windows.Media.MediaPlaybackAutoRepeatMode.None;
            // Всё, что касается браузера (даже проверка «запущен ли»), — только внутри UI-потока:
            // из другого потока Windows отвечает ошибкой, и повтор всегда читался как «выкл»
            var mode = await p.Dispatcher.InvokeAsync(() => p.Web.CoreWebView2 == null
                    ? Task.FromResult("null")
                    : p.Web.CoreWebView2.ExecuteScriptAsync(
                        "document.querySelector('ytmusic-player-bar')?.getAttribute('repeat-mode')"))
                .Task.Unwrap().WaitAsync(TimeSpan.FromSeconds(1));
            return mode switch
            {
                "\"ALL\"" => Windows.Media.MediaPlaybackAutoRepeatMode.List,
                "\"ONE\"" => Windows.Media.MediaPlaybackAutoRepeatMode.Track,
                _ => Windows.Media.MediaPlaybackAutoRepeatMode.None
            };
        }
        catch { return Windows.Media.MediaPlaybackAutoRepeatMode.None; }   // страница не ответила — считаем «выкл»
    }

    // Какой аккаунт выбран на странице: номер входа (SESSION_INDEX) и бренд-аккаунт (DELEGATED_SESSION_ID).
    // Страница шлёт их в каждом запросе — без них сайт отдаёт библиотеку основного аккаунта.
    // Страница не ответила (грузится, открыт вход Google) — берём прошлый ответ
    static (string Index, string PageId)? account;   // null — ещё не узнали: после запуска/входа страница ещё грузится
    public static async Task<(string Index, string PageId)> Account()
    {
        try
        {
            var p = Get();
            await p.ready;
            // ready — это только «начали открывать сайт»; ytcfg появится, когда страница загрузится.
            // Не дождёмся — возьмём библиотеку основного аккаунта и запишем её в кэш, поэтому первый раз ждём до ~8 с
            var until = Clock.Now.AddSeconds(8);
            while (true)
            {
                try
                {
                    var json = await p.Dispatcher.InvokeAsync(() => p.Web.CoreWebView2.ExecuteScriptAsync(
                            // readyState: пока страница разбирается, ytcfg уже есть, а настроек входа в нём ещё нет
                            "typeof ytcfg == 'undefined' || document.readyState == 'loading' ? null : [String(ytcfg.get('SESSION_INDEX') ?? 0), String(ytcfg.get('DELEGATED_SESSION_ID') ?? '')]"))
                        .Task.Unwrap().WaitAsync(TimeSpan.FromSeconds(1));
                    // только цифры — в заголовок запроса ничего постороннего не попадёт
                    if (System.Text.Json.JsonSerializer.Deserialize<string[]>(json) is [var i, var id]
                        && System.Text.RegularExpressions.Regex.IsMatch(i, @"^\d+$") && System.Text.RegularExpressions.Regex.IsMatch(id, @"^\d*$"))
                        return (account = (i, id)).Value;
                }
                catch { }
                if (account != null || Clock.Now > until) break;   // прошлый ответ уже есть — не ждём
                await Task.Delay(400);
            }
        }
        catch { }
        return account ??= ("0", "");   // не дождались один раз (нет сети, страница согласия) — больше не ждём
    }

    // После падения браузера плеера свойство CoreWebView2 бросает исключение — нажатие просто пропадает
    public static void Click(string selector)
    {
        try { _ = instance?.Web.CoreWebView2?.ExecuteScriptAsync($"document.querySelector('ytmusic-player-bar {selector}')?.click()"); }
        catch { }
    }

    // Включить плейлист / трек / поиск
    public static async Task Play(string url)
    {
        var p = Get();
        await p.ready;
        bool watch = url.Contains("/watch");
        // Спрятанная страница, которая ещё ни разу не играла, музыку не загружает (правило Chromium) —
        // показываем её на время старта; окно всё равно за экраном, а KickPlay потом снова спрячет
        if (watch) p.HidePage(false);
        int id = ++playId;   // любой новый запуск отменяет старые пинки
        Media.ShuffledByUs = false;   // новая очередь — уже не перемешана

        // Быстрый путь: YouTube Music уже открыт — переключаем песню внутри страницы, без перезагрузки сайта.
        // Не получилось (страница ещё грузится или YouTube что-то поменял) — открываем ссылку как раньше
        if (watch && await p.SwitchInPage(url))
        {
            _ = p.KickPlay(id);
            return;
        }
        if (id != playId) return;   // пока пробовали быстрый путь, включили другое — старую ссылку не открываем
        p.Web.CoreWebView2.Navigate(url);
        if (watch) _ = p.KickPlay(id);
    }

    // Переключить песню внутри открытого YouTube Music: сайт сам так делает, когда нажимаешь песню на нём
    // (событие yt-navigate). ~0,2 с вместо 1–2 с полной перезагрузки
    async Task<bool> SwitchInPage(string url)
    {
        try
        {
            var query = System.Web.HttpUtility.ParseQueryString(new Uri(url).Query);
            var video = query["v"];
            var list = query["list"];
            // id только из букв, цифр, _ и - (в скрипт страницы ничего постороннего не попадёт)
            bool Safe(string? id) => id == null || System.Text.RegularExpressions.Regex.IsMatch(id, @"^[\w-]+$");
            if ((video == null && list == null) || !Safe(video) || !Safe(list)) return false;

            var endpoint = video != null && list != null ? $"{{ videoId: '{video}', playlistId: '{list}' }}"
                         : video != null ? $"{{ videoId: '{video}' }}"
                         : $"{{ playlistId: '{list}' }}";
            var started = await Web.CoreWebView2.ExecuteScriptAsync(
                "(() => { if (!location.hostname.endsWith('music.youtube.com')) return false;" +
                " const app = document.querySelector('ytmusic-app'); if (!app) return false;" +
                $" app.dispatchEvent(new CustomEvent('yt-navigate', {{ detail: {{ endpoint: {{ watchEndpoint: {endpoint} }} }}, bubbles: true, composed: true }}));" +
                " return true; })()");
            if (started != "true") return false;

            // Ждём до 2 с, что адрес страницы сменился на нужную песню / плейлист
            for (int i = 0; i < 20; i++)
            {
                await Task.Delay(100);
                var href = await Web.CoreWebView2.ExecuteScriptAsync("location.href");
                if (href.Contains("/watch") && (video != null ? href.Contains("v=" + video) : href.Contains("list=" + list)))
                    return true;
            }
        }
        catch { }   // что-то пошло не так — просто откроем ссылку обычным способом
        return false;
    }

    // Заранее запустить встроенный плеер (когда открыли плейлисты), чтобы первая песня включалась без ожидания
    public static void Warm()
    {
        try { Get(); }
        catch { }   // WebView2 не запустился — запустим при клике, как раньше
    }

    // Дождаться запуска WebView2 (если не запустился — тут будет ошибка)
    public static Task Ready() => Get().ready;

    // Показать YouTube Music (войти в аккаунт, полистать альбомы)
    public static void Open()
    {
        var p = Get();
        var area = SystemParameters.WorkArea;
        p.WindowState = WindowState.Normal;   // свёрнутое окно Activate() не разворачивает
        p.Width = Math.Min(1100, area.Width);   // на маленьком экране окно не уходит за край
        p.Height = Math.Min(740, area.Height);
        p.Left = area.Left + (area.Width - p.Width) / 2;
        p.Top = area.Top + (area.Height - p.Height) / 2;
        p.WindowStyle = WindowStyle.SingleBorderWindow;   // обычное окно с рамкой, пока его видно
        p.ShowInTaskbar = true;
        if (p.Web.CoreWebView2 != null) p.HidePage(false);   // снова рисуем страницу
        p.Activate();
    }

    // Убрать за край экрана: музыка продолжает играть
    void MoveAway()
    {
        WindowState = WindowState.Normal;   // развёрнутое/свёрнутое окно игнорирует Left/Top
        Left = -20000;
        Top = 0;
        ShowInTaskbar = false;
        WindowStyle = WindowStyle.ToolWindow;   // tool window не показывается в Alt+Tab
        if (Web.CoreWebView2 != null) HidePage(true);   // до запуска WebView2 не прячем (вызов из конструктора)
    }

    // Крестик не закрывает плеер, а прячет его (иначе музыка остановится)
    public static bool Quitting;   // «Выход» из программы — тогда закрываем по-настоящему

    protected override void OnClosing(CancelEventArgs e)
    {
        if (Quitting || dead) return;
        e.Cancel = true;
        MoveAway();
        // окно уехало за экран, но осталось активным: клавиши шли бы в спрятанный YouTube Music,
        // а окно плейлистов (вход) не узнавало, что к нему вернулись. Прячем на миг — Windows отдаёт фокус
        // окну под нами; показываем снова без фокуса (ShowActivated=False), музыка играет дальше, как при HidePage
        Dispatcher.BeginInvoke(() => { Hide(); Show(); });
    }
}
