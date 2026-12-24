using System.Diagnostics;
using System.IO;
using System.Net;
using System.Net.Http;
using System.Net.Http.Headers;
using System.Net.Sockets;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;

namespace TuneDock;

// Spotify отказал — текст уже готов для экрана
public class SpotifyException(string message) : Exception(message) { }

// Плейлисты и любимые треки Spotify для «Моей музыки» — через официальный Spotify Web API (только чтение).
// Нужен Client ID приложения с developer.spotify.com: его владельцу нужен Premium, а остальных (до 5 человек) владелец
// добавляет там в User Management — им хватает и бесплатного аккаунта.
// Вход — в обычном браузере (OAuth с PKCE, без секретного ключа). Пароль программа не видит.
// Играет музыку не это, а встроенный Spotify (SpotifyWindow): включать песни через API можно только с Premium
static class Spotify
{
    const int Port = 43117;   // этот адрес вписан в приложение на developer.spotify.com — менять нельзя
    public static readonly string Redirect = $"http://127.0.0.1:{Port}/callback";
    const string Scope = "playlist-read-private playlist-read-collaborative user-library-read";
    internal static string Accounts = "https://accounts.spotify.com", Api = "https://api.spotify.com/v1";   // тест подставляет свои

    // Вход: Client ID и ключ обновления. Файл зашифрован Windows — на другом компьютере или у другого пользователя не откроется.
    // Плейлисты и песни на диск не пишем (так велят правила API) — только в памяти, пока программа запущена
    record Saved(string ClientId, string? Refresh, string? Name, bool Expired = false);
    internal static string File = Path.Combine(YouTube.Folder, "spotify.dat");
    static readonly byte[] salt = Encoding.UTF8.GetBytes("TuneDock.Spotify");
    static Saved? saved;
    static bool loaded;

    static Saved? Now
    {
        get
        {
            if (loaded) return saved;
            loaded = true;
            try { saved = JsonSerializer.Deserialize<Saved>(ProtectedData.Unprotect(Convert.FromBase64String(System.IO.File.ReadAllText(File)), salt, DataProtectionScope.CurrentUser)); }
            catch { }   // файла нет, он битый или с другого компьютера — просто не подключены
            return saved;
        }
    }

    static void Save(Saved s)
    {
        saved = s; loaded = true;
        Cache.SafeWrite(File, Convert.ToBase64String(ProtectedData.Protect(JsonSerializer.SerializeToUtf8Bytes(s), salt, DataProtectionScope.CurrentUser)));
    }

    public static bool Connected => Now?.Refresh != null;
    public static bool Expired => Now?.Expired == true;   // отключились не сами: вход старше полугода или доступ отозвали на сайте Spotify
    public static string ClientId => Now?.ClientId ?? "";
    public static string Name => Now?.Name ?? "";
    public static event Action? Changed;   // подключили или отключили; из любого потока

    static readonly HttpClient http = new(new SocketsHttpHandler
    {
        UseCookies = false, ConnectCallback = YouTube.Connect, AutomaticDecompression = DecompressionMethods.All
    }) { Timeout = TimeSpan.FromSeconds(20) };

    static string? token;                  // ключ на час, только в памяти
    static DateTime tokenUntil;
    static int generation;                 // растёт при каждом входе и выходе: загрузка, начатая до него, свой ответ выбрасывает
    static readonly object sync = new();   // вход, выход и запись загруженного — по одному, иначе ответ прошлого входа мог бы лечь после выхода
    static readonly SemaphoreSlim auth = new(1, 1);   // ключ обновляем по одному: старый ключ обновления после этого может не работать

    // ---------- вход и выход ----------

    static string Random(int bytes) => Base64Url(RandomNumberGenerator.GetBytes(bytes));
    static string Base64Url(byte[] b) => Convert.ToBase64String(b).TrimEnd('=').Replace('+', '-').Replace('/', '_');

