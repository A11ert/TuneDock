using System.Diagnostics;
using System.Net.Http;
using System.Text.Json;
using System.Windows.Threading;

namespace TuneDock;

// Новая версия: через минуту после запуска и потом раз в день (не ответил — через час) спрашиваем у GitHub номер последнего релиза и сравниваем со своим.
// Нашлась — пункт в меню значка, строка в настройках и одно уведомление на каждую новую версию.
// Сами ничего не скачиваем и не ставим: только когда человек нажмёт «Обновить» в настройках (см. Updater)
static class Updates
{
    const string Api = "https://api.github.com/repos/A11ert/TuneDock/releases/latest";
    const string Page = "https://github.com/A11ert/TuneDock/releases/latest";
    const string Files = "https://github.com/A11ert/TuneDock/releases/download/";

    // Своя версия — из TuneDock.csproj (<Version>), три числа: 1.0.5
    public static readonly Version Current = Three(typeof(Updates).Assembly.GetName().Version ?? new Version(0, 0));
    public static Version? Available { get; private set; }   // новее нашей; null — нет, ещё не знаем или проверка выключена
    public static event Action? Found;                        // Available поменялась (в UI-потоке)

    static string? url, sha256;   // архив новой версии и его контрольная сумма (GitHub считает её сам)
    static Action exit = () => { };

    // Можно ли обновиться кнопкой; нет — она открывает страницу загрузки
    public static bool CanInstall => url != null && Updater.Possible;

    static readonly HttpClient http = new() { Timeout = TimeSpan.FromSeconds(15) };
    static readonly DispatcherTimer timer = new() { Interval = TimeSpan.FromMinutes(1) };   // первая проверка — через минуту: при входе в Windows и так всё запускается
    static DateTime next;   // когда проверять снова (по Clock.Now)
    static bool busy, on;

    public static void Start(Action exit)
    {
        Updates.exit = exit;
        Updater.Clean();
        on = Settings.Current.CheckUpdates;
        if (Updater.Failed)   // перезапустились, а обновиться не вышло. Проверяем сразу — иначе кнопки «Обновить» в настройках не было бы целую минуту
        {
            Tray.Notify(Loc.T("UpdateFailed"), Loc.T("UpdateNotice"));
            _ = Check();
        }
        timer.Tick += (_, _) =>
        {
            if (timer.Interval != TimeSpan.FromHours(1)) timer.Interval = TimeSpan.FromHours(1);   // дальше — раз в час смотрим, не пора ли
            if (Clock.Now >= next) _ = Check();
        };
        timer.Start();
        // Выключили проверку — убираем найденную версию отовсюду; включили — проверяем сразу
        Settings.Changed += () =>
        {
            if (on == Settings.Current.CheckUpdates) return;
            on = Settings.Current.CheckUpdates;
            if (on) _ = Check();
            else if (Available != null) { Available = null; Found?.Invoke(); }
        };
    }

    static async Task Check()
    {
        if (busy || !Settings.Current.CheckUpdates) return;
        busy = true;
        next = Clock.Now.AddHours(1);   // не вышло (нет интернета, GitHub не ответил) — попробуем через час
        try
        {
            using var request = new HttpRequestMessage(HttpMethod.Get, Api);
            request.Headers.UserAgent.ParseAdd($"TuneDock/{Current}");   // без названия программы GitHub отвечает ошибкой
            request.Headers.Accept.ParseAdd("application/vnd.github+json");
            using var response = await http.SendAsync(request);
            if (!response.IsSuccessStatusCode) return;   // 403 — лимит запросов, 404 — релизов нет: позже
            using var json = JsonDocument.Parse(await response.Content.ReadAsStringAsync());
            next = Clock.Now.AddHours(24);
            var tag = json.RootElement.GetProperty("tag_name").GetString() ?? "";
            // «1.0.6» или «v1.0.6»; что-то другое (например, «1.1-beta») — не наша нумерация, молчим
            if (!Version.TryParse(tag.TrimStart('v', 'V'), out var v) || Three(v) <= Current) return;
            if (!Settings.Current.CheckUpdates) return;   // выключили, пока ждали ответ
            v = Three(v);
            if (v == Available) return;   // уже знаем
            (url, sha256) = Archive(json.RootElement);
            Available = v;
            Found?.Invoke();
            if (Settings.Current.UpdateNotified != v.ToString())   // об этой версии уведомляем один раз
            {
                Settings.Set("UpdateNotified", v.ToString());
                Tray.Notify(string.Format(Loc.T("UpdateAvailable"), v), Loc.T("UpdateNotice"));
            }
        }
        catch { }   // нет интернета, странный ответ — попробуем позже
        finally { busy = false; }
    }

    // TuneDock.zip из релиза. Нет его или его контрольной суммы — кнопкой не обновляем
    static (string?, string?) Archive(JsonElement release)
    {
        if (!release.TryGetProperty("assets", out var assets)) return (null, null);
        foreach (var file in assets.EnumerateArray())
        {
            if (file.GetProperty("name").GetString() != "TuneDock.zip") continue;
            var link = file.GetProperty("browser_download_url").GetString() ?? "";
            var sum = file.TryGetProperty("digest", out var d) ? d.GetString() ?? "" : "";   // «sha256:2507f5…»
            if (link.StartsWith(Files) && sum.StartsWith("sha256:")) return (link, sum["sha256:".Length..]);
        }
        return (null, null);
    }

    public static void Install()
    {
        if (CanInstall && Available != null) Updater.Run(url!, sha256!, Available, exit);
        else OpenPage();
    }

    // Страница релиза в браузере
    public static void OpenPage()
    {
        try { Process.Start(new ProcessStartInfo(Page) { UseShellExecute = true }); }
        catch { }   // браузер не открылся — ничего не ломаем
    }

    // 1.0.5.0 и 1.0.5 — одна версия (Version считает «1.0.5» меньше «1.0.5.0»)
    static Version Three(Version v) => new(v.Major, v.Minor, Math.Max(v.Build, 0));
}
