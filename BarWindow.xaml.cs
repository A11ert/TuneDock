using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Threading;
using Microsoft.Win32;

namespace TuneDock;

// Виджет в панели задач Windows (как Taskbar Widget во FluentFlyout)
public partial class BarWindow : Window
{
    [DllImport("user32.dll", CharSet = CharSet.Unicode)] static extern IntPtr FindWindow(string cls, string? title);
    [DllImport("user32.dll", CharSet = CharSet.Unicode)] static extern IntPtr FindWindowEx(IntPtr parent, IntPtr after, string cls, string? title);
    [DllImport("user32.dll")] static extern bool GetWindowRect(IntPtr hwnd, out Rect r);
    struct Rect { public int Left, Top, Right, Bottom; }

    public event Action? Clicked;              // просто клик — открыть плейлисты
    public event Action<Point>? PulledOut;     // вытащили вверх из панели — снова обычный плеер
    public event Action? Moved;                // передвинули вдоль панели

    public double CustomLeft = -1;             // «где отпустил» (если выбрано в настройках)
    public bool Dragging;                      // виджет сейчас тащат мышью
    string? shownTitle;

    public BarWindow()
    {
        InitializeComponent();
        SourceInitialized += (_, _) => Glass.NoActivate(this);   // клик не отбирает фокус
        // Скруглённые углы по текущему размеру (виджет становится уже, если на панели мало места)
        SizeChanged += (_, _) => Root.Clip = new RectangleGeometry(new System.Windows.Rect(0, 0, ActualWidth, ActualHeight), 6, 6);
        // спрятали — бегущая строка останавливается, показали — запускается снова
        IsVisibleChanged += (_, _) => Anim.Marquee(TitleText, TitleBox);
        ApplyTaskbarColors();
        Theme.Changed += ApplyTaskbarColors;
        Closed += (_, _) => Theme.Changed -= ApplyTaskbarColors;

        // Панель задач тоже «поверх всех» — после клика по ней поднимаемся обратно
        var timer = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(300) };
        timer.Tick += (_, _) => { if (IsVisible) Glass.BringToTop(this); };
        timer.Start();
    }

    bool? shownLight;   // какая тема панели задач уже показана

    // Цвет текста — под тему самой панели задач (она бывает тёмной при светлых окнах)
    void ApplyTaskbarColors()
    {
        var light = Registry.GetValue(@"HKEY_CURRENT_USER\Software\Microsoft\Windows\CurrentVersion\Themes\Personalize",
                                      "SystemUsesLightTheme", 0) is int v && v == 1;
        if (light == shownLight) return;   // тема панели задач не менялась — кисти те же, окно не перерисовываем
        shownLight = light;
        Resources["Fg"] = new SolidColorBrush(light ? Colors.Black : Colors.White);
        Resources["Fg2"] = new SolidColorBrush(light ? Color.FromArgb(0x99, 0, 0, 0) : Color.FromArgb(0xBB, 255, 255, 255));
        Resources["Hover"] = new SolidColorBrush(light ? Color.FromArgb(0x14, 0, 0, 0) : Color.FromArgb(0x1F, 255, 255, 255));
    }

    public void ShowTrack()
    {
        var s = Settings.Current;
        TitleText.Text = Media.Title;
        ArtistText.Text = Media.Artist;
        Cover.Source = Media.Cover;
        BgArt.Source = s.TaskbarBlur ? Media.Cover : null;
        PlayButton.Content = Media.IsPlaying ? "" : "";
        PlayButton.ToolTip = Loc.T(Media.IsPlaying ? "Pause" : "Play");   // подсказка как в мини-плеере
        Controls.Visibility = s.TaskbarControls ? Visibility.Visible : Visibility.Collapsed;
        if (shownTitle != Media.Title) { shownTitle = Media.Title; Anim.Marquee(TitleText, TitleBox); }
    }

    // Настройки поменялись (бегущая строка, скорость, кнопки) — перезапускаем бегущую строку
    public void Remarquee() => Anim.Marquee(TitleText, TitleBox);

    const double FullWidth = 290, MinWidth_ = 200, Gap = 8;

    // Встаём в панель задач: слева / по центру / у часов / где отпустили —
    // но только на свободное место, не поверх значков программ, «Пуска», поиска и погоды
    public void Place()
    {
        var a = SystemParameters.WorkArea;
        var screenW = SystemParameters.PrimaryScreenWidth;
        var barH = SystemParameters.PrimaryScreenHeight - a.Bottom;
        Top = a.Bottom + (barH - Height) / 2;
        RefreshBusy();   // в фоне уточняем, где сейчас стоят значки (их могли закрепить/открыть)

        var tray = TrayLeft();
        var zones = FreeZones(tray);
        var pos = Settings.Current.TaskbarPosition;
        double want = pos switch
        {
            0 => 0,                                   // слева
            1 => (screenW - FullWidth) / 2,           // по центру
            3 when CustomLeft >= 0 => CustomLeft,     // где отпустили
            _ => tray - FullWidth - 6                 // у часов
        };

        // Свободного места не знаем (Windows не ответила) — ставим как раньше
        if (zones.Count == 0)
        {
            Width = FullWidth;
            Left = Math.Clamp(want, 0, screenW - Width);
            return;
        }

        // Подходят промежутки, куда виджет влезает хотя бы узким; среди них — ближайший к желаемому месту
        var fit = zones.Where(z => z.End - z.Start >= MinWidth_).ToList();
        if (fit.Count == 0) fit = zones;   // совсем тесно — берём самый подходящий из того, что есть
        var zone = pos == 0 ? fit.First()
                 : pos == 2 ? fit.Last()
                 : fit.OrderBy(z => Distance(z, want, Math.Min(FullWidth, z.End - z.Start))).First();

        Width = Math.Clamp(zone.End - zone.Start, Math.Min(MinWidth_, zone.End - zone.Start), FullWidth);
        Left = pos == 2 ? zone.End - Width : Math.Clamp(want, zone.Start, zone.End - Width);
    }

    // Насколько далеко промежуток от желаемого места (0 — виджет туда и так влезает)
    static double Distance((double Start, double End) z, double want, double w) =>
        want < z.Start ? z.Start - want : want + w > z.End ? want + w - z.End : 0;

    // Свободные промежутки на панели задач: между погодой, значками программ и значками у часов
    List<(double Start, double End)> FreeZones(double trayLeft)
    {
        var result = new List<(double, double)>();
        if (busy == null) return result;
        double from = 0;
        foreach (var (l, r) in busy.Where(b => b.L < trayLeft).OrderBy(b => b.L))
        {
            if (l - Gap - (from + Gap) > 0) result.Add((from + Gap, l - Gap));
            from = Math.Max(from, r);
        }
        if (trayLeft - Gap - (from + Gap) > 0) result.Add((from + Gap, trayLeft - Gap));
        return result;
    }

    // Где на панели заняты места (в единицах WPF). Узнаём у Windows через UI Automation, как FluentFlyout.
    // Спрашиваем в фоне и не чаще раза в 1,5 с: это медленнее, чем просто посчитать
    static List<(double L, double R)>? busy;
    static DateTime busyAt;
    static bool busyLoading;

    void RefreshBusy()
    {
        if (busyLoading || DateTime.Now - busyAt < TimeSpan.FromSeconds(1.5)) return;
        busyLoading = true;
        var scale = PresentationSource.FromVisual(this)?.CompositionTarget.TransformToDevice.M11 ?? 1;
        var ask = Task.Run(() => ReadBusy(scale));
        // Windows не ответила за 2 с — не ждём, попробуем в следующий раз
        Task.WhenAny(ask, Task.Delay(2000)).ContinueWith(done => Dispatcher.BeginInvoke(() =>
        {
            busyLoading = false;
            busyAt = DateTime.Now;
            if (done.Result != ask || ask.Result == null) return;
            var changed = busy == null || !busy.SequenceEqual(ask.Result);
            busy = ask.Result;
            if (changed && IsVisible && !Dragging) Place();   // значки сдвинулись — переставляемся сразу
        }));
    }

    // Кнопки на панели задач: «Пуск», поиск, погода, значки программ. Их места — то, что занято
    static List<(double L, double R)>? ReadBusy(double scale)
    {
        try
        {
            var taskbar = AutomationElement.FromHandle(FindWindow("Shell_TrayWnd", null));
            var frame = taskbar.FindFirst(TreeScope.Descendants,
                new PropertyCondition(AutomationElement.ClassNameProperty, "Taskbar.TaskbarFrameAutomationPeer"));
            if (frame == null) return null;
            var list = new List<(double, double)>();
            foreach (AutomationElement button in frame.FindAll(TreeScope.Children, System.Windows.Automation.Condition.TrueCondition))
            {
                var r = button.Current.BoundingRectangle;
                if (!r.IsEmpty && r.Width > 0) list.Add((r.Left / scale, r.Right / scale));
            }
            return list;
        }
        catch { return null; }   // Windows не ответила или панель другая (Windows 10) — работаем по-старому
    }

    // Где начинаются значки у часов. Не нашли — считаем, что они занимают ~290 пикселей справа
    double TrayLeft()
    {
        var tray = FindWindowEx(FindWindow("Shell_TrayWnd", null), IntPtr.Zero, "TrayNotifyWnd", null);
        if (tray != IntPtr.Zero && GetWindowRect(tray, out var r) && r.Left > 0)
        {
            var scale = PresentationSource.FromVisual(this)?.CompositionTarget.TransformToDevice.M11 ?? 1;
            return r.Left / scale;
        }
        return SystemParameters.PrimaryScreenWidth - 290;
    }

    void OnDown(object s, MouseButtonEventArgs e)
    {
        var before = new Point(Left, Top);
        Dragging = true;   // пока тащат, таймер мини-плеера не ставит виджет на место
        try { DragMove(); }               // ждёт, пока кнопку мыши отпустят
        finally { Dragging = false; }     // даже если DragMove упал — флаг не залипнет
        if (Left == before.X && Top == before.Y) { Clicked?.Invoke(); return; }

        if (Top + Height / 2 < SystemParameters.WorkArea.Bottom - 4)
        {
            PulledOut?.Invoke(new Point(Left, Top));   // вытащили вверх
            return;
        }
        CustomLeft = Left;                             // передвинули вдоль панели
        Moved?.Invoke();
        Place();
    }

    void OnEnter(object s, MouseEventArgs e) => Anim.To(HoverBg, OpacityProperty, 1, 120);
    void OnLeave(object s, MouseEventArgs e) => Anim.To(HoverBg, OpacityProperty, 0, 200);

    void OnPrev(object s, RoutedEventArgs e) => Media.Previous();
    void OnPlay(object s, RoutedEventArgs e) => Media.PlayPause();
    void OnNext(object s, RoutedEventArgs e) => Media.Next();
}
