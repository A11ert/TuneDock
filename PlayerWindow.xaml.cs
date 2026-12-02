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
    }

    // Спрятать / показать страницу: спрятанную страницу браузер не рисует, а музыка играет дальше
    // Спрятанной странице ещё и разрешаем отдать лишнюю память (браузер выгружает кэши картинок и т.п.) — музыке это не мешает
    void HidePage(bool hidden)
    {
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
        account = ("0", "");   // вышли — номер входа и бренд-аккаунт прошлого аккаунта больше не годятся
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
        try
        {
            foreach (var wait in new[] { 2500, 3000 })
            {
                await Task.Delay(wait);
                if (id != playId || dead || Quitting || Web?.CoreWebView2 is not { } web) return;   // уже включили другое или плеер закрыли
                // пинаем, только если песня ещё не начиналась (а не если её поставили на паузу)
                await web.ExecuteScriptAsync(
                    "(() => { const v = document.querySelector('video'); if (v && v.paused && v.currentTime < 1) v.play(); })()");
            }
            // Музыка пошла (или уже играла и её поставили на паузу) и окно за экраном — снова не рисуем страницу.
            // Ещё не начиналась (медленно грузится) — проверяем снова через 5 с, пока не включат другое или не откроют окно
            for (int i = 0; i < 24; i++)   // не дольше ~2 минут: музыка так и не пошла — дальше не опрашиваем страницу
            {
                if (id != playId || dead || Quitting || Web?.CoreWebView2 is not { } web) return;
                var started = await web.ExecuteScriptAsync(
                    "(() => { const v = document.querySelector('video'); return !!(v && (!v.paused || v.currentTime > 0)); })()");
                if (id != playId || dead || Quitting || Left > -10000) return;   // пока ждали ответ, включили другое или открыли окно
                if (started == "true") { HidePage(true); return; }
                await Task.Delay(5000);
            }
        }
        catch { }   // окно или WebView2 закрылись во время ожидания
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
    static (string Index, string PageId) account = ("0", "");
    public static async Task<(string Index, string PageId)> Account()
    {
        try
        {
            var p = Get();
            await p.ready;
            var json = await p.Dispatcher.InvokeAsync(() => p.Web.CoreWebView2.ExecuteScriptAsync(
                    "typeof ytcfg == 'undefined' ? null : [String(ytcfg.get('SESSION_INDEX') ?? 0), String(ytcfg.get('DELEGATED_SESSION_ID') ?? '')]"))
                .Task.Unwrap().WaitAsync(TimeSpan.FromSeconds(1));
            // только цифры — в заголовок запроса ничего постороннего не попадёт
            if (System.Text.Json.JsonSerializer.Deserialize<string[]>(json) is [var i, var id]
                && System.Text.RegularExpressions.Regex.IsMatch(i, @"^\d+$") && System.Text.RegularExpressions.Regex.IsMatch(id, @"^\d*$"))
                account = (i, id);
        }
        catch { }
        return account;
    }

    public static void Click(string selector) =>
        _ = instance?.Web.CoreWebView2?.ExecuteScriptAsync(
            $"document.querySelector('ytmusic-player-bar {selector}')?.click()");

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
        if (id != playId || p.dead || Quitting || p.Web?.CoreWebView2 == null) return;   // пока пробовали быстрый путь, включили другое или плеер закрыли
        p.Web.CoreWebView2.Navigate(url);
        if (watch) _ = p.KickPlay(id);
    }

    // Переключить песню внутри открытого YouTube Music: сайт сам так делает, когда нажимаешь песню на нём
    // (событие yt-navigate). ~0,2 с вместо 1–2 с полной перезагрузки
    async Task<bool> SwitchInPage(string url)
    {
        try
        {
            if (dead || Quitting || Web?.CoreWebView2 is not { } web) return false;
            var query = System.Web.HttpUtility.ParseQueryString(new Uri(url).Query);
            var video = query["v"];
            var list = query["list"];
            // id только из букв, цифр, _ и - (в скрипт страницы ничего постороннего не попадёт)
            bool Safe(string? id) => id == null || System.Text.RegularExpressions.Regex.IsMatch(id, @"^[\w-]+$");
            if ((video == null && list == null) || !Safe(video) || !Safe(list)) return false;

            var endpoint = new Dictionary<string, string>();
            if (video != null) endpoint["videoId"] = video;
            if (list != null) endpoint["playlistId"] = list;
            var endpointJson = System.Text.Json.JsonSerializer.Serialize(endpoint);
            var started = await web.ExecuteScriptAsync(
                "(() => { if (!location.hostname.endsWith('music.youtube.com')) return false;" +
                " const app = document.querySelector('ytmusic-app'); if (!app) return false;" +
                $" app.dispatchEvent(new CustomEvent('yt-navigate', {{ detail: {{ endpoint: {{ watchEndpoint: {endpointJson} }} }}, bubbles: true, composed: true }}));" +
                " return true; })()");
            if (started != "true") return false;

            // Ждём до 2 с, что адрес страницы сменился на нужную песню / плейлист
            for (int i = 0; i < 20; i++)
            {
                await Task.Delay(100);
                if (dead || Quitting || Web?.CoreWebView2 is not { } cur) return false;
                var href = System.Text.Json.JsonSerializer.Deserialize<string>(await cur.ExecuteScriptAsync("location.href")) ?? "";
                if (Uri.TryCreate(href, UriKind.Absolute, out var actualUri) && actualUri.AbsolutePath.Contains("/watch"))
                {
                    var actualQuery = System.Web.HttpUtility.ParseQueryString(actualUri.Query);
                    if (video != null ? actualQuery["v"] == video : actualQuery["list"] == list)
                        return true;
                }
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