    // Открывает вход в браузере, ждёт ответа до 5 минут. Отмена — через cancel (OperationCanceledException)
    public static async Task Connect(string clientId, CancellationToken cancel)
    {
        clientId = clientId.Trim();
        if (clientId.Length == 0 || !clientId.All(char.IsAsciiLetterOrDigit)) throw new SpotifyException(Loc.T("SpotifyBadClient"));
        string verifier = Random(48), state = Random(16);
        var listener = new TcpListener(IPAddress.Loopback, Port);
        listener.Start();   // порт занят — SocketException, его покажут настройки
        string code;
        try
        {
            OpenBrowser(Accounts + "/authorize?" + Query(("client_id", clientId), ("response_type", "code"), ("redirect_uri", Redirect), ("state", state),
                ("scope", Scope), ("code_challenge_method", "S256"), ("code_challenge", Base64Url(SHA256.HashData(Encoding.ASCII.GetBytes(verifier))))));
            using var limit = CancellationTokenSource.CreateLinkedTokenSource(cancel);
            limit.CancelAfter(TimeSpan.FromMinutes(5));
            code = await Callback(listener, state, limit.Token).ConfigureAwait(false);
        }
        finally { listener.Stop(); }

        var t = await Token(cancel, ("grant_type", "authorization_code"), ("code", code), ("redirect_uri", Redirect), ("client_id", clientId), ("code_verifier", verifier)).ConfigureAwait(false);
        blockedUntil = default;   // лимит запросов был у прошлого Client ID
        // Имя — для подписи в настройках. Отказ (почты нет в User Management) показываем сразу, а не потом в пустом списке
        var me = await Get("/me", t.Access, cancel).ConfigureAwait(false);
        lock (sync)
        {
            cancel.ThrowIfCancellationRequested();
            Forget();   // мог войти другой человек
            Save(new(clientId, t.Refresh, Str(me, "display_name")));
            Use(t);
        }
        Changed?.Invoke();
    }

    internal static Action<string> OpenBrowser = url => Process.Start(new ProcessStartInfo(url) { UseShellExecute = true });

    // Client ID оставляем — подключиться снова можно одной кнопкой. Нажали «Подключить» с пустым полем — и напоминание о прошлом входе не нужно
    public static void ForgetExpired() { if (Expired) Disconnect(); }

    // expired — отключились не сами: «Моя музыка» напомнит подключиться снова
    public static void Disconnect(bool expired = false)
    {
        lock (sync)
        {
            Forget();
            if (Now != null) Save(Now with { Refresh = null, Name = null, Expired = expired });
        }
        Changed?.Invoke();
    }

    static void Forget() { generation++; token = null; lists = null; tracks.Clear(); }   // только под sync

    // Ждём, пока Spotify вернёт браузер на наш адрес. Чужие запросы (значок сайта, неверный state) пропускаем.
    // Браузер открывает и пустые соединения «про запас» — каждое обслуживаем отдельно, чтобы не ждать молчащее
    static async Task<string> Callback(TcpListener listener, string state, CancellationToken cancel)
    {
        var got = new TaskCompletionSource<string>(TaskCreationOptions.RunContinuationsAsynchronously);
        _ = Task.Run(async () =>
        {
            try { while (true) _ = Answer(await listener.AcceptTcpClientAsync(cancel).ConfigureAwait(false)); }
            catch { }   // дождались, отменили или вышло время
        });
        return await got.Task.WaitAsync(cancel).ConfigureAwait(false);

        async Task Answer(TcpClient client)
        {
            try
            {
                using var _ = client;
                var stream = client.GetStream();
                using var reader = new StreamReader(stream, Encoding.ASCII, false, 1024, leaveOpen: true);
                var line = await reader.ReadLineAsync(cancel).AsTask().WaitAsync(TimeSpan.FromSeconds(30), cancel).ConfigureAwait(false);   // GET /callback?… HTTP/1.1
                while (await reader.ReadLineAsync(cancel).AsTask().WaitAsync(TimeSpan.FromSeconds(5), cancel).ConfigureAwait(false) is { Length: > 0 }) { }
                var path = line?.Split(' ') is ["GET", var p, ..] ? p : "";
                var q = path.StartsWith("/callback?")
                    ? path[10..].Split('&').Select(x => x.Split('=', 2)).Where(x => x.Length == 2).GroupBy(x => x[0]).ToDictionary(g => g.Key, g => Uri.UnescapeDataString(g.First()[1]))
                    : new();
                var ours = q.GetValueOrDefault("state") == state && (q.ContainsKey("code") || q.ContainsKey("error"));
                var ok = ours && q.ContainsKey("code");
                var body = Encoding.UTF8.GetBytes(!ours ? "" : "<!doctype html><meta charset=utf-8><title>TuneDock</title><body style='font:20px Segoe UI;margin:3em'>" + Loc.T(ok ? "SpotifyDonePage" : "SpotifyCancelled"));
                await stream.WriteAsync(Encoding.ASCII.GetBytes($"HTTP/1.1 {(ours ? "200 OK" : "404 Not Found")}\r\nContent-Type: text/html; charset=utf-8\r\nContent-Length: {body.Length}\r\nConnection: close\r\n\r\n"), cancel).ConfigureAwait(false);
                await stream.WriteAsync(body, cancel).ConfigureAwait(false);
                if (ok) got.TrySetResult(q["code"]);
                else if (ours) got.TrySetException(new SpotifyException(Loc.T("SpotifyCancelled")));
            }
            catch { }   // соединение оборвалось — ждём следующее
        }
    }

