using System.IO;
using System.Text;
using System.Text.Json;

namespace TuneDock;

// Память программы: списки песен и плейлистов лежат на диске, поэтому открываются мгновенно.
// Свежие данные из YouTube подтягиваются в фоне и тихо заменяют старые
static class Cache
{
    static readonly string Dir = Path.Combine(YouTube.Folder, "cache");
    static readonly Dictionary<string, List<Track>> memory = new();

    // Песни плейлиста (null — ещё ни разу не загружали)
    public static List<Track>? Tracks(string playlistId)
    {
        if (memory.TryGetValue(playlistId, out var t)) return t;
        var loaded = Read<List<Track>>("tracks-" + playlistId);
        if (loaded != null) memory[playlistId] = loaded;
        return loaded;
    }

    // Есть ли песни плейлиста в памяти или на диске (сам файл не читаем — так быстрее)
    public static bool Has(string playlistId) =>
        memory.ContainsKey(playlistId) || File.Exists(Path.Combine(Dir, "tracks-" + playlistId + ".json"));

    public static void SaveTracks(string playlistId, List<Track> tracks)
    {
        memory[playlistId] = tracks;
        Write("tracks-" + playlistId, tracks);
    }

    // Плейлисты из аккаунта YouTube Music
    public static List<Playlist>? Playlists() => Read<List<Playlist>>("playlists");
    public static void SavePlaylists(List<Playlist> list) => Write("playlists", list);

    // Тот же ли список песен (по id видео и порядку)
    public static bool Same(List<Track> a, List<Track> b) =>
        a.Select(t => t.VideoId).SequenceEqual(b.Select(t => t.VideoId));

    static T? Read<T>(string name)
    {
        try { return JsonSerializer.Deserialize<T>(File.ReadAllText(Path.Combine(Dir, name + ".json"))); }
        catch { return default; }   // файла нет или он битый — просто загрузим заново
    }

    // не смогли записать — ничего страшного, в следующий раз загрузим из сети.
    // До диска не доводим: битый файл Read считает отсутствующим и загрузит заново, а доведение — до десятков мс
    // в UI-потоке на каждый плейлист (на медленном диске дёргались строки, которые как раз появляются)
    static void Write<T>(string name, T value) => SafeWrite(Path.Combine(Dir, name + ".json"), JsonSerializer.Serialize(value), durable: false);

    // Пишем сначала во временный файл, потом подменяем: если программа упадёт посреди записи, старый файл останется целым.
    // Файл занят (антивирус, OneDrive) — не падаем, программа работает дальше
    public static void SafeWrite(string path, string text, bool durable = true)
    {
        try
        {
            Directory.CreateDirectory(Path.GetDirectoryName(path)!);
            // Сначала доводим данные до диска, потом подменяем: при выключении питания/синем экране сразу после записи
            // NTFS может сохранить переименование, но не содержимое — остался бы пустой файл из нулей (настройки сбросились бы)
            using (var f = File.Create(path + ".tmp")) { f.Write(Encoding.UTF8.GetBytes(text)); f.Flush(durable); }
            File.Move(path + ".tmp", path, true);
        }
        catch { }
    }

    // Вышли из аккаунта — забываем песни и плейлисты прошлого аккаунта (иначе следующий увидит чужие «Понравившиеся»)
    public static void Clear()
    {
        memory.Clear();
        try { if (Directory.Exists(Dir)) Directory.Delete(Dir, true); }
        catch { }   // файл занят — не страшно, при следующем входе перезапишется
    }
}
