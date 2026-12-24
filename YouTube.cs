using System.ComponentModel;
using System.IO;
using System.Net.Http;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;

namespace TuneDock;

// Песня в плейлисте. IsNow — играет ли она сейчас (подсвечиваем в списке)
public class Track : INotifyPropertyChanged
{
    public string Title { get; init; } = "";
    public string Artist { get; init; } = "";
    public string VideoId { get; init; } = "";   // у песни Spotify — её id в Spotify
    public string? Thumb { get; init; }

    bool isNow;
    [System.Text.Json.Serialization.JsonIgnore]   // не сохраняем в память программы
    public bool IsNow
    {
        get => isNow;
        set { if (isNow == value) return; isNow = value; PropertyChanged?.Invoke(this, new(nameof(IsNow))); }   // не изменилось — строку не перерисовываем
    }
    public event PropertyChangedEventHandler? PropertyChanged;
}

// Не вошли в YouTube Music внутри программы
public class NotSignedInException : Exception { }

// Плейлисты и песни берём из YouTube Music, в который вошли во встроенном плеере.
// Спрашиваем сайт так же, как его собственная страница (тот же вход, те же данные),
// поэтому ключ Google не нужен, а «Понравившаяся музыка» совпадает с сайтом один в один
static class YouTube
{
    // Папка с данными программы: %AppData%\TuneDock
    public static readonly string Folder = PrepareFolder();

