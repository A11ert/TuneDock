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
        // Окно за экраном (Left < -10000) не трогаем: там страницу прячут/показывают Init, Play, KickPlay, сторож звука (CheckSound) и Tidy (раз в 5 минут на секунду).
        // Прячем, только если встроенный плеер уже играл (его сессия в Windows есть): спрятанная страница, которая ни разу
        // не играла, музыку не загрузит — кликнули песню на странице и сразу свернули, а она так и не пошла бы
        StateChanged += (_, _) => { if (!dead && Left > -10000 && Web.CoreWebView2 != null) HidePage(WindowState == WindowState.Minimized && Media.IsEmbedded); };
        tidy.Tick += (_, _) => Tidy();
        watchdog.Tick += (_, _) => { CheckSound(); ShareActivity(); };
        Closed += (_, _) => { closed = true; tidy.Stop(); watchdog.Stop(); };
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
        // Программа открывает новую ссылку, пока играет музыка, — сайт спрашивает «Покинуть сайт?». Окно плеера за экраном,
        // вопроса никто не видит, а пока на него не ответят, страница стоит целиком (21.12: песня застыла на 0:00, а Windows писала «играет»).
        // Уходим без вопроса — всегда, и в открытом окне YouTube Music (F5, «Назад», поиск из «My music» во время музыки сменят
        // страницу сразу): почти все такие переходы делает сама программа, а «Остаться» на месте поиска было бы ещё хуже.
        // Остальные окна сайта (alert, confirm) не показываем: без ответа они так же остановили бы страницу (оба сайта ими не пользуются)
        Web.CoreWebView2.Settings.AreDefaultScriptDialogsEnabled = false;
        Web.CoreWebView2.ScriptDialogOpening += (_, e) =>
        {
            if (e.Kind == CoreWebView2ScriptDialogKind.Beforeunload) e.Accept();
        };
        // Страница хоть раз звучала — браузер уже разрешил ей грузить музыку и спрятанной (см. KickPlay). Старый Runtime без события — не знаем
        // Ещё по звуку встроенные YouTube Music и Spotify не играют вместе (OnePlayer)
        OnePlayer.Reset(false);
        try
        {
            Web.CoreWebView2.IsDocumentPlayingAudioChanged += (_, _) =>
            {
                var a = Audible();
                if (a) { heard = true; autoPaused = held = -1; }   // зазвучал снова — наша пауза больше ничего не держит
                OnePlayer.Changed(false, a);
            };
        }
        catch { }
        Web.CoreWebView2.Navigate("https://music.youtube.com/");
        if (Left < -10000) HidePage(true);   // окно за экраном — страницу не рисуем
        tidy.Start();
        watchdog.Start();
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
            playId++;   // ждущий старт песни отменяем: после выхода KickPlay не откроет её заново
            p.Web.CoreWebView2.CookieManager.DeleteAllCookies();
            p.Web.CoreWebView2.Navigate("https://music.youtube.com/");
        }
        catch { }   // WebView2 не запустился — и входа в нём нет
    }

    static int playId;   // номер последнего запуска: старые проверки не трогают новую песню
    int kicking;         // какой запуск KickPlay ведёт первые ~40 с (0 — никакой) — сторож звука тогда не вмешивается
    int autoPaused = -1; // какой запуск поставили на паузу мы, потому что заиграл Spotify (OnePlayer), — KickPlay и сторож его не включают
                         // (-1 — никакой: playId начинается с 0)
    int pauseToken;      // номер вызова PauseForOther (растёт, когда ставим паузу): пока ждали страницу, паузу не ставили ли заново
    int held = -1;       // последняя пауза, которая правда держит (autoPaused без временной метки вызова, который ещё ждёт ответа)
    bool heard;          // страница хоть раз звучала

    bool Parked => Left < -10000 || WindowState == WindowState.Minimized;   // окно за экраном или свёрнуто — страницу никто не видит

    // Браузер слышит звук страницы (тихое место в песне — false). Старый WebView2 Runtime или упавший браузер — false
    bool Audible()
    {
        try { return Web.CoreWebView2?.IsDocumentPlayingAudio == true; }
        catch { return false; }
    }

    // Видео на странице: время песни (-1 — видео нет или страница не ответила за 3 с) и стоит ли оно;
    // что YouTube Music сам сообщает Windows (название, "playing"/"paused") и есть ли сеть. Answered = false — страница не ответила
    async Task<(double Time, bool Paused, string Title, string State, bool Online, bool Answered)> Probe()
    {
        try
        {
            var json = await Web.CoreWebView2.ExecuteScriptAsync(
                "(() => { const v = document.querySelector('video'), s = navigator.mediaSession;" +
                " return [v ? v.currentTime : -1, !v || v.paused, s.metadata?.title ?? '', s.playbackState, navigator.onLine]; })()")
                .WaitAsync(TimeSpan.FromSeconds(3));
            using var doc = System.Text.Json.JsonDocument.Parse(json);
            var r = doc.RootElement;
            return (r[0].GetDouble(), r[1].GetBoolean(), r[2].GetString() ?? "", r[3].GetString() ?? "", r[4].GetBoolean(), true);
        }
        catch { return (-1, true, "", "", true, false); }
    }

    // Нажать play у видео, которое стоит в самом начале песни (паузу посреди песни не перебиваем)
    async Task Kick()
    {
        try
        {
            await Web.CoreWebView2.ExecuteScriptAsync(
                "(() => { const v = document.querySelector('video'); if (v && v.paused && v.currentTime < 1) v.play().catch(() => {}); })()")
                .WaitAsync(TimeSpan.FromSeconds(3));
        }
        catch { }   // страница не ответила — пнём в следующий раз
    }

    // Песня не идёт — что на странице, в error.log. ready 0 — браузер песню не грузит, 1–2 — нет данных,
    // 3–4 при стоящем времени — не выходит звук; paused при session "playing" — застрял сам YouTube Music
    async Task LogStuck(string what)
    {
        string page;
        try
        {
            page = await Web.CoreWebView2.ExecuteScriptAsync(
                "(() => { const v = document.querySelector('video'); return { vis: document.visibilityState, load: document.readyState," +
                " online: navigator.onLine, session: navigator.mediaSession.playbackState, videos: document.querySelectorAll('video').length," +
                " v: v && { paused: v.paused, ready: v.readyState, net: v.networkState, t: v.currentTime, muted: v.muted, vol: v.volume, err: v.error?.code ?? 0 } }; })()")
                .WaitAsync(TimeSpan.FromSeconds(3));
        }
        catch { page = "страница не ответила"; }   // раньше тогда не писалось ничего — и застрявшую страницу было не видно
        try { App.Log(new Exception($"{what}: звук {(Audible() ? "есть" : "нет")}, Windows: {(Media.IsEmbedded ? (Media.IsPlaying ? "играет" : "пауза") : "не наш плеер")}, {page}, {Web.CoreWebView2.Source}")); }
        catch { }   // браузер плеера закрылся
    }

    // Страница показана, пока песня правда не пойдёт; пошла — прячем (окно за экраном или свёрнуто).
    // «Пошла» — время песни идёт, а не paused == false: после play() paused сразу false, хотя данных ещё нет, —
    // страница пряталась до загрузки, а спрятанная страница, которая ни разу не играла, песню не загрузит (правило Chromium).
    // Стоит — пинаем через 3, 6, 10 с; через 20 с открываем ссылку заново: песню включили, пока YouTube Music ещё грузился,
    // и он застрял — Windows пишет «играет», видео стоит на 0:00 (7.12 так полчаса без звука).
    // Нажали паузу (YouTube Music сам пишет "paused") — не пинаем и заново не открываем: музыка не должна включиться сама.
    // Через ~40 с застрявшую песню дальше ведёт сторож (CheckSound), а мы раз в 30 с смотрим, не пошла ли.
    // Сами по времени не прячем: спрятанная страница, которая ни разу не играла, песню не загрузит
    async Task KickPlay(int id, string url, bool reload = true, bool fromWatchdog = false)
    {
        if (id == playId) kicking = id;
        try
        {
            double last = -1;   // время песни на прошлой проверке (-1 — видео стояло или его не было)
            for (int n = 1; ; n++)
            {
                if (n == 41 && kicking == id) kicking = 0;   // дальше застрявшую песню ведёт сторож
                await Task.Delay(n <= 40 ? 1000 : 30000);
                if (id != playId || dead || closed || !Parked) return;   // включили другое, браузер закрылся или окно открыли (спрячет MoveAway)
                var tok = pauseToken;   // заново (n == 20) не открываем, если паузу (заиграл Spotify) поставили, пока ждали страницу
                var p = await Probe();
                if (id != playId || dead || closed || !Parked) return;
                if (!p.Paused && last >= 0 && p.Time - last >= 0.5) { HidePage(true); return; }   // время идёт — песня играет
                last = p.Paused ? -1 : p.Time;
                // после клика в библиотеке первые 6 с "paused" может остаться от прошлой песни, дальше это нажатая пауза.
                // Сторож включает нас, только пока Windows пишет «играет», — у него "paused" с первой секунды значит нажатую паузу
                // Пауза — только если и видео правда стоит: "paused" от прошлой песни YouTube Music не сменит, пока новая не заиграет
                bool userPaused = autoPaused == id && p.Paused || (n > 6 || fromWatchdog) && p.State == "paused" && p.Paused;
                // нажали паузу, а страница уже звучала — прятать можно (браузер уже разрешил ей грузить музыку спрятанной),
                // иначе она часами рисовалась бы за экраном
                if (userPaused && p.Paused && heard) { HidePage(true); return; }
                if (!userPaused && (n is 3 or 6 or 10 or 25 or 30)) await Kick();
                if (n == 20 && reload && !userPaused)
                {
                    await LogStuck("Песня не пошла за 20 с");
                    // Заново открываем, только если YouTube Music отвечает, а песня так и стоит в самом начале (время не сдвинулось)
                    // и её не поставили на паузу. Стоит посреди песни или нет интернета — это обрыв сети: YouTube Music продолжит сам,
                    // когда сеть вернётся, а перезагрузка начала бы песню сначала или оставила бы страницу ошибки
                    if (!await YouTube.Reachable()) continue;
                    var now = await Probe();   // пока писали в лог и ждали ответа, песня могла пойти или её поставили на паузу
                    if (now.Time >= 1 || !now.Paused && now.Time > Math.Max(p.Time, 0) || now.State == "paused" && now.Paused || !now.Online) continue;
                    if (id != playId || dead || closed || !Parked || pauseToken != tok && autoPaused == id) continue;   // пока ждали, заиграл Spotify (OnePlayer)
                    // пока песня стояла, могли нажать «следующая» — открываем ту, что на странице сейчас, а не ту, что нажимали
                    var src = Web.CoreWebView2.Source;
                    var target = await SongUrl() ?? (src.StartsWith("https://music.youtube.com/watch") ? src : url);
                    if (id != playId || dead || closed || !Parked || pauseToken != tok && autoPaused == id) continue;
                    reloaded = target;   // сторож эту песню заново уже не откроет
                    Web.CoreWebView2.Navigate(target);
                    last = -1;
                }
            }
        }
        catch { }   // браузер плеера закрылся — прятать нечего
        finally { if (kicking == id) kicking = 0; }
    }

    // Сторож звука: Windows пишет, что наш плеер играет, а звука нет и время песни стоит ~10 с (YouTube Music застрял на 0:00,
    // данные не идут, спрятанную страницу браузер притормозил) — показываем страницу (окно всё равно за экраном) и ведём песню,
    // как после клика в библиотеке (KickPlay); заново открываем один раз на песню и только застрявшую в самом начале.
    // Пока музыка звучит, раз в 5 с читается только одно свойство браузера (и отдельно ShareActivity — время ввода для страницы)
    readonly System.Windows.Threading.DispatcherTimer watchdog = new() { Interval = TimeSpan.FromSeconds(5) };
    bool checking;          // проверка ещё идёт (страница отвечает до 3 с) — вторую не начинаем
    int stuck;              // сколько проверок подряд «играет», а время стоит
    double lastAt = -1;     // время песни на прошлой проверке (-1 — видео стояло или его не было)
    string reloaded = "";   // какую песню сторож уже открывал заново
    int unanswered;         // сколько проверок подряд страница не отвечала (3 подряд, ~15 с, — пишем в error.log один раз)

    async void CheckSound()
    {
        if (checking || dead || closed || Web.CoreWebView2 == null) return;
        checking = true;
        try
        {
            // старт ведёт KickPlay, окно открыто (страницу видно), наш плеер не играет или звук есть — всё в порядке
            if (kicking != 0 || !Parked || !Media.IsEmbedded || !Media.IsPlaying || Audible()) { stuck = 0; lastAt = -1; unanswered = 0; return; }
            var mine = playId;
            var tok = pauseToken;
            var p = await Probe();
            // Страница не отвечает (что-то её остановило) — помочь ей отсюда нечем, но в журнале это должно быть видно
            if (!p.Answered)
            {
                if (++unanswered == 3) App.Log(new Exception($"Страница плеера не отвечает ~15 с: звука нет, Windows: играет, {Web.CoreWebView2.Source}"));
                stuck = 0; return;
            }
            unanswered = 0;
            bool frozen = p.Paused || lastAt >= 0 && p.Time - lastAt < 0.5;   // видео стоит / его нет, или время не сдвинулось с прошлой проверки
            lastAt = p.Paused ? -1 : p.Time;
            // время идёт (тихое место, громкость 0); страница не показывает ту песню, что Windows считает нашей (у программ на WebView2
            // один источник msedgewebview2, а пустое название не доказывает, что это мы); пока ждали ответ, включили другое — не трогаем
            if (!frozen || p.Title == "" || p.Title != Media.RawTitle || mine != playId || kicking != 0 || dead || closed) { stuck = 0; return; }
            // стоит, потому что мы поставили паузу (заиграл Spotify), — не застряла; снова включили, а она застряла, — видео уже не на паузе
            if (autoPaused == mine && p.Paused) { stuck = 0; return; }
            if (++stuck < 2) return;
            stuck = 0; lastAt = -1;
            var url = await SongUrl() ?? Web.CoreWebView2.Source;
            // пока ждали ответ, включили другое или заиграл Spotify (давнюю паузу не считаем: песню после неё могли включить снова)
            if (mine != playId || kicking != 0 || dead || closed || pauseToken != tok && autoPaused == mine) return;
            // посреди песни это обрыв сети — YouTube Music продолжит сам, перезагрузка начала бы песню сначала
            bool reload = p.Time < 1 && url.StartsWith("https://music.youtube.com/watch") && url != reloaded;
            HidePage(false);   // показанную страницу браузер не тормозит; Tidy её не спрячет
            _ = KickPlay(++playId, url, reload, fromWatchdog: true);
        }
        catch { }   // браузер плеера упал — проверим через 5 с
        finally { checking = false; }
    }

    // Ссылка на песню, что сейчас на странице. YouTube Music играет и со страницы плейлиста или поиска (адрес тогда не /watch —
    // раньше такую застрявшую песню сторож заново не открывал), а /watch?list=… без песни открыл бы плейлист с первой песни.
    // null — страница не ответила, песни нет или идёт реклама
    async Task<string?> SongUrl()
    {
        try
        {
            var json = await Web.CoreWebView2.ExecuteScriptAsync(
                "(() => { const d = !document.querySelector('.ad-showing') && document.querySelector('#movie_player')?.getVideoData?.();" +
                " return d && d.video_id ? [d.video_id, d.list || ''] : null; })()")
                .WaitAsync(TimeSpan.FromSeconds(3));
            using var doc = System.Text.Json.JsonDocument.Parse(json);
            var r = doc.RootElement;
            if (r.ValueKind != System.Text.Json.JsonValueKind.Array || r[0].GetString() is not { Length: > 0 } v) return null;
            var list = r[1].GetString();
            return "https://music.youtube.com/watch?v=" + Uri.EscapeDataString(v) + (string.IsNullOrEmpty(list) ? "" : "&list=" + Uri.EscapeDataString(list));
        }
        catch { return null; }
    }

    // «Вы ещё слушаете?»: YouTube Music считает человека ушедшим по времени последнего ввода на странице (window._lact),
    // а в спрятанную страницу ввод не приходит — после ~40 минут музыки сервер вместе с новой песней присылал этот вопрос,
    // и песня вставала на паузу, хотя человек сидел за компьютером. Раз в 5 с переносим на страницу время последнего ввода
    // в Windows (мышь, клавиатура): ушёл правда (~40 минут) — YouTube Music спросит, как в обычном браузере.
    // YouTube Music спрашивает, когда «нет ввода» плюс длина новой песни — от 40 минут. Вопрос всё же появился, а с настоящим
    // временем ввода он бы не появился (вернулся после паузы и нажал «следующая» раньше, чем мы перенесли время) или человек
    // здесь (трогал мышь за последнюю минуту) — закрываем и включаем песню. Вопрос, который был по делу, не закрываем: человек вернётся — музыка сама не заиграет;
    // нажмёт play — тогда закроем и его (он уже не нужен)
    bool sharing;
    bool youThere;   // на прошлой проверке вопрос был открыт
    async void ShareActivity()
    {
        if (sharing || dead || closed || Web.CoreWebView2 == null) return;
        sharing = true;
        try
        {
            // открыт ли вопрос, играет ли видео на странице (а не что пишет Windows: источник msedgewebview2 бывает и у других программ)
            // и длина песни в секундах
            var json = await Web.CoreWebView2.ExecuteScriptAsync(
                $"(() => {{ window._lact = Math.max(window._lact || 0, Date.now() - {IdleMs()});" +
                " const v = document.querySelector('video'), mp = document.querySelector('#movie_player');" +
                " return [!!document.querySelector('ytmusic-you-there-renderer')?.closest('tp-yt-paper-dialog')?.opened, !!v && !v.paused, mp?.getDuration?.() || 0]; })()")
                .WaitAsync(TimeSpan.FromSeconds(3));
            using var doc = System.Text.Json.JsonDocument.Parse(json);
            var r = doc.RootElement;
            var (open, playing, length) = (r[0].GetBoolean(), r[1].GetBoolean(), r[2].GetDouble());
            var appeared = open && !youThere;
            youThere = open;
            var idle = IdleMs();
            if (length <= 0) length = 600;   // длины не знаем — считаем, что песня длинная (10 минут): лишний раз не закроем
            // 38, а не 40 минут: время ввода мы переносим раз в 5 с, а сервер меряет по-своему.
            // Перед треком длиннее ~40 минут (микс, подкаст) YouTube Music спрашивает всегда — тогда закрываем, если человек здесь (ввод за минуту)
            if (!(appeared && (idle < 60_000 || idle + length * 1000 < 38 * 60_000) || open && idle < 60_000 && playing)) return;
            // Закрыть кнопкой «ОК» мало: песню YouTube Music включает после анимации закрытия, а спрятанная страница кадров не рисует
            await Web.CoreWebView2.ExecuteScriptAsync(
                "(() => { const r = document.querySelector('ytmusic-you-there-renderer'), mp = document.querySelector('#movie_player');" +
                " mp?.updateLastActiveTime?.(); r?.querySelector('yt-button-renderer[dialog-confirm] button')?.click(); mp?.playVideo?.(); })()")
                .WaitAsync(TimeSpan.FromSeconds(3));
            if (appeared) App.Log(new Exception($"«Вы ещё слушаете?» раньше, чем YouTube Music спросил бы сам (ввода не было {idle / 1000} с) — закрыли, песня играет дальше"));
        }
        catch { }   // страница не ответила — проверим через 5 с
        finally { sharing = false; }
    }

    [System.Runtime.InteropServices.DllImport("user32.dll")] static extern bool GetLastInputInfo(ref LastInput info);
    struct LastInput { public uint Size, Time; }

    // Сколько миллисекунд не трогали мышь и клавиатуру (во всей Windows)
    static uint IdleMs()
    {
        var info = new LastInput { Size = 8 };
        return GetLastInputInfo(ref info) ? unchecked((uint)Environment.TickCount - info.Time) : 0;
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
    // Окно YouTube Music на экране и не свёрнуто — в нём можно нажать play самому (свёрнутое KickPlay пинает, как спрятанное)
    public static bool OnScreen => instance is { IsVisible: true, ShowInTaskbar: true } w && w.WindowState != WindowState.Minimized;

    // Режим повтора и ♥ на странице YouTube Music — одним запросом: у панели плеера атрибут repeat-mode = NONE / ALL / ONE,
    // у её сердечка like-status = LIKE / DISLIKE / INDIFFERENT. Браузер не передаёт их в Windows, поэтому читаем сами.
    // Liked: null — сердечка нет (кнопку не показываем). Title — песня на странице (сверяем с той, что видит Windows).
    // Known = false — страница не ответила или сердечко ещё от прошлой песни: при смене песни сайт переключает его
    // с опозданием (~0,6 с, измерено), до этого его состояние — чужое. Страницей можно управлять только из UI-потока
    public record struct Page(Windows.Media.MediaPlaybackAutoRepeatMode Repeat, bool? Liked, string Title, bool Known);

    // Заиграл встроенный Spotify — ставим YouTube Music на паузу (OnePlayer). Паузой самого плеера YouTube, а не кнопкой
    // «играть/пауза»: она переключает, а нам надо именно «пауза». Ждущий старт этой песни (KickPlay) и сторож её потом не включат.
    // true — видео теперь стоит (или его нет)
    public static async Task<bool> PauseForOther()
    {
        try
        {
            var p = instance;
            if (p == null || p.dead) return false;
            return await p.Dispatcher.InvokeAsync(async () =>
            {
                if (p.Web.CoreWebView2 == null) return false;
                var token = ++p.pauseToken;
                p.autoPaused = playId;   // до скрипта: KickPlay, проверяющий страницу в это же время, уже не пнёт
                // Страница ещё грузится — «стоит» не считаем (видео пока нет или она заиграет, догрузившись): OnePlayer попробует ещё раз.
                // Ответ: [стоит ли теперь, играло ли до паузы]
                bool[]? r;
                try
                {
                    var json = await p.Web.CoreWebView2.ExecuteScriptAsync(
                        "(() => { const m = document.querySelector('#movie_player'), v = document.querySelector('video');" +
                        " if (!v) return [false, false]; const was = !v.paused;" +
                        " if (m?.pauseVideo) m.pauseVideo(); else v.pause(); return [v.paused && document.readyState == 'complete', was]; })()");
                    r = System.Text.Json.JsonSerializer.Deserialize<bool[]>(json);
                }
                catch { r = null; }   // страница не ответила — как «не встал на паузу»
                // Держим паузу (сторож и KickPlay не включают), только если остановили мы: играло или песня как раз запускается.
                // Давно стоявшую на паузе не помечаем — иначе её застрявшее «включил снова» сторож потом не спас бы
                if (r is [true, var was] && (was || p.kicking != 0)) { p.held = p.autoPaused; return true; }
                if (p.pauseToken == token) p.autoPaused = p.held;   // сами ничего не держим (если после нас паузу не ставили заново)
                return r is [true, _];
            }).Task.Unwrap().WaitAsync(TimeSpan.FromSeconds(3));
        }
        catch { return false; }   // страница не ответила или браузер закрылся
    }

    // Песня на странице YouTube Music — то же название и исполнитель, что он сообщает Windows (OnePlayer: какая сессия его).
    // null — страница не ответила или песни нет
    public static async Task<(string Title, string Artist)?> PageSong()
    {
        try
        {
            var p = instance;
            if (p == null) return null;
            var json = await p.Dispatcher.InvokeAsync(() => p.Web.CoreWebView2 == null
                    ? Task.FromResult("null")
                    : p.Web.CoreWebView2.ExecuteScriptAsync(
                        "(() => { const m = navigator.mediaSession.metadata; return m?.title ? [m.title, m.artist ?? ''] : null; })()"))
                .Task.Unwrap().WaitAsync(TimeSpan.FromSeconds(1));
            return System.Text.Json.JsonSerializer.Deserialize<string[]>(json) is [var t, var a] ? (t, a) : null;
        }
        catch { return null; }
    }

    public static async Task<Page> PageState()
    {
        try
        {
            var p = instance;
            if (p == null) return default;
            // Всё, что касается браузера (даже проверка «запущен ли»), — только внутри UI-потока:
            // из другого потока Windows отвечает ошибкой, и повтор всегда читался как «выкл»
            var json = await p.Dispatcher.InvokeAsync(() => p.Web.CoreWebView2 == null
                    ? Task.FromResult("null")
                    : p.Web.CoreWebView2.ExecuteScriptAsync(
                        "(() => { const b = document.querySelector('ytmusic-player-bar'); if (!b) return null;" +
                        " const l = b.querySelector('ytmusic-like-button-renderer');" +
                        // ♥ не показываем: не вошли (сайт просто попросит войти) или идёт реклама (сердечко тогда у рекламы)
                        " const ok = l && !document.querySelector('.ad-showing') && (typeof ytcfg == 'undefined' || ytcfg.get('LOGGED_IN') !== false);" +
                        Mine +
                        " return [b.getAttribute('repeat-mode') ?? '', ok ? l.getAttribute('like-status') ?? '' : '', navigator.mediaSession.metadata?.title ?? '', ok && !mine ? 'old' : ''] })()"))
                .Task.Unwrap().WaitAsync(TimeSpan.FromSeconds(1));
            if (System.Text.Json.JsonSerializer.Deserialize<string[]>(json) is not [var repeat, var like, var title, var old])
                return new(default, null, "", true);   // панели плеера нет (страница ещё грузится) — и сердечка нет
            return new(repeat switch
            {
                "ALL" => Windows.Media.MediaPlaybackAutoRepeatMode.List,
                "ONE" => Windows.Media.MediaPlaybackAutoRepeatMode.Track,
                _ => Windows.Media.MediaPlaybackAutoRepeatMode.None
            }, like switch { "LIKE" => true, "INDIFFERENT" or "DISLIKE" => false, _ => null }, title, old == "");
        }
        catch { return default; }   // страница не ответила — повтор «выкл», про ♥ не знаем
    }

    // Сердечко на панели — от песни, которая играет (у него свой номер видео, у плеера — свой)
    const string Mine = " const own = l?.data?.target?.videoId, now = document.querySelector('#movie_player')?.getVideoData?.()?.video_id;" +
                        " const mine = !own || !now || own == now;";

    // Нажать ♥ у текущей песни. Сайт нажмёт, только если там та же песня и то же состояние, что видно в TuneDock
    // (иначе кнопку поправит перепроверка). Нажимать надо саму <button> внутри #button-shape-like:
    // клик по обёртке (yt-button-shape) сайт не замечает (проверено). .like button / .like — запас на другую разметку
    public static void Like(bool liked, string title)
    {
        try
        {
            _ = instance?.Web.CoreWebView2?.ExecuteScriptAsync(
                "(() => { const l = document.querySelector('ytmusic-player-bar ytmusic-like-button-renderer'); if (!l) return;" + Mine +
                $" if (!mine || navigator.mediaSession.metadata?.title != {System.Text.Json.JsonSerializer.Serialize(title)}" +
                $" || (l.getAttribute('like-status') == 'LIKE') != {(liked ? "true" : "false")}) return;" +
                " (l.querySelector('#button-shape-like button') ?? l.querySelector('.like button') ?? l.querySelector('.like'))?.click() })()");
        }
        catch { }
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

    // Нажать кнопку в плеере YouTube Music (повтор / перемешать) — Windows этого не умеет за браузер.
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
        int id = ++playId;   // любой новый запуск отменяет старые пинки
        // Спрятанная страница, которая ещё ни разу не играла, музыку не загружает (правило Chromium) — показываем её на время старта
        // (окно всё равно за экраном); KickPlay спрячет, когда песня правда пойдёт. Пока старт идёт, сторож звука не вмешивается
        if (watch) { p.HidePage(false); p.kicking = id; OnePlayer.Played(); }   // включили песню — встроенный Spotify на паузу
        Media.ShuffledByUs = false;   // новая очередь — уже не перемешана

        // Быстрый путь: YouTube Music уже открыт — переключаем песню внутри страницы, без перезагрузки сайта.
        // Не получилось (страница ещё грузится или YouTube что-то поменял) — открываем ссылку как раньше
        if (watch && await p.SwitchInPage(url))
        {
            _ = p.KickPlay(id, url);
            return;
        }
        if (id != playId)   // пока пробовали быстрый путь, включили другое — старую ссылку не открываем
        {
            if (p.kicking == id) p.kicking = 0;   // KickPlay для неё не запустится — иначе сторож звука остался бы выключен
            return;
        }
        p.Web.CoreWebView2.Navigate(url);
        if (watch) _ = p.KickPlay(id, url);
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
                // страница ещё грузится (песню нажали сразу после запуска плеера) — недогруженный YouTube Music «включал» её на 0:00
                // без звука (7.12): откроем ссылку целиком
                "(() => { if (!location.hostname.endsWith('music.youtube.com') || document.readyState != 'complete') return false;" +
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
