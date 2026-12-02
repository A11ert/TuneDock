using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Threading;

namespace TuneDock;

// Виджет в панели задач Windows (как Taskbar Widget во FluentFlyout)
public partial class BarWindow : Window
{
    [DllImport("user32.dll", CharSet = CharSet.Unicode)] static extern IntPtr FindWindow(string cls, string? title);
    [DllImport("user32.dll", CharSet = CharSet.Unicode)] static extern IntPtr FindWindowEx(IntPtr parent, IntPtr after, string cls, string? title);
    [DllImport("user32.dll")] static extern bool GetWindowRect(IntPtr hwnd, out Rect r);
    [DllImport("user32.dll")] static extern IntPtr GetAncestor(IntPtr hwnd, uint flags);
    struct Rect { public int Left, Top, Right, Bottom; }

    public event Action? Clicked;              // просто клик — открыть плейлисты
    public event Action<Point>? PulledOut;     // вытащили вверх из панели — снова обычный плеер
    public event Action? Moved;                // передвинули вдоль панели

    public double CustomLeft = -1;             // «где отпустил» (перетащили виджет — эта настройка выбирается сама)
    public bool Dragging;                      // виджет сейчас тащат мышью
    string? shownTrack;
    long titleAtTick;                          // когда началась показанная песня — прошлый фон держим не дольше 6 с
    int shownButtonStyle = -1;

    public BarWindow()
    {
        InitializeComponent();
        SourceInitialized += (_, _) => Glass.NoActivate(this);   // клик не отбирает фокус
        // Скруглённые углы по текущему размеру (виджет становится уже, если на панели мало места)
        SizeChanged += (_, e) =>
        {
            if (ActualWidth > 0 && ActualHeight > 0)
                Root.Clip = new RectangleGeometry(new System.Windows.Rect(0, 0, ActualWidth, ActualHeight), 6, 6);
            if (e.WidthChanged) Anim.Marquee(TitleText, TitleBox);   // виджет стал уже/шире — бегущую строку пересчитываем под новое место
        };
        IsVisibleChanged += (_, _) =>
        {
            Anim.Marquee(TitleText, TitleBox);   // спрятали — бегущая строка стоит, показали — снова бежит
            if (IsVisible && !Dragging) Place(); // снова показали — сразу спрашиваем, где значки (пока прятались, спрашивали реже)
            if (IsVisible) Glass.BringToTop(this);
        };
        ApplyTheme();
        Theme.Changed += ApplyTheme;
        Closed += (_, _) => Theme.Changed -= ApplyTheme;

        // Панель задач тоже «поверх всех» — проверяем Z-order и поднимаемся обратно, только если нас перекрыла панель
        var timer = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(300) };
        timer.Tick += (_, _) => { if (IsVisible && !Dragging) Glass.BringToTop(this); };
        timer.Start();

