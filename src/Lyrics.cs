using System.Globalization;
using System.IO;
using System.Net;
using System.Net.Http;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;
using System.Windows.Threading;

namespace TuneDock;

// Текст песни для панели над плеером (LyricsWindow): строчки и какую из них сейчас поют. Только если включено в настройках:
// текст ищем на LRCLIB (lrclib.net, бесплатно, без ключа) — туда уходят название, исполнитель (или канал) и длина того,
// что играет в Windows: в любом плеере, видео в браузере тоже. Ищем, только пока играет, а не стоит на паузе.
// Нужен текст со временем каждой строчки: без времени, песня без слов или ничего не нашли — панели нет.
// Найденное лежит в %AppData%\TuneDock\lyrics, и эту песню больше не ищем; «не нашли» — ищем снова через неделю;
// не ответил сервер — повторяем через 20 с (или когда LRCLIB разрешит), до двух раз, потом — когда песня заиграет снова
static class Lyrics
{
    const string Api = "https://lrclib.net/api/";
    const double Lead = 0.15;   // строчку показываем чуть раньше, чем её поют: глаз читает позже, чем слышит
    static readonly string Dir = Path.Combine(YouTube.Folder, "lyrics");
    static readonly HttpClient http = new(new HttpClientHandler { AutomaticDecompression = DecompressionMethods.All })
    {
        Timeout = TimeSpan.FromSeconds(8)
    };

    public static event Action? Changed;                // другой текст (или его не стало) или другая строчка (в UI-потоке)
    public static string[]? Texts { get; private set; } // строчки песни без пустых (проигрышей); null — текста нет
    public static int Current { get; private set; } = -1;   // какую из Texts поют сейчас; -1 — никакую (вступление, проигрыш)
    public static int Upcoming { get; private set; }    // у какой строчки стоять панели: которую поют, а в проигрыше — следующую

    static (double At, string Text)[]? lines;   // строчки текущей песни по времени; null — текста нет
    static double hold;                         // дольше этого строчку не держим: дальше проигрыш
    static double[] starts = [], ends = [];     // когда каждую из Texts начинают и перестают петь
    static string[]? shownTexts;                // для какого текста уже сообщили Changed
    static string song = "";                    // для какой песни lines: название|исполнитель|длина ("" — текст не нужен)
    static (string Title, string Artist, double Len) want;   // из чего собран song: искать надо именно это, а не то, что в Media уже сейчас
    static string asked = "";                   // для какой песни поиск уже начали
    static int retries;                         // сколько раз повторили поиск, когда сервер не ответил
    static CancellationTokenSource? loading;
    static DateTime waitUntil;                  // LRCLIB попросил подождать (слишком много запросов)
    static DateTime lastAt;                     // когда пришёл прошлый ответ: LRCLIB просит не слать запросы вплотную друг к другу
    static readonly DispatcherTimer timer = new();   // до начала следующей строчки
    // Песни листают — ищем, только когда остановились на одной: иначе каждое «следующая» — запрос.
    // Заодно Windows успевает прислать длину новой песни (она приходит чуть позже названия)
    static readonly TimeSpan Settle = TimeSpan.FromSeconds(1.5);
    static readonly DispatcherTimer settle = new() { Interval = Settle };

    public static void Start()
    {
        http.DefaultRequestHeaders.TryAddWithoutValidation("User-Agent", $"TuneDock v{Updates.Current} (https://github.com/A11ert/TuneDock)");
        timer.Tick += (_, _) => Show();
        settle.Tick += (_, _) =>
        {
            settle.Stop();
            if (song != "" && asked != song && Media.IsPlaying) Find();   // за это время поставили на паузу — поищем, когда заиграет
        };
        var ui = Dispatcher.CurrentDispatcher;   // Start зовут из UI-потока, а Media.Changed приходит из фонового
        Media.Changed += () => ui.BeginInvoke(Check);
        Settings.Changed += Check;
        Check();
    }

