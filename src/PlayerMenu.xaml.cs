using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;

namespace TuneDock;

// Меню правой кнопкой по виджету или мини-плееру: каким плеером управлять (TuneDock сам выбирает играющий,
// но если их несколько, может выбрать не тот) и настройки. Обычное окошко со стеклом, как «Моя музыка»
public partial class PlayerMenu : Window
{
    // Строчка со своим плеером; Id = null — «автоматически»
    public record Row(string? Id, string Name, string Song, string Check);

    static PlayerMenu? current;
    static int asked;   // номер последнего открытия: пока спрашивали плееры, могли щёлкнуть ещё раз
    bool leaving;

    public static bool IsOpen => current != null;
    public static void CloseNow() { asked++; current?.Close(); }

    // Открываем у мыши. Меню уже открыто — нажатие кнопки его закрыло (оно потеряло фокус), а отпускание откроет на новом месте,
    // как обычные меню Windows. Первая строка — если меню фокуса не получило и само закрыться не могло
    public static async void Toggle(Window owner, MouseEventArgs e)
    {
        if (current != null) { CloseNow(); return; }
        var p = e.GetPosition(owner);
        var at = new Point(owner.Left + p.X, owner.Top + p.Y);
        var id = ++asked;
        var rows = MakeRows(await Media.Players());   // песни спрашиваем у самих плееров, это доли секунды (не ответил — через 1 с покажем без песни)
        if (id != asked || current != null) return;
        current = new PlayerMenu(rows, at);
        current.Show();
        current.Activate();
    }

    static List<Row> MakeRows(List<(string Id, string Song)> players)
    {
        static string Check(bool on) => on ? "\uE73E" : "";
        var chosen = Media.Chosen;
        var rows = new List<Row> { new(null, Loc.T("PlayerAuto"), Loc.T("PlayerAutoHint"), Check(chosen == null)) };
        rows.AddRange(players.Select(p => new Row(p.Id, NameOf(p.Id), p.Song == "" ? Loc.T("Untitled") : p.Song, Check(p.Id == chosen))));
        // Выбранный плеер сейчас закрыт — всё равно показываем: иначе непонятно, почему не выбрано ничего
        if (chosen != null && players.All(p => p.Id != chosen)) rows.Add(new(chosen, NameOf(chosen), Loc.T("PlayerClosed"), Check(true)));
        return rows;
    }

    PlayerMenu(List<Row> rows, Point at)
    {
        InitializeComponent();
        Rows.ItemsSource = rows;

        // Над мышью; высота — по содержимому, поэтому до первого показа окно за экраном
        var a = SystemParameters.WorkArea;
        MaxHeight = Math.Min(MaxHeight, a.Height - 24);
        Left = Math.Clamp(at.X - 40, a.Left + 12, a.Right - Width - 12);
        Top = -10000;
        Body.Opacity = 0;
        SourceInitialized += (_, _) => Glass.Apply(this);
        ContentRendered += (_, _) =>
        {
            if (leaving) return;
            var top = Math.Clamp(at.Y - ActualHeight - 8, a.Top + 12, Math.Max(a.Top + 12, a.Bottom - ActualHeight - 12));
            Top = top + 12;
            Anim.SlideWindow(this, TopProperty, top, 160);
            Anim.To(Body, OpacityProperty, 1, 140);
        };

        KeyDown += (_, e) => { if (e.Key == Key.Escape) Close(); };
        Closing += (_, _) => leaving = true;
        Deactivated += (_, _) => { if (!leaving) Close(); };   // клик в любое другое место
        Closed += (_, _) => { if (current == this) current = null; };
    }

    void OnPlayer(object s, RoutedEventArgs e)
    {
        Media.Choose(((Row)((Button)s).DataContext).Id);
        Close();
    }

    void OnSettings(object s, RoutedEventArgs e)
    {
        Close();
        SettingsWindow.Open();
    }

    // --- Имя программы ---
    // У встроенного плеера источник — msedgewebview2, а работает всегда один сервис. Остальные называем, как в меню «Пуск»
    static string NameOf(string id)
    {
        if (id.Contains("msedgewebview2"))
        {
            if (Settings.Current.SpotifyPlayer && SpotifyWindow.IsRunning) return "Spotify";
            if (PlayerWindow.IsRunning) return "YouTube Music";
        }
        try
        {
            SHCreateItemFromParsingName("shell:AppsFolder\\" + id, IntPtr.Zero, typeof(IShellItem).GUID, out var item);
            item.GetDisplayName(0, out var name);
            if (!string.IsNullOrEmpty(name)) return name;
        }
        catch { }   // такой программы в «Пуске» нет — берём имя файла
        if (id.Length == 16 && id.All(Uri.IsHexDigit)) return "Firefox";   // он называется хэшем папки установки
        var file = id[(id.LastIndexOfAny(new[] { '\\', '!' }) + 1)..];
        return file.EndsWith(".exe", StringComparison.OrdinalIgnoreCase) ? file[..^4] : file;
    }

    [DllImport("shell32.dll", CharSet = CharSet.Unicode, PreserveSig = false)]
    static extern void SHCreateItemFromParsingName(string path, IntPtr context, in Guid iid, out IShellItem item);

    [ComImport, Guid("43826d1e-e718-42ee-bc55-a1e261c37bfe"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    interface IShellItem
    {
        void BindToHandler();   // первые два метода не зовём — они нужны только для порядка
        void GetParent();
        void GetDisplayName(uint kind, [MarshalAs(UnmanagedType.LPWStr)] out string name);
    }
}