    record Tokens(string Access, string? Refresh, int Seconds);

    static void Use(Tokens t) { token = t.Access; tokenUntil = Clock.Now.AddSeconds(t.Seconds - 60); }

    static async Task<Tokens> Token(CancellationToken cancel, params (string, string)[] form)
    {
        using var r = await http.PostAsync(Accounts + "/api/token", new StringContent(Query(form), Encoding.UTF8, "application/x-www-form-urlencoded"), cancel).ConfigureAwait(false);
        var text = await r.Content.ReadAsStringAsync().ConfigureAwait(false);
        if (!r.IsSuccessStatusCode)
        {
            var why = "";
            try { why = JsonDocument.Parse(text).RootElement.GetProperty("error").GetString() ?? ""; } catch { }
            throw new SpotifyException(why switch
            {
                "invalid_client" => Loc.T("SpotifyBadClient"),
                "invalid_grant" => Loc.T("SpotifyExpired"),   // вход старше полугода или доступ отозвали на сайте Spotify
                _ => $"Spotify: {(int)r.StatusCode} {why}"
            }) { Data = { ["grant"] = why == "invalid_grant" } };
        }
        var j = JsonDocument.Parse(text).RootElement;
        return new(j.GetProperty("access_token").GetString()!, j.TryGetProperty("refresh_token", out var f) ? f.GetString() : null,
            j.TryGetProperty("expires_in", out var s) ? s.GetInt32() : 3600);
    }

    // Действующий ключ; старый (или отвергнутый сервером — bad) меняем на новый
    static async Task<string> Access(string? bad)
    {
        await auth.WaitAsync().ConfigureAwait(false);
        try
        {
            if (token != null && token != bad && Clock.Now < tokenUntil) return token;
            if (Now is not { Refresh: { } refresh } s) throw new SpotifyException(Loc.T("SpotifyExpired"));
            var gen = generation;
            Tokens t;
            try { t = await Token(default, ("grant_type", "refresh_token"), ("refresh_token", refresh), ("client_id", s.ClientId)).ConfigureAwait(false); }
            catch (SpotifyException e) when (e.Data["grant"] is true && gen == generation) { Disconnect(expired: true); throw; }
            lock (sync)
            {
                if (gen != generation) throw new SpotifyException(Loc.T("SpotifyExpired"));   // пока обновляли, вышли
                if (t.Refresh != null && t.Refresh != refresh) Save(s with { Refresh = t.Refresh });   // старый ключ обновления больше не работает
                Use(t);
            }
            return t.Access;
        }
        finally { auth.Release(); }
    }

    static string Query(params (string Key, string Value)[] q) => string.Join("&", q.Select(p => p.Key + "=" + Uri.EscapeDataString(p.Value)));