    // Что играет — та же песня? Другая (или выключили) — старый текст убираем сразу, новый ищем
    static void Check()
    {
        var len = Media.Duration.TotalSeconds;
        var key = Settings.Current.ShowLyrics && Media.RawTitle != "" && len is >= 1 and <= 3600   // у радио и эфиров длины нет
            ? $"{Media.RawTitle}|{Media.Artist}|{Math.Round(len)}" : "";
        if (key != song)
        {
            song = key;
            want = (Media.RawTitle, Media.Artist, Math.Round(len));
            lines = null;
            Build();
            asked = "";
            retries = 0;
            loading?.Cancel();
            settle.Stop();
            settle.Interval = Settle;
            // Песня уже есть в кэше — ничего не отправляем, поэтому текст сразу, без паузы на листание (и на паузе тоже)
            if (song != "" && Cached(song) != null) Find();
        }
        // ищем только то, что правда играет: пауза в браузере при запуске программы — не повод отправлять название
        if (song != "" && asked != song && Media.IsPlaying && !settle.IsEnabled) settle.Start();
        Show();
    }

    static async void Find()
    {
        var key = song;
        var (title, artist, len) = want;
        asked = key;
        var cts = loading = new CancellationTokenSource();
        string lrc;
        try
        {
            var cached = Cached(key);
            lrc = cached ?? await Download(title, artist, len, cts.Token);
            if (cts.IsCancellationRequested || key != song) return;
            if (cached == null) Cache.SafeWrite(FileOf(key), lrc, durable: false);
        }
        catch
        {
            // Нет сети, LRCLIB не ответил или попросил подождать — «не нашли» не запоминаем.
            // Песня та же — пробуем ещё через 20 с (или когда LRCLIB разрешит), до двух раз
            if (cts.IsCancellationRequested || key != song || ++retries > 2) return;
            asked = "";
            var wait = waitUntil - Clock.Now;
            settle.Interval = wait > TimeSpan.FromSeconds(20) ? wait : TimeSpan.FromSeconds(20);
            settle.Start();
            return;
        }
        try { (lines, hold) = Parse(lrc, len); }
        catch { lines = null; }   // кривой текст (его пишут люди) — просто без текста
        Build();
        Show();
    }

    // Строчки для панели: пустые (проигрыш) выкидываем — они нужны только чтобы знать, когда кончилась предыдущая.
    // Строчку перестают петь, когда началась следующая, но не позже чем через hold (дальше проигрыш или конец песни)
    static void Build()
    {
        if (lines == null) { Texts = null; starts = ends = []; return; }
        var all = lines;
        var idx = Enumerable.Range(0, all.Length).Where(k => all[k].Text != "").ToArray();
        starts = idx.Select(k => all[k].At).ToArray();
        ends = idx.Select(k => Math.Min(k + 1 < all.Length ? all[k + 1].At : double.MaxValue, all[k].At + hold)).ToArray();
        Texts = idx.Select(k => all[k].Text).ToArray();
    }

    // Какую строчку поют сейчас: последнюю, что уже началась и ещё не кончилась. Проигрыш — никакую, панель стоит у следующей
    static void Show()
    {
        timer.Stop();
        int now = -1, near = 0;
        if (Texts != null)
        {
            var pos = Media.Position.TotalSeconds + Lead;
            int lo = 0, hi = starts.Length - 1, i = -1;
            while (lo <= hi) { var mid = (lo + hi) / 2; if (starts[mid] <= pos) { i = mid; lo = mid + 1; } else hi = mid - 1; }
            double next;   // когда что-то сменится
            if (i >= 0 && pos < ends[i]) { now = near = i; next = ends[i]; }
            else { near = Math.Min(i + 1, Texts.Length - 1); next = i + 1 < starts.Length ? starts[i + 1] : double.MaxValue; }
            // Ждём до смены, но не дольше секунды: песню могли перемотать
            if (Media.IsPlaying && next < double.MaxValue)
            {
                timer.Interval = TimeSpan.FromSeconds(Math.Clamp(next - pos, 0.05, 1));
                timer.Start();
            }
        }
        // по номеру, а не по тексту: одну и ту же строчку часто поют два раза подряд
        if (Texts == shownTexts && now == Current && near == Upcoming) return;
        shownTexts = Texts;
        Current = now;
        Upcoming = near;
        Changed?.Invoke();
    }