    // Вход через Google OAuth убран — его ключ и токен больше не нужны, а токен даёт доступ к аккаунту. Стираем их
    static string PrepareFolder()
    {
        var folder = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData), "TuneDock");
        try
        {
            File.Delete(Path.Combine(folder, "client_secret.json"));   // файла нет — Delete просто ничего не делает
            var token = Path.Combine(folder, "google-token");
            if (Directory.Exists(token)) Directory.Delete(token, true);
        }
        catch { }   // не вышло (файл занят, папки ещё нет) — работаем дальше, попробуем при следующем запуске
        return folder;
    }

    // Вошли ли (по последней проверке). Проверяется при каждой загрузке плейлистов и песен
    public static bool IsSignedIn { get; private set; }

    const string Site = "https://music.youtube.com";
    const string Agent = "Mozilla/5.0 (Windows NT 10.0; Win64; x64) AppleWebKit/537.36 (KHTML, like Gecko) Chrome/131.0.0.0 Safari/537.36 Edg/131.0.0.0";
    // Cookie кладём в запрос сами (из встроенного плеера), поэтому свои cookie HttpClient не держит.
    // Ответ просим сжатым (gzip/br): JSON YouTube Music в разы меньше — большие плейлисты грузятся быстрее
    static readonly HttpClient http = new(new SocketsHttpHandler
    {
        UseCookies = false, ConnectCallback = Connect,
        AutomaticDecompression = System.Net.DecompressionMethods.All
    }) { Timeout = TimeSpan.FromSeconds(20) };

    // Отвечает ли YouTube Music (любой ответ сервера). navigator.onLine этого не знает: Wi-Fi есть, а интернета нет — всё равно true
    public static async Task<bool> Reachable()
    {
        try
        {
            using var cts = new CancellationTokenSource(TimeSpan.FromSeconds(4));
            using var request = new HttpRequestMessage(HttpMethod.Head, Site);
            using var response = await http.SendAsync(request, HttpCompletionOption.ResponseHeadersRead, cts.Token);
            return true;
        }
        catch { return false; }
    }

    // Подключаемся сначала по IPv4, потом по IPv6. Бывает, что IPv6 «есть, но не работает» (роутер, провайдер):
    // браузер в таком случае быстро переключается сам, а .NET ждал бы до таймаута — и плейлисты «грузились» бы вечно
    internal static async ValueTask<Stream> Connect(SocketsHttpConnectionContext context, CancellationToken token)
    {
        var addresses = await System.Net.Dns.GetHostAddressesAsync(context.DnsEndPoint.Host, token);
        Exception? last = null;
        foreach (var a in addresses.OrderBy(a => a.AddressFamily == System.Net.Sockets.AddressFamily.InterNetworkV6))
        {
            var socket = new System.Net.Sockets.Socket(a.AddressFamily, System.Net.Sockets.SocketType.Stream, System.Net.Sockets.ProtocolType.Tcp) { NoDelay = true };
            try
            {
                using var limit = CancellationTokenSource.CreateLinkedTokenSource(token);
                limit.CancelAfter(TimeSpan.FromSeconds(5));   // адрес не отвечает — пробуем следующий
                await socket.ConnectAsync(new System.Net.IPEndPoint(a, context.DnsEndPoint.Port), limit.Token);
                return new System.Net.Sockets.NetworkStream(socket, ownsSocket: true);
            }
            catch (Exception ex)
            {
                socket.Dispose();
                token.ThrowIfCancellationRequested();   // запрос отменили целиком — дальше не пробуем
                last = ex;
            }
        }
        throw new HttpRequestException("No reachable address for " + context.DnsEndPoint.Host, last);
    }

    // Сетевые ошибки .NET всегда по-английски и длинные — в окне показываем свою короткую фразу
    public static string Why(Exception ex) => ex is HttpRequestException or TaskCanceledException ? Loc.T("NoConnection") : ex.Message;

    // Номер входа: растёт при каждом выходе. Загрузка, начатая до выхода, по нему понимает, что вход уже чужой
    static int generation;

    record Session(string Cookie, string Sapisid, int Gen, string Index, string PageId);

    // Cookie входа: есть у всех, кто вошёл в аккаунт. Имена в одном месте — их проверяют и плеер, и загрузка плейлистов
    public static string? Sapisid(Dictionary<string, string> c) =>
        c.GetValueOrDefault("SAPISID") ?? c.GetValueOrDefault("__Secure-3PAPISID");

    // Берём вход из встроенного плеера. Нет cookie SAPISID — не вошли
    static async Task<Session> Login()
    {
        var gen = generation;
        var cookies = await PlayerWindow.Cookies();
        var sapisid = Sapisid(cookies);
        // тот же аккаунт, что выбран во встроенном плеере; не вошли — страницу не ждём
        var (index, pageId) = sapisid == null ? ("0", "") : await PlayerWindow.Account();
        if (gen != generation) throw new NotSignedInException();   // пока читали cookie, вышли — старый вход не используем
        IsSignedIn = sapisid != null;
        if (sapisid == null) throw new NotSignedInException();
        return new(string.Join("; ", cookies.Select(c => c.Key + "=" + c.Value)), sapisid, gen, index, pageId);
    }

    // Один запрос к YouTube Music: открыть страницу (browseId) или догрузить её продолжение (continuation)
    static async Task<JsonElement> Browse(Session s, string? browseId = null, string? continuation = null)
    {
        var body = new JsonObject
        {
            ["context"] = new JsonObject
            {
                ["client"] = new JsonObject
                {
                    ["clientName"] = "WEB_REMIX",
                    // дата всегда по григорианскому календарю, иначе в тайской/арабской локали год 2569/1448
                    ["clientVersion"] = "1." + DateTime.UtcNow.AddDays(-1).ToString("yyyyMMdd", System.Globalization.CultureInfo.InvariantCulture) + ".01.00",
                    ["hl"] = Loc.English ? "en" : "ru"
                }
            }
        };
        if (browseId != null) body["browseId"] = browseId;
        if (continuation != null) body["continuation"] = continuation;

        // Подпись входа: так же считает сама страница YouTube
        var time = DateTimeOffset.UtcNow.ToUnixTimeSeconds();
        var hash = Convert.ToHexString(SHA1.HashData(Encoding.UTF8.GetBytes($"{time} {s.Sapisid} {Site}"))).ToLowerInvariant();

        using var request = new HttpRequestMessage(HttpMethod.Post, Site + "/youtubei/v1/browse?prettyPrint=false")
        {
            Content = new StringContent(body.ToJsonString(), Encoding.UTF8, "application/json")
        };
        request.Headers.TryAddWithoutValidation("Cookie", s.Cookie);
        request.Headers.TryAddWithoutValidation("Authorization", $"SAPISIDHASH {time}_{hash}");
        request.Headers.TryAddWithoutValidation("Origin", Site);
        request.Headers.TryAddWithoutValidation("X-Origin", Site);
        request.Headers.TryAddWithoutValidation("X-Goog-AuthUser", s.Index);
        if (s.PageId != "") request.Headers.TryAddWithoutValidation("X-Goog-PageId", s.PageId);   // бренд-аккаунт (канал)
        request.Headers.TryAddWithoutValidation("User-Agent", Agent);

        // Ответ бывает в мегабайт: ждём и разбираем его вне UI-потока, чтобы анимации плеера не дёргались.
        // Здесь нет ничего от WPF, а LoadMyPlaylists/LoadTracks после await Browse снова продолжают в UI-потоке
        using var response = await http.SendAsync(request).ConfigureAwait(false);
        // пока ждали ответ, вышли из аккаунта: это данные прошлого аккаунта, не сохраняем (IsSignedIn не трогаем, уже мог войти другой)
        if (s.Gen != generation) throw new NotSignedInException();
        if ((int)response.StatusCode is 401 or 403) { IsSignedIn = false; throw new NotSignedInException(); }   // вход устарел
        response.EnsureSuccessStatusCode();
        // разбираем прямо из ответа, без огромной строки в памяти
        var stream = await response.Content.ReadAsStreamAsync().ConfigureAwait(false);
        using var doc = await JsonDocument.ParseAsync(stream).ConfigureAwait(false);
        return doc.RootElement.Clone();
    }

    static string PlaylistUrl(string id) => Site + "/playlist?list=" + id;

    // Плейлисты из библиотеки YouTube Music. Первым всегда «Понравившаяся музыка» (LM)
    public static async Task<List<Playlist>> LoadMyPlaylists()
    {
        var s = await Login();
        var result = new List<Playlist> { new(Loc.T("LikedMusic"), PlaylistUrl("LM")) };
        var seen = new HashSet<string> { "LM", "SE" };   // SE — «Эпизоды на потом» (подкасты), не музыка

        var page = await Browse(s, browseId: "FEmusic_liked_playlists");
        for (int n = 0; n < 20; n++)   // большая библиотека приходит частями
        {
            string? next = null;
            Walk(page, e =>
            {
                // Плейлист — плитка (musicTwoRowItemRenderer) или строка (musicResponsiveListItemRenderer), если библиотека в виде списка
                if (e.TryGetProperty("musicTwoRowItemRenderer", out var tile))
                {
                    Add(Text(tile, "title"), BrowseId(tile));
                    return false;
                }
                if (e.TryGetProperty("musicResponsiveListItemRenderer", out var row))
                {
                    Add(Text(Column(row, 0), "text"), BrowseId(row));
                    return false;
                }
                next ??= Token(e) ?? (e.TryGetProperty("nextContinuationData", out var nc) && nc.TryGetProperty("continuation", out var c) ? c.GetString() : null);   // у сетки библиотеки ключ продолжения в старом виде (nextContinuationData)
                return true;
            });
            if (next == null) break;
            try { page = await Browse(s, continuation: next); }
            // сервер отверг продолжение (4xx) — показываем то, что уже есть, а не ошибку.
            // Связь оборвалась, 429 или 5xx (временно) — ошибка, как раньше: иначе неполный список заменил бы полный в кэше
            catch (HttpRequestException ex) when (ex.StatusCode is { } c && (int)c < 500 && (int)c != 429) { break; }
        }
        return result;

        void Add(string name, string? browseId)
        {
            if (browseId == null || !browseId.StartsWith("VL") || name == "") return;   // «Новый плейлист» и не плейлисты пропускаем
            var id = browseId[2..];
            if (seen.Add(id)) result.Add(new Playlist(name, PlaylistUrl(id)));
        }
    }

    // Песни плейлиста — ровно те, что видно на сайте (и в «Понравившейся музыке» тоже)
    public static async Task<List<Track>> LoadTracks(string playlistId)
    {
        var s = await Login();
        var result = new List<Track>();
        var page = await Browse(s, browseId: "VL" + playlistId);

        // Песни лежат в musicPlaylistShelfRenderer. Ниже на странице бывают «Похожие» — их не берём
        JsonElement? shelf = null;
        Walk(page, e =>
        {
            if (shelf == null && e.TryGetProperty("musicPlaylistShelfRenderer", out var sh)) shelf = sh;
            return shelf == null;
        });
        // Списка песен на странице нет вовсе — YouTube поменял формат ответа. Это ошибка, а не пустой плейлист:
        // иначе пустой список молча заменил бы песни в кэше (по ним ещё можно играть)
        if (shelf == null) throw new FormatException("YouTube Music: musicPlaylistShelfRenderer");
        if (!shelf.Value.TryGetProperty("contents", out var first)) return result;   // пустой плейлист

        var next = ReadTracks(first, result);
        for (int n = 0; next != null && n < 50; n++)   // по 100 песен за раз, до 5000
        {
            page = await Browse(s, continuation: next);
            next = null;
            if (page.TryGetProperty("onResponseReceivedActions", out var actions))
                foreach (var a in actions.EnumerateArray())
                    if (a.TryGetProperty("appendContinuationItemsAction", out var append) && append.TryGetProperty("continuationItems", out var items))
                        next = ReadTracks(items, result) ?? next;
        }
        return result;
    }

    // Добавляет песни из списка в result; возвращает ключ продолжения, если список не весь
    static string? ReadTracks(JsonElement items, List<Track> result)
    {
        string? next = null;
        foreach (var item in items.EnumerateArray())
        {
            if (item.TryGetProperty("musicResponsiveListItemRenderer", out var r))
            {
                if (r.TryGetProperty("musicItemRendererDisplayPolicy", out var pol) && pol.GetString() == "MUSIC_ITEM_RENDERER_DISPLAY_POLICY_GREY_OUT") continue;   // серая на сайте — недоступна, не показываем
                // нет videoId — песня удалена или недоступна
                if (!r.TryGetProperty("playlistItemData", out var data) || !data.TryGetProperty("videoId", out var vid)) continue;
                result.Add(new Track
                {
                    Title = Text(Column(r, 0), "text"),
                    Artist = Text(Column(r, 1), "text"),
                    VideoId = vid.GetString() ?? "",
                    Thumb = Thumb(r)
                });
            }
            else next ??= Token(item);
        }
        return next;
    }

    // --- разбор ответа YouTube Music ---

    // Обойти весь ответ; visit возвращает false — внутрь этого объекта не заходим
    static void Walk(JsonElement e, Func<JsonElement, bool> visit)
    {
        if (e.ValueKind == JsonValueKind.Array)
            foreach (var x in e.EnumerateArray()) Walk(x, visit);
        else if (e.ValueKind == JsonValueKind.Object && visit(e))
            foreach (var p in e.EnumerateObject()) Walk(p.Value, visit);
    }

    // Текст вида { runs: [ {text}, {text} ] } — склеиваем куски («Исполнитель & Исполнитель»)
    static string Text(JsonElement? owner, string name)
    {
        if (owner is not { ValueKind: JsonValueKind.Object } o || !o.TryGetProperty(name, out var t)) return "";
        if (!t.TryGetProperty("runs", out var runs)) return "";
        return string.Concat(runs.EnumerateArray().Select(r => r.TryGetProperty("text", out var x) ? x.GetString() : "")).Trim();
    }

    // Колонка строки: 0 — название, 1 — исполнители
    static JsonElement? Column(JsonElement row, int i)
    {
        if (!row.TryGetProperty("flexColumns", out var cols) || cols.GetArrayLength() <= i) return null;
        return cols[i].TryGetProperty("musicResponsiveListItemFlexColumnRenderer", out var c) ? c : null;
    }

    static string? BrowseId(JsonElement r) =>
        r.TryGetProperty("navigationEndpoint", out var nav) && nav.TryGetProperty("browseEndpoint", out var b)
        && b.TryGetProperty("browseId", out var id) ? id.GetString() : null;

    static string? Thumb(JsonElement r) =>
        r.TryGetProperty("thumbnail", out var t) && t.TryGetProperty("musicThumbnailRenderer", out var m)
        && m.TryGetProperty("thumbnail", out var tt) && tt.TryGetProperty("thumbnails", out var list) && list.GetArrayLength() > 0
        && list[0].TryGetProperty("url", out var url) ? url.GetString() : null;

    // «Загрузить ещё»: continuationItemRenderer → continuationEndpoint → continuationCommand → token
    static string? Token(JsonElement e) =>
        e.TryGetProperty("continuationItemRenderer", out var c) && c.TryGetProperty("continuationEndpoint", out var end)
        && end.TryGetProperty("continuationCommand", out var cmd) && cmd.TryGetProperty("token", out var tok) ? tok.GetString() : null;

    // Выйти: стираем вход во встроенном плеере и память программы (следующий аккаунт не увидит чужие плейлисты)
    public static void SignOut()
    {
        generation++;   // загрузки, начатые до выхода, остановятся
        IsSignedIn = false;
        Cache.Clear();
        PlayerWindow.SignOut();
    }
}