    // ---------- запросы ----------

    static DateTime blockedUntil;   // Spotify попросил подождать — до этого времени не спрашиваем

    // path — «/me» или полный адрес следующей страницы (next). fresh — ключ, который ещё не сохранён (сразу после входа)
    static async Task<JsonElement> Get(string path, string? fresh = null, CancellationToken cancel = default)
    {
        string? bad = null;
        for (var i = 0; ; i++)
        {
            if (Clock.Now < blockedUntil) throw new SpotifyException(Loc.T("SpotifyBusy"));
            var key = fresh ?? await Access(bad).ConfigureAwait(false);
            using var q = new HttpRequestMessage(HttpMethod.Get, path.StartsWith('/') ? Api + path : path);
            // Адрес следующей страницы присылает сервер — свой ключ отдаём только самому Spotify
            if (!q.RequestUri!.AbsoluteUri.StartsWith(Api + "/")) throw new SpotifyException(Loc.T("SpotifyBusy"));
            q.Headers.Authorization = new AuthenticationHeaderValue("Bearer", key);
            using var r = await http.SendAsync(q, cancel).ConfigureAwait(false);
            if (r.IsSuccessStatusCode) return JsonDocument.Parse(await r.Content.ReadAsStringAsync().ConfigureAwait(false)).RootElement;
            switch ((int)r.StatusCode)
            {
                case 401 when i == 0 && fresh == null: bad = key; continue;   // ключ отозвали раньше срока — один раз берём новый
                case 401: throw new SpotifyException(Loc.T("SpotifyExpired"));
                case 403: throw new SpotifyException(Loc.T("SpotifyForbidden"));
                case 404: throw new SpotifyException(Loc.T("SpotifyClosedList"));
                case 429:
                    var wait = r.Headers.RetryAfter?.Delta ?? TimeSpan.FromSeconds(5);
                    if (i < 2 && wait <= TimeSpan.FromSeconds(8)) { await Task.Delay(wait, cancel).ConfigureAwait(false); continue; }
                    blockedUntil = Clock.Now + wait;
                    throw new SpotifyException(Loc.T("SpotifyBusy"));
                case >= 500 when i < 1: await Task.Delay(700, cancel).ConfigureAwait(false); continue;
                default: throw new SpotifyException($"Spotify: {(int)r.StatusCode}");
            }
        }
    }

    public static string Why(Exception e) => e is SpotifyException ? e.Message : e is HttpRequestException or TaskCanceledException ? Loc.T("SpotifyNoAnswer") : e.Message;

    static Tuple<DateTime, List<Playlist>>? lists;   // когда загрузили и что
    static readonly Dictionary<string, (string Version, List<Track> List)> tracks = new();   // только под sync

    // Что уже загружено — показать сразу, без ожидания
    public static List<Playlist>? Loaded => lists?.Item2;
    public static List<Track>? LoadedTracks(Playlist p) { lock (sync) return tracks.TryGetValue(p.Spotify!, out var t) ? t.List : null; }

    static string? Str(JsonElement e, string name) => e.ValueKind == JsonValueKind.Object && e.TryGetProperty(name, out var v) && v.ValueKind == JsonValueKind.String ? v.GetString() : null;

    // «Любимые треки» и все плейлисты: свои, общие и те, на которые подписаны. Чаще раза в 5 секунд не спрашиваем
    public static async Task<List<Playlist>> Playlists()
    {
        if (lists is { } l && Clock.Now - l.Item1 < TimeSpan.FromSeconds(5)) return l.Item2;   // удалили плейлист в Spotify — открыли окно снова, и его уже нет
        var gen = generation;
        var all = new List<Playlist> { new(Loc.T("LikedSongs"), "https://open.spotify.com/collection/tracks", Liked) };
        for (var next = "/me/playlists?limit=50"; next != null;)
        {
            var page = await Get(next).ConfigureAwait(false);
            foreach (var p in page.GetProperty("items").EnumerateArray())
                if (Str(p, "id") is { } id && Str(p, "name") is { } name)
                    all.Add(new(name.Trim() == "" ? "—" : name, "https://open.spotify.com/playlist/" + Uri.EscapeDataString(id), id, Str(p, "snapshot_id")));
            next = Str(page, "next");
        }
        lock (sync)
        {
            if (gen != generation) throw new SpotifyException(Loc.T("SpotifyExpired"));
            lists = new(Clock.Now, all);
        }
        return all;
    }