    // Ищем текст со временем строчек. Сначала точный запрос (название, исполнитель, длина ±2 с) — для названия как есть
    // и очищенного от «(Official Video)», «VEVO» и т. п., потом поиск. Чужой длины не берём: у другой версии песни
    // (клип со вступлением, ремастер) строчки поют в другое время. "" — не нашли
    static async Task<string> Download(string title, string artist, double len, CancellationToken ct)
    {
        var variants = Variants(title, artist);
        if (variants.Count == 0) return "";   // без исполнителя LRCLIB не ищет
        foreach (var (t, a) in variants)
        {
            var r = await Get($"get?track_name={E(t)}&artist_name={E(a)}&duration={len.ToString(CultureInfo.InvariantCulture)}", ct);
            if (r is not { ValueKind: JsonValueKind.Object } o) continue;   // 404 — такой песни нет
            if (Flag(o, "instrumental")) return "";
            if (Text(o, "syncedLyrics") is { } synced) return synced;
        }
        // Точный запрос нашёл только текст без времени (у песни бывает несколько записей) или ничего — ищем среди всех записей.
        // Поиск находит и другие песни того же исполнителя («Love» → «Crew Love»): берём только запись с тем же названием
        var (st, sa) = variants[^1];
        if (Squash(st) == Squash(sa)) return "";   // название свелось к имени исполнителя — поиск нашёл бы его другие песни
        var list = await Get($"search?track_name={E(st)}&artist_name={E(sa)}", ct);
        if (list is not { ValueKind: JsonValueKind.Array } all) return "";
        return all.EnumerateArray()
            .Where(x => x.ValueKind == JsonValueKind.Object && !Flag(x, "instrumental") && Text(x, "syncedLyrics") != null && SameSong(x, st, sa)
                && x.TryGetProperty("duration", out var d) && d.ValueKind == JsonValueKind.Number && Math.Abs(d.GetDouble() - len) <= 2)
            .OrderBy(x => Math.Abs(x.GetProperty("duration").GetDouble() - len))
            .Select(x => Text(x, "syncedLyrics")!)
            .FirstOrDefault() ?? "";
    }

    // Запись из поиска — та же песня: название совпадает (без скобок, «feat.» и « - …»), исполнитель тот же или в списке исполнителей
    static bool SameSong(JsonElement x, string title, string artist)
    {
        if (Text(x, "trackName") is not { } t || Text(x, "artistName") is not { } a) return false;
        var (rt, ra, wt, wa) = (Squash(Short(t)), Squash(a), Squash(title), Squash(artist));
        return rt != "" && rt == wt && wa != "" && ra.Contains(wa);
    }

    // Ответ LRCLIB; null — не нашли (404). Остальное (нет сети, ошибка сервера, «подождите») — исключение: такое не запоминаем
    static async Task<JsonElement?> Get(string path, CancellationToken ct)
    {
        var gap = lastAt + TimeSpan.FromMilliseconds(300) - Clock.Now;
        if (gap > TimeSpan.Zero) await Task.Delay(gap, ct);
        if (Clock.Now < waitUntil) throw new HttpRequestException("LRCLIB просил подождать");
        using var res = await http.GetAsync(Api + path, ct);
        lastAt = Clock.Now;
        if (res.StatusCode == HttpStatusCode.NotFound) return null;
        if (res.StatusCode is HttpStatusCode.TooManyRequests or HttpStatusCode.ServiceUnavailable)
        {
            // сколько просят подождать (нет — минута) и ещё до 30 % сверху, как просит LRCLIB
            var wait = res.Headers.RetryAfter?.Delta ?? TimeSpan.FromMinutes(1);
            waitUntil = Clock.Now + wait * (1 + Random.Shared.NextDouble() * 0.3);
        }
        res.EnsureSuccessStatusCode();
        return JsonSerializer.Deserialize<JsonElement>(await res.Content.ReadAsStringAsync(ct));
    }

    static string E(string s) => Uri.EscapeDataString(s);
    static bool Flag(JsonElement o, string name) => o.TryGetProperty(name, out var v) && v.ValueKind == JsonValueKind.True;
    static string? Text(JsonElement o, string name) =>
        o.TryGetProperty(name, out var v) && v.ValueKind == JsonValueKind.String && v.GetString() is { Length: > 0 } s ? s : null;