        // Windows поднимает панель задач над нами при смене активного окна или клике по панели —
        // реагируем сразу на эти события, чтобы виджет не пропадал даже на долю секунды
        onWinEvent = (_, ev, hwnd, _, _, _, _) =>
        {
            if (ev == CaptureStartEvent)
            {
                var tray = FindWindow("Shell_TrayWnd", null);
                if (tray == IntPtr.Zero || (hwnd != tray && GetAncestor(hwnd, 2) != tray)) return;
            }
            RaiseSoon();
        };
        hookFg = SetWinEventHook(ForegroundEvent, ForegroundEvent, IntPtr.Zero, onWinEvent, 0, 0, OutOfContext | SkipOwnProcess);
        hookCap = SetWinEventHook(CaptureStartEvent, CaptureStartEvent, IntPtr.Zero, onWinEvent, 0, 0, OutOfContext | SkipOwnProcess);
        raiseAgain.Tick += (_, _) =>
        {
            if (IsVisible && !Dragging) Glass.BringToTop(this);
            if (++raises >= 3) raiseAgain.Stop();   // ~50, 100 и 150 мс после смены окна
        };
        Closed += (_, _) =>
        {
            timer.Stop();
            raiseAgain.Stop();
            if (hookFg != IntPtr.Zero) UnhookWinEvent(hookFg);
            if (hookCap != IntPtr.Zero) UnhookWinEvent(hookCap);
        };
    }

    delegate void WinEventProc(IntPtr hook, uint ev, IntPtr hwnd, int obj, int child, uint thread, uint time);
    [DllImport("user32.dll")] static extern IntPtr SetWinEventHook(uint min, uint max, IntPtr module, WinEventProc proc, uint pid, uint tid, uint flags);
    [DllImport("user32.dll")] static extern bool UnhookWinEvent(IntPtr hook);
    const uint ForegroundEvent = 0x0003, CaptureStartEvent = 0x0008;
    const uint OutOfContext = 0x0000, SkipOwnProcess = 0x0002;  // сообщения приходят в наш UI-поток; свои окна не считаем
    readonly WinEventProc onWinEvent;   // держим ссылку: иначе сборщик мусора удалит делегат, и Windows вызовет пустоту
    readonly IntPtr hookFg, hookCap;
    readonly DispatcherTimer raiseAgain = new() { Interval = TimeSpan.FromMilliseconds(50) };
    int raises;

    void RaiseSoon()
    {
        if (!IsVisible || Dragging) return;
        Glass.BringToTop(this);
        raises = 0;
        raiseAgain.Stop();
        raiseAgain.Start();
    }

    bool? shownLight;   // какая тема панели задач уже показана

    void ApplyTheme()
    {
        ApplyTaskbarColors();
        var radius = App.SoftwareRendering ? 20 : 40;
        if (BgBlur.Radius != radius) BgBlur.Radius = radius;
    }

    public void RefreshVisuals()
    {
        BgBlur.Radius = App.SoftwareRendering ? 20 : 40;
        BgLayer.CacheMode = null;
        BgLayer.CacheMode = new BitmapCache();
        InvalidateVisual();
    }

    // Цвет текста — под тему самой панели задач (она бывает тёмной при светлых окнах)
    void ApplyTaskbarColors()
    {
        var light = Tray.TaskbarLight();
        if (light == shownLight) return;   // тема панели задач не менялась — кисти те же, окно не перерисовываем
        shownLight = light;
        Resources["Fg"] = new SolidColorBrush(light ? Colors.Black : Colors.White);
        Resources["Fg2"] = new SolidColorBrush(light ? Color.FromArgb(0x99, 0, 0, 0) : Color.FromArgb(0xBB, 255, 255, 255));
        Resources["Hover"] = new SolidColorBrush(light ? Color.FromArgb(0x14, 0, 0, 0) : Color.FromArgb(0x1F, 255, 255, 255));
    }

    public void ShowTrack()
    {
        var s = Settings.Current;
        var title = Media.Title;
        var artist = Media.Artist;
        var track = title + "|" + artist;
        // Новая песня (учитываем и исполнителя, а не только название): запоминаем, когда началась
        if (shownTrack != track) { shownTrack = track; titleAtTick = Environment.TickCount64; Anim.Marquee(TitleText, TitleBox); }
        if (TitleText.Text != title) TitleText.Text = title;
        if (ArtistText.Text != artist) ArtistText.Text = artist;
        if (Cover.Source != Media.Cover) Cover.Source = Media.Cover;
        if (!s.TaskbarBlur) BgArt.Source = null;
        // обложка ещё не пришла — держим прошлый фон, но не дольше 6 с, как в мини-плеере (у песни может и не быть обложки)
        else if (Media.Cover != null || !Media.HasPlayer || Environment.TickCount64 - titleAtTick > 6000) BgArt.Source = Media.Cover;

        var playGlyph = Media.IsPlaying ? "" : "";
        if (!Equals(PlayButton.Content, playGlyph)) PlayButton.Content = playGlyph;
        var playTip = Loc.T(Media.IsPlaying ? "Pause" : "Play");
        if (!Equals(PlayButton.ToolTip, playTip)) PlayButton.ToolTip = playTip;   // подсказка как в мини-плеере

        // Стиль кнопок меняем, только когда выбрали другой в настройках (не на каждом обновлении времени трека)
        if (shownButtonStyle != s.ButtonStyle)
        {
            shownButtonStyle = s.ButtonStyle;
            Theme.StyleButton(PlayButton, main: true, lit: false);
            Theme.StyleButton(PrevButton, main: false, lit: false);
            Theme.StyleButton(NextButton, main: false, lit: false);
        }
        var controlsVis = s.TaskbarControls ? Visibility.Visible : Visibility.Collapsed;
        if (Controls.Visibility != controlsVis) Controls.Visibility = controlsVis;
    }

    // Настройки поменялись (бегущая строка, скорость, кнопки) — перезапускаем бегущую строку
    public void Remarquee() => Anim.Marquee(TitleText, TitleBox);

    public const double FullWidth = 290;   // полная ширина виджета (её же берёт мини-плеер, когда его бросают на панель)
    const double MinWidth_ = 200, Gap = 8;

    // Встаём в панель задач: слева / по центру / у часов / где отпустили —
    // но только на свободное место, не поверх значков программ, «Пуска», поиска и погоды.
    // Возвращает false, если панель задач скрыта или её размеры некорректны (окно в 0 px не сжимаем)
    public bool Place()
    {
        var a = SystemParameters.WorkArea;
        var screenW = SystemParameters.PrimaryScreenWidth;
        var barH = SystemParameters.PrimaryScreenHeight - a.Bottom;
        if (double.IsNaN(barH) || double.IsNaN(screenW) || barH <= 1 || screenW <= 1)
        {
            if (IsVisible) Hide();
            return false;
        }
        Height = Math.Clamp(barH, 2, 40);   // тонкая панель задач (Windows 10, мелкие значки) — виджет не вылезает за неё
        Top = a.Bottom + (barH - Height) / 2;
        // в фоне уточняем, где сейчас стоят значки (их могли закрепить/открыть). И когда спрятан (игра, трей) —
        // реже (раз в 5 с, см. Tick мини-плеера): иначе после игры виджет встал бы поверх её нового значка и потом прыгнул
        RefreshBusy();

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

        // Свободного места не знаем или все промежутки слишком узкие — ставим как раньше, не сжимая окно до нуля
        var usable = zones.Where(z => z.End - z.Start >= 80).ToList();
        if (usable.Count == 0)
        {
            Width = Math.Clamp(FullWidth, 1, screenW);
            Left = Math.Clamp(want, 0, Math.Max(0, screenW - Width));
            return true;
        }

        // Подходят промежутки, куда виджет влезает хотя бы узким; среди них — ближайший к желаемому месту
        var fit = usable.Where(z => z.End - z.Start >= MinWidth_).ToList();
        if (fit.Count == 0) fit = usable;
        var zone = pos == 0 ? fit.First()
                 : pos == 2 ? fit.Last()
                 : fit.OrderBy(z => Distance(z, want, Math.Min(FullWidth, z.End - z.Start))).First();

        var span = zone.End - zone.Start;
        Width = Math.Clamp(span, Math.Min(MinWidth_, span), FullWidth);
        Left = pos == 2 ? zone.End - Width : Math.Clamp(want, zone.Start, zone.End - Width);
        return true;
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
    static long busyAtTick = -10_000;
    static Task? asking;   // прошлый запрос к Windows ещё идёт

    void RefreshBusy()
    {
        // прошлый запрос висит (Проводник завис) — новый не запускаем, иначе зависшие потоки копятся
        if (asking is { IsCompleted: false } || Environment.TickCount64 - busyAtTick < 1500) return;
        var scale = PresentationSource.FromVisual(this)?.CompositionTarget.TransformToDevice.M11 ?? 1;
        var ask = Task.Run(() => ReadBusy(scale));
        asking = ask;
        // Windows не ответила за 2 с — не ждём, попробуем в следующий раз
        Task.WhenAny(ask, Task.Delay(2000)).ContinueWith(done => Dispatcher.BeginInvoke(() =>
        {
            busyAtTick = Environment.TickCount64;
            if (done.Result != ask || ask.Result == null) return;
            var changed = busy == null || !busy.SequenceEqual(ask.Result);
            busy = ask.Result;
            if (changed && IsVisible && !Dragging) Place();   // значки сдвинулись — переставляемся сразу
        }));
    }

    // Полоса значков панели задач. Пока Проводник жив, она та же — ищем её один раз, а не обходим всю панель каждые 1,5 с
    static AutomationElement? frame;

    // Кнопки на панели задач: «Пуск», поиск, погода, значки программ. Их места — то, что занято
    static List<(double L, double R)>? ReadBusy(double scale)
    {
        try
        {
            frame ??= AutomationElement.FromHandle(FindWindow("Shell_TrayWnd", null)).FindFirst(TreeScope.Descendants,
                new PropertyCondition(AutomationElement.ClassNameProperty, "Taskbar.TaskbarFrameAutomationPeer"));
            if (frame == null) return null;
            var list = new List<(double, double)>();
            foreach (AutomationElement button in frame.FindAll(TreeScope.Children, System.Windows.Automation.Condition.TrueCondition))
            {
                var r = button.Current.BoundingRectangle;
                if (!r.IsEmpty && r.Width > 0) list.Add((r.Left / scale, r.Right / scale));
            }
            if (list.Count == 0) { frame = null; return null; }   // «Пуск» есть всегда: пусто — полоса устарела (Проводник перезапустился), ищем заново
            return list;
        }
        catch { frame = null; return null; }   // Windows не ответила, Проводник перезапустился или панель другая (Windows 10) — работаем по-старому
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
        CustomLeft = Math.Max(0, Left);   // передвинули вдоль панели; за левым краем — значит «в самом начале», а не «не задано» (-1)
        Moved?.Invoke();
        Place();
    }

    void OnEnter(object s, MouseEventArgs e) => Anim.To(HoverBg, OpacityProperty, 1, 120);
    void OnLeave(object s, MouseEventArgs e) => Anim.To(HoverBg, OpacityProperty, 0, 200);

    void OnPrev(object s, RoutedEventArgs e) => Media.Previous();
    void OnPlay(object s, RoutedEventArgs e) => Media.PlayPause();
    void OnNext(object s, RoutedEventArgs e) => Media.Next();
}
