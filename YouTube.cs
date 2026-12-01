using System.ComponentModel;
using System.IO;
using Google.Apis.Auth.OAuth2;
using Google.Apis.Services;
using Google.Apis.Util.Store;
using Google.Apis.YouTube.v3;

namespace TuneDock;

// Песня в плейлисте. IsNow — играет ли она сейчас (подсвечиваем в списке)
public class Track : INotifyPropertyChanged
{
    public string Title { get; init; } = "";
    public string Artist { get; init; } = "";
    public string VideoId { get; init; } = "";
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

// Вход через Google, плейлисты из аккаунта YouTube Music и песни в них
static class YouTube
{
    // Папка с данными программы: %AppData%\TuneDock
    public static readonly string Folder = PrepareFolder();

    // Программа раньше называлась MusicFlyout. При первом запуске под новым именем переносим старую папку
    // (вход в Google, вход в YouTube Music, кэш, настройки), чтобы ничего не пришлось настраивать заново.
    // Не получилось перенести (файл занят) — просто продолжаем работать со старой папкой
    static string PrepareFolder()
    {
        var appData = Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData);
        var folder = Path.Combine(appData, "TuneDock");
        var old = Path.Combine(appData, "MusicFlyout");
        try
        {
            if (!Directory.Exists(folder) && Directory.Exists(old)) Directory.Move(old, folder);
        }
        catch
        {
            if (Directory.Exists(old)) return old;
        }
        return folder;
    }

    // Ключ приложения из Google Cloud (кладёт сам пользователь, см. README)
    public static string SecretFile => Path.Combine(Folder, "client_secret.json");
    static string TokenFolder => Path.Combine(Folder, "google-token");

    public static bool HasSecret => File.Exists(SecretFile);
    public static bool IsSignedIn => Directory.Exists(TokenFolder) && Directory.EnumerateFiles(TokenFolder).Any();

    static Task<YouTubeService>? service;

    // Все, кто попросил сервис одновременно, ждут один и тот же вход (а не открывают по своему окну входа).
    // Не вышло (ошибка или время вышло) — в следующий раз пробуем заново
    static Task<YouTubeService> Service()
    {
        if (service == null || service.IsFaulted || service.IsCanceled) service = Create();
        return service;
    }

    // Первый раз откроет браузер для входа, дальше берёт сохранённый токен
    static async Task<YouTubeService> Create()
    {
        var secrets = GoogleClientSecrets.FromFile(SecretFile).Secrets;   // файл сразу закрывается, а не висит открытым всё время входа
        using var timeout = new CancellationTokenSource(TimeSpan.FromMinutes(3));   // закрыли вкладку входа — не ждём вечно
        var credential = await GoogleWebAuthorizationBroker.AuthorizeAsync(
            secrets,
            new[] { YouTubeService.Scope.YoutubeReadonly },
            "user", timeout.Token, new FileDataStore(TokenFolder, true));
        return new YouTubeService(new BaseClientService.Initializer
        {
            HttpClientInitializer = credential,
            ApplicationName = "TuneDock"
        });
    }

    public static async Task<List<Playlist>> LoadMyPlaylists()
    {
        var yt = await Service();

        // LM — «Понравившаяся музыка», есть у каждого аккаунта YouTube Music
        var result = new List<Playlist> { new(Loc.T("LikedMusic"), "https://music.youtube.com/playlist?list=LM", false) };

        string? page = null;
        do
        {
            var request = yt.Playlists.List("snippet");
            request.Mine = true;
            request.MaxResults = 50;
            request.PageToken = page;
            var response = await request.ExecuteAsync();
            foreach (var p in response.Items)
                result.Add(new Playlist(p.Snippet.Title, "https://music.youtube.com/playlist?list=" + p.Id, false));
            page = response.NextPageToken;
        } while (page != null);

        return result;
    }

    // Песни плейлиста. «Понравившаяся музыка» (LM) Google программам не отдаёт — берём «понравившиеся видео» (LL)
    // и оставляем из них только музыку, как делает сам YouTube Music
    public static async Task<List<Track>> LoadTracks(string playlistId)
    {
        var yt = await Service();   // берём один раз: если выйдут из аккаунта посреди загрузки, вход не откроется
        var liked = playlistId == "LM";
        var all = await LoadItems(yt, playlistId, liked ? 500 : 200);

        // Подробности о видео: категория (10 = «Музыка») и описание (там список исполнителей)
        // Спрашиваем пачками по 50 и все пачки сразу — так в разы быстрее
        var answers = await Task.WhenAll(all.Chunk(50).Select(chunk =>
        {
            var request = yt.Videos.List("snippet");
            request.Id = string.Join(",", chunk.Select(t => t.VideoId));
            return request.ExecuteAsync();
        }));
        // Одна песня может быть в плейлисте дважды — берём её один раз, иначе ToDictionary падает
        var info = answers.SelectMany(a => a.Items).DistinctBy(v => v.Id).ToDictionary(v => v.Id, v => v.Snippet);

        var result = new List<Track>();
        foreach (var t in all)
        {
            if (!info.TryGetValue(t.VideoId, out var v)) continue;   // видео недоступно
            if (liked && v.CategoryId != "10") continue;              // не музыка — не показываем
            result.Add(new Track { Title = t.Title, VideoId = t.VideoId, Thumb = t.Thumb,
                                   Artist = ArtistsFrom(v.Description, t.Title) ?? t.Artist });
        }
        return result;
    }

    // У треков YouTube Music в описании есть строка «Название · Исполнитель · Исполнитель»
    static string? ArtistsFrom(string? description, string title)
    {
        foreach (var line in (description ?? "").Split('\n'))
        {
            var parts = line.Split(" · ");
            if (parts.Length >= 2 && parts[0].Trim() == title.Trim())
                return string.Join(", ", parts.Skip(1).Select(p => p.Trim()));
        }
        return null;
    }

    // Просто список видео в плейлисте (до max штук)
    static async Task<List<Track>> LoadItems(YouTubeService yt, string playlistId, int max)
    {
        var result = new List<Track>();
        string? page = null;
        do
        {
            var request = yt.PlaylistItems.List("snippet");
            request.PlaylistId = playlistId == "LM" ? "LL" : playlistId;
            request.MaxResults = 50;
            request.PageToken = page;
            var response = await request.ExecuteAsync();
            foreach (var item in response.Items)
            {
                var s = item.Snippet;
                if (s.Title is "Deleted video" or "Private video") continue;   // удалённые и скрытые пропускаем
                result.Add(new Track
                {
                    Title = s.Title,
                    // У автоканалов YouTube Music имя вида «Исполнитель - Topic»
                    Artist = (s.VideoOwnerChannelTitle ?? "").Replace(" - Topic", ""),
                    VideoId = s.ResourceId.VideoId,
                    Thumb = s.Thumbnails?.Default__?.Url
                });
            }
            page = response.NextPageToken;
        } while (page != null && result.Count < max);
        return result;
    }

    public static void SignOut()
    {
        service = null;
        Cache.Clear();   // чтобы следующий аккаунт не увидел чужие плейлисты и «Понравившиеся»
        try { if (Directory.Exists(TokenFolder)) Directory.Delete(TokenFolder, true); }
        catch { }   // файл занят — не падаем
    }
}