    // Как спросить LRCLIB: название и исполнитель как есть, потом очищенные. LRCLIB сравнивает их почти точно
    // (без регистра и знаков препинания), а Windows часто получает название видео: «Исполнитель - Песня (Official Video)», канал «…VEVO»
    static List<(string Title, string Artist)> Variants(string title, string artist)
    {
        var list = new List<(string, string)>();
        void Add(string t, string a)
        {
            t = t.Trim();
            const string quotes = "\"'“”‘’«»";   // «'How You Like That'» — кавычки вокруг всего названия; внутри («From "Frozen"») не трогаем
            if (t.Length > 1 && quotes.Contains(t[0]) && quotes.Contains(t[^1])) t = t[1..^1].Trim();
            a = a.Trim();
            if (t == "" || a == "" || list.Any(x => Norm(x.Item1) == Norm(t) && Norm(x.Item2) == Norm(a))) return;
            list.Add((t, a));
        }
        Add(title, artist);

        // 1) без «(Official Video)», «[Lyrics]», «M/V»; у канала — без «- Topic», «VEVO», «Official»
        var t1 = Regex.Replace(title, @"\s*[(\[][^)\]]*\b(official|video|audio|lyrics?|visuali[sz]er|mv|m/v|hd|4k|remaster(ed)?|explicit)\b[^)\]]*[)\]]", "", RegexOptions.IgnoreCase);
        t1 = Regex.Replace(t1, @"\s+m/?v$", "", RegexOptions.IgnoreCase).Trim();
        var topic = Regex.IsMatch(artist, @"\s*-\s*topic\s*$", RegexOptions.IgnoreCase);   // «Queen - Topic»: у таких каналов название — просто песня
        var a1 = Regex.Replace(artist, @"\s*-\s*topic\s*$|vevo\s*$|\s+official\s*$", "", RegexOptions.IgnoreCase).Trim();
        var channel = !topic && a1 != artist.Trim();
        // «Исполнитель - Песня» / «Исполнитель | Песня». «Песня - Remastered 2020», «- Live at Wembley», «- From "Frozen"» — это
        // приписка версии, а не исполнитель; но «Laufey - From The Start» — исполнитель и песня: точное имя исполнителя важнее
        var m = Regex.Match(t1, @"^(.+?)\s+[-–|]\s+(.+)$");
        if (m.Success)
        {
            var (x, y) = (m.Groups[1].Value, m.Groups[2].Value);
            var version = Regex.IsMatch(y, @"^((\d{4}\s+)?remaster(ed)?\b|radio edit$|from\s+[""“«']|from\s+the\s+.*\b(soundtrack|motion picture|film|movie|series|musical)\b|live$|live\s+(at|in|from|on)\b|(mono|stereo|acoustic)(\s+(version|mix))?$|.*\bversion$)", RegexOptions.IgnoreCase);
            if (!topic && Squash(x) != "" && Squash(x) == Squash(a1)) (t1, a1) = (y, x);
            else if (version) t1 = x;
            else if (!topic && (a1 == "" || channel || Near(x, a1))) (t1, a1) = (y, x);
        }
        if (a1 == "") return list;
        Add(t1, a1);

        // 2) совсем коротко: без любых скобок, «feat. …» и « - …»
        var t2 = Short(t1);
        Add(t2, a1);
        // 3) и только первый исполнитель: «Clean Bandit & Sean Paul» → «Clean Bandit»
        var a3 = Regex.Split(a1, @"\s*(?:,|&|;|/|•)\s*|\s+(?:x|feat\.?|ft\.?|featuring|and|with)\s+", RegexOptions.IgnoreCase)[0];
        Add(t2, a3);
        return list;
    }

    static string Short(string t)
    {
        t = Regex.Replace(t, @"\s*[(\[][^)\]]*[)\]]", "");
        t = Regex.Replace(t, @"\s+(feat\.?|ft\.?|featuring)\s.*$", "", RegexOptions.IgnoreCase);
        return Regex.Replace(t, @"\s+[-–]\s.*$", "").Trim();
    }