    public const string Liked = "liked";   // вместо id плейлиста

    // Песни плейлиста. Не поменялся с прошлого раза — из памяти. first — первая страница сразу, пока грузятся остальные
    public static async Task<List<Track>> Tracks(Playlist p, Action<List<Track>>? first = null)
    {
        var gen = generation;
        var liked = p.Spotify == Liked;
        (string Version, List<Track> List)? old;
        lock (sync) old = tracks.TryGetValue(p.Spotify!, out var o) ? o : null;
        var version = p.Snapshot ?? "";
        if (!liked && version != "" && old?.Version == version) return old.Value.List;

        var all = new List<Track>();
        var next = liked ? "/me/tracks?limit=50" : $"/playlists/{Uri.EscapeDataString(p.Spotify!)}/items?limit=100";
        for (var n = 0; next != null; n++)
        {
            var page = await Get(next).ConfigureAwait(false);
            foreach (var row in page.GetProperty("items").EnumerateArray())
                if (Song(row) is { } t) all.Add(t);
            next = Str(page, "next");
            if (n > 0) continue;
            if (liked)   // у любимых треков нет номера версии — сверяем количество и начало списка
            {
                version = page.GetProperty("total").GetInt32() + " " + string.Join(",", all.Select(t => t.VideoId));
                if (old?.Version == version) return old.Value.List;
            }
            if (next != null && old == null && gen == generation) first?.Invoke(all.ToList());
        }
        lock (sync)
        {
            if (gen != generation) throw new SpotifyException(Loc.T("SpotifyExpired"));   // пока грузили, вышли из аккаунта
            tracks[p.Spotify!] = (version, all);
        }
        return all;
    }

    // Строка списка -> песня; null — подкаст, файл с компьютера или песня, которой в Spotify больше нет
    static Track? Song(JsonElement row)
    {
        if (row.ValueKind != JsonValueKind.Object) return null;
        if (!row.TryGetProperty("item", out var t) && !row.TryGetProperty("track", out t)) return null;
        if (Str(t, "id") is not { } id || Str(t, "name") is not { } name || (Str(t, "type") ?? "track") != "track") return null;
        var artists = t.TryGetProperty("artists", out var a) && a.ValueKind == JsonValueKind.Array ? a.EnumerateArray().Select(x => Str(x, "name")).Where(x => !string.IsNullOrEmpty(x)) : [];
        string? cover = null;   // картинки идут от большой к маленькой — берём последнюю не меньше 64 точек
        if (t.TryGetProperty("album", out var al) && al.ValueKind == JsonValueKind.Object && al.TryGetProperty("images", out var im) && im.ValueKind == JsonValueKind.Array)
            foreach (var x in im.EnumerateArray())
                if (cover == null || !x.TryGetProperty("height", out var h) || h.ValueKind != JsonValueKind.Number || h.GetInt32() >= 64) cover = Str(x, "url") ?? cover;
        return new Track { Title = name, Artist = string.Join(", ", artists), VideoId = id, Thumb = cover };
    }

    // Что открыть во встроенном Spotify, чтобы заиграло. autoplay=true — сайт сам начинает играть (проверено на бесплатном аккаунте).
    // После песни сайт ставит похожие, а не следующую из плейлиста (context= в ссылке он не учитывает). Сами следующую не открываем:
    // на бесплатном аккаунте между песнями идёт реклама, и переход мог бы её оборвать. Подряд играет «Играть всё»
    public static string PlayAll(Playlist p) => p.Url + "?autoplay=true";
    public static string Play(Track t) => "https://open.spotify.com/track/" + Uri.EscapeDataString(t.VideoId) + "?autoplay=true";
}
