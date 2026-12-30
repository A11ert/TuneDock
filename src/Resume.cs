using System.IO;
using System.Runtime.InteropServices;
using System.Windows;

namespace TuneDock;

// «Играть», когда ничего не играет (компьютер только включили): раньше кнопка просто молчала.
// Теперь встроенный плеер включает песню, которая играла в нём последней (YouTube Music — вместе с её плейлистом).
// Ещё ничего не играло — открываем «Мою музыку»: пусть выберут
static class Resume
{
    // Ссылка на последнюю песню — своя у каждого сервиса. Не в settings.json: там каждая запись перерисовывает все окна
    static string FileOf(bool spotify) => Path.Combine(YouTube.Folder, spotify ? "last-spotify.txt" : "last-ytm.txt");
    static readonly string?[] saved = new string?[2];   // что уже записано: пишем, только когда песня другая

    public static Action? Choose;   // открыть «Мою музыку» (ставит MiniWindow)

    public static void Save(bool spotify, string url)
    {
        ref var last = ref saved[spotify ? 1 : 0];
        if (last == url) return;
        last = url;
        Cache.SafeWrite(FileOf(spotify), url, durable: false);
    }

    // Вышли из аккаунта — его песню не включаем
    public static void Forget(bool spotify)
    {
        saved[spotify ? 1 : 0] = null;
        try { File.Delete(FileOf(spotify)); } catch { }   // файл занят — перезапишется со следующей песней
    }

    static string? Last(bool spotify)
    {
        try
        {
            var url = File.ReadAllText(FileOf(spotify)).Trim();
            return url.StartsWith(spotify ? "https://open.spotify.com/" : "https://music.youtube.com/watch?") ? url : null;
        }
        catch { return null; }   // файла нет — ещё ничего не играло
    }

    // Только из UI-потока (кнопки и пробел)
    public static async void Start()
    {
        if (Media.Starting) return;   // уже включаем — второе нажатие не начинает заново
        var spotify = Settings.Current.SpotifyPlayer;
        if (Last(spotify) is not { } url) { Choose?.Invoke(); return; }
        Media.Starting = true;
        try
        {
            // Запуск WebView2 на миг забирает фокус, а виджет нажимают, не уходя из своей программы, — возвращаем
            var before = GetForegroundWindow();
            if (!spotify) await PlayerWindow.Play(url);
            else if (!await SpotifyWindow.Play(url)) { SpotifyWindow.Open(); return; }   // там ещё не вошли — пусть войдут
            // (только если он у спрятанного плеера: за эти секунды могли сами открыть «Мою музыку» или настройки)
            if (Application.Current.Windows.Cast<Window>().Any(w => w is PlayerWindow or SpotifyWindow && w.IsActive && w.Left < -10000))
                SetForegroundWindow(before);
            for (var i = 0; i < 40 && !Media.HasPlayer; i++) await Task.Delay(500);   // ждём песню до 20 с (дальше её ведёт KickPlay)
        }
        catch (Exception e) { App.Log(e); Choose?.Invoke(); }   // нет WebView2 или он не запустился
        finally { Media.Starting = false; }
    }

    [DllImport("user32.dll")] static extern IntPtr GetForegroundWindow();
    [DllImport("user32.dll")] static extern bool SetForegroundWindow(IntPtr hwnd);
}