    // Одно и то же имя, записанное по-разному («TheWeeknd» и «The Weeknd»), или одно внутри другого
    static bool Near(string x, string a)
    {
        var (p, q) = (Squash(x), Squash(a));
        return p != "" && q != "" && (p == q || p.Contains(q) || q.Contains(p));
    }

    // Как LRCLIB сравнивает названия: без регистра, знаки препинания — пробелы, апострофы выкидываются
    static string Norm(string s) =>
        Regex.Replace(Regex.Replace(s.ToLowerInvariant().Replace("'", "").Replace("’", ""), @"[`~!@#$%^&*()_|+\-=?;:"",.<>{}\[\]\\/]", " "), @"\s+", " ").Trim();
    static string Squash(string s) => Norm(s).Replace(" ", "");

    // Текст в формате LRC: «[01:23.45] строчка». Бывает несколько меток на строчке, [offset:…], метки слов <01:23.45> внутри
    static readonly Regex Stamp = new(@"\G\[([0-9]{1,3}):([0-9]{1,2})(?:[.:]([0-9]{1,3}))?\]");

    static ((double At, string Text)[]?, double Hold) Parse(string lrc, double len)
    {
        var list = new List<(double At, string Text)>();
        double offset = 0;
        foreach (var raw in lrc.Split('\n'))
        {
            var line = raw.TrimEnd('\r');
            var off = Regex.Match(line, @"^\[offset:\s*([+-]?[0-9]{1,6})\s*\]", RegexOptions.IgnoreCase);
            if (off.Success) { offset = int.Parse(off.Groups[1].Value, CultureInfo.InvariantCulture) / 1000.0; continue; }
            var at = new List<double>();
            var pos = 0;
            for (var s = Stamp.Match(line); s.Success; s = Stamp.Match(line, pos))
            {
                var frac = s.Groups[3].Success ? double.Parse("0." + s.Groups[3].Value, CultureInfo.InvariantCulture) : 0;
                at.Add(int.Parse(s.Groups[1].Value, CultureInfo.InvariantCulture) * 60 + int.Parse(s.Groups[2].Value, CultureInfo.InvariantCulture) + frac);
                pos = s.Index + s.Length;
            }
            if (at.Count == 0) continue;   // [ar:…], [ti:…] и строчки без времени
            var text = Regex.Replace(line[pos..], @"<[0-9]{1,3}:[0-9]{1,2}(?:[.:][0-9]{1,3})?>", "").Trim();
            if (text.Trim('♪', '♫', '♬', ' ') == "") text = "";   // проигрыш
            foreach (var t in at) if (t - offset <= len) list.Add((t - offset, text));
        }
        if (!list.Any(l => l.Text != "")) return (null, 0);
        var sorted = list.OrderBy(l => l.At).ToArray();   // OrderBy не меняет порядок строчек с одинаковым временем
        // Сколько держать строчку: вдвое дольше обычного промежутка между строчками этой песни, но не меньше 8 с
        // (в медленной песне строчки длинные — иначе между ними мелькал бы исполнитель)
        var gaps = Enumerable.Range(0, sorted.Length - 1).Where(k => sorted[k].Text != "")
            .Select(k => sorted[k + 1].At - sorted[k].At).Where(g => g > 0).OrderBy(g => g).ToArray();
        var median = gaps.Length > 0 ? gaps[gaps.Length / 2] : 4;
        return (sorted, Math.Max(8, 2 * median));
    }

    // Файл песни в кэше: текст LRC; пустой — «не нашли» (через неделю спросим снова: тексты на LRCLIB добавляют)
    static string FileOf(string key) => Path.Combine(Dir, Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(key)))[..20] + ".lrc");

    static string? Cached(string key)
    {
        try
        {
            var f = new FileInfo(FileOf(key));
            if (!f.Exists || f.Length == 0 && DateTime.UtcNow - f.LastWriteTimeUtc > TimeSpan.FromDays(7)) return null;
            var text = File.ReadAllText(f.FullName);
            return text.Contains('\0') ? null : text;   // после выключения питания файл бывает из нулей — спросим заново и перезапишем
        }
        catch { return null; }   // не прочитался — спросим заново
    }
}
