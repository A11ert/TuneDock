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
    struct Rect { public int Left, Top, Right, Bottom; }

    public event Action? Clicked;              // просто клик — открыть плейлисты
    public event Action<Point>? PulledOut;     // вытащили вверх из панели — снова обычный плеер
    public event Action? Moved;                // передвинули вдоль панели

    public double CustomLeft = -1;             // «где отпустил» (перетащили виджет — эта настройка выбирается сама)
    public bool Dragging;                      // виджет сейчас тащат мышью
    string? shownTrack;                        // «название|исполнитель» показанной песни — как в мини-плеере
    DateTime titleAt;                          // когда началась показанная песня — прошлый фон держим не дольше 6 с
    readonly VolumeHint volumeHint;            // громкость колесом — видна на месте исполнителя

    public BarWindow()
    {
        InitializeComponent();
        SourceInitialized += (_, _) => Glass.NoActivate(this);   // клик не отбирает фокус
        volumeHint = new VolumeHint(ArtistText);
        MouseWheel += (_, e) => volumeHint.Wheel(e);   // колесо над виджетом — громкость
        // Скруглённые углы фона по его размеру (виджет становится уже, если на панели мало места)
        Back.SizeChanged += (_, e) => Back.Clip = new RectangleGeometry(new System.Windows.Rect(e.NewSize), 6, 6);
        // содержимое стало уже/шире — бегущую строку пересчитываем под новое место
        Body.SizeChanged += (_, e) => { if (e.WidthChanged) Anim.Marquee(TitleText, TitleBox); };
        IsVisibleChanged += (_, _) =>
        {
            Anim.Marquee(TitleText, TitleBox);   // спрятали — бегущая строка стоит, показали — снова бежит
            if (IsVisible && !Dragging) Place(); // снова показали — сразу спрашиваем, где значки (пока прятались, спрашивали реже)
        };
        ApplyTaskbarColors();
        Theme.Changed += ApplyTaskbarColors;
        Closed += (_, _) => Theme.Changed -= ApplyTaskbarColors;

        // Панель задач тоже «поверх всех» — после клика по ней поднимаемся обратно
        var timer = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(300) };
        timer.Tick += (_, _) => { if (IsVisible) { Glass.BringToTop(this); ShowProgress(); } };
        timer.Start();

        // Windows поднимает панель задач над нами при каждой смене активного окна (открыли Edge, развернули окно,
        // кликнули по значку) — таймер в 300 мс не успевал, и виджет на 0,1–0,3 с пропадал («мерцал»).
        // Поэтому просим Windows сразу сообщать о смене активного окна и поднимаемся в тот же миг.
        // Проводник поднимает панель ещё раз-другой уже после этого сообщения (запись показала 40–60 мс под панелью),
        // поэтому следующие 0,25 с поднимаемся на каждом кадре экрана
        onForeground = (_, _, _, _, _, _, _) => RaiseSoon();
        hook = SetWinEventHook(ForegroundEvent, ForegroundEvent, IntPtr.Zero, onForeground, 0, 0, OutOfContext);
        // Скрывающаяся панель едет — Windows сообщает о каждом её шаге, и мы едем вместе с ней
        onTaskbarMoved = (_, _, hwnd, obj, _, _, _) => { if (hwnd == watched && obj == 0) { Follow(); RaiseSoon(); } };
        Closed += (_, _) => { if (hook != IntPtr.Zero) UnhookWinEvent(hook); Watch(IntPtr.Zero); CompositionTarget.Rendering -= RaiseEveryFrame; };
    }

    bool allowed;   // показываться можно: не игра, не спрятан через трей, плеер живёт в панели задач

    // Зовёт мини-плеер 10 раз в секунду
    public void Allow(bool on) { allowed = on; Follow(); }

    // Встаём по высоте туда, где сейчас панель задач; спряталась она — прячемся и мы
    void Follow()
    {
        if (Dragging) return;
        var (top, height, hides, hidden) = Taskbar.Now();
        Watch(allowed && hides ? Taskbar.Window : IntPtr.Zero);
        if (peeking)
        {
            if (allowed && hidden) return;
            peeking = false;   // панель выехала сама (или началась игра) — дальше как обычно
            PaintEdges();
            Anim.StopSlide(this, TopProperty);
        }
        if (!allowed || height == 0 || hidden) { if (IsVisible) Hide(); return; }
        Top = top + (height - Height) / 2;
        if (IsVisible) return;
        Place();   // сначала на место: значки могли сдвинуться, пока нас не было
        Show();
    }

    bool peeking;   // виджет на виду, хотя панель задач спрятана

    // Плеер бросили на спрятанную панель: виджет 2 с виден на своём месте и уезжает за край — понятно, куда он делся.
    // (Саму панель Windows 11 не выдвигает, даже если сделать её активным окном)
    public async void Peek()
    {
        peeking = true;
        PaintEdges();
        Top = ShownTop;
        Show();
        await Task.Delay(2000);
        if (Dragging) { peeking = false; PaintEdges(); }   // виджет уже тащат — не вырываем его из-под мыши
        if (!peeking) return;
        Anim.SlideWindow(this, TopProperty, SystemParameters.PrimaryScreenHeight, 200, accelerate: true, done: () => { peeking = false; Follow(); PaintEdges(); });
    }

    readonly WinEventProc onTaskbarMoved;
    IntPtr watched, moveHook;   // за каким окном панели следим (0 — ни за каким: она не скрывается)

    void Watch(IntPtr taskbar)
    {
        if (taskbar == watched) return;
        if (moveHook != IntPtr.Zero) UnhookWinEvent(moveHook);
        watched = taskbar;
        moveHook = IntPtr.Zero;
        if (taskbar == IntPtr.Zero) return;
        var thread = GetWindowThreadProcessId(taskbar, out var pid);   // только поток самой панели, а не движение всех окон Windows
        moveHook = SetWinEventHook(MoveEvent, MoveEvent, IntPtr.Zero, onTaskbarMoved, pid, thread, OutOfContext);
    }

    delegate void WinEventProc(IntPtr hook, uint ev, IntPtr hwnd, int obj, int child, uint thread, uint time);
    [DllImport("user32.dll")] static extern IntPtr SetWinEventHook(uint min, uint max, IntPtr module, WinEventProc proc, uint pid, uint tid, uint flags);
    [DllImport("user32.dll")] static extern bool UnhookWinEvent(IntPtr hook);
    [DllImport("user32.dll")] static extern uint GetWindowThreadProcessId(IntPtr hwnd, out uint pid);
    const uint ForegroundEvent = 0x0003;                       // EVENT_SYSTEM_FOREGROUND — сменилось активное окно
    const uint MoveEvent = 0x800B;                             // EVENT_OBJECT_LOCATIONCHANGE — окно сдвинулось
    const uint OutOfContext = 0x0000;   // сообщения приходят в наш UI-поток; свои окна (плейлисты, настройки) тоже считаем — после них Проводник так же поднимает панель
    readonly WinEventProc onForeground;   // держим ссылку: иначе сборщик мусора удалит делегат, и Windows вызовет пустоту
    readonly IntPtr hook;
    DateTime raiseUntil;                  // до какого времени поднимаемся на каждом кадре
    bool raising;

    void RaiseSoon()
    {
        if (!IsVisible) return;
        Glass.BringToTop(this);
        raiseUntil = Clock.Now.AddMilliseconds(250);
        if (!raising) { raising = true; CompositionTarget.Rendering += RaiseEveryFrame; }
    }

    void RaiseEveryFrame(object? s, EventArgs e)
    {
        if (IsVisible) Glass.BringToTop(this);
        if (Clock.Now < raiseUntil) return;
        CompositionTarget.Rendering -= RaiseEveryFrame;   // 0,25 с прошло — дальше хватает обычного таймера
        raising = false;
    }

    bool? shownLight;   // какая тема панели задач уже показана

    // Цвет текста — под тему самой панели задач (она бывает тёмной при светлых окнах)
    void ApplyTaskbarColors()
    {
        var light = Tray.TaskbarLight();
        if (light == shownLight) return;   // тема панели задач не менялась — кисти те же, окно не перерисовываем
        shownLight = light;
        Resources["Fg"] = new SolidColorBrush(light ? Colors.Black : Colors.White);
        Resources["Fg2"] = new SolidColorBrush(light ? Color.FromArgb(0x99, 0, 0, 0) : Color.FromArgb(0xBB, 255, 255, 255));
        Resources["Hover"] = new SolidColorBrush(light ? Color.FromArgb(0x14, 0, 0, 0) : Color.FromArgb(0x1F, 255, 255, 255));
        PaintEdges();
    }

    // Мягкие края: фон (обложка, подсветка под мышью) шире содержимого и плавно сходит на нет
    const double Glow = 36, Inside = 22;   // насколько фон выходит за содержимое и насколько таяние заходит на него
    double padL, padR;                     // сколько места для этого слева и справа: рядом значки — меньше, на них фон не залезает
    static bool Soft => Settings.Current.TaskbarEdges == 0;

    // Где само содержимое, без растаявших краёв
    public double BodyLeft => Left + padL;
    // Верх виджета, когда панель задач на виду: окна над ним не съезжают вниз, если она спряталась
    public double ShownTop => Dragging ? Top : SystemParameters.PrimaryScreenHeight - (Taskbar.Height + Height) / 2;
    public double BodyWidth => Math.Max(0, ActualWidth - padL - padR);

    // Ставим содержимое в left..left+width; фону можно занять место от from до to.
    // Края чёткие — окно то же самое, просто по бокам пусто: иначе при переключении «Мягкие/Чёткие» виджет дёргался
    void Put(double left, double width, double from, double to)
    {
        padL = Math.Clamp(left - from, 0, Glow);
        padR = Math.Clamp(to - left - width, 0, Glow);
        Body.Margin = new Thickness(padL, 0, padR, 0);
        Width = padL + width + padR;
        Left = left - padL;
        PaintEdges();
    }

    (bool, bool, bool, double, double, double, bool?) painted;   // для чего уже сделаны кисти: Place зовут каждые 1,5 с, зря не перерисовываем

    void PaintEdges()
    {
        var card = !Soft && Settings.Current.TaskbarBlur;   // чёткие края и фон из обложки — виджет выглядит карточкой
        var now = (Soft, card, peeking, padL, padR, Width, shownLight);
        if (now == painted) return;
        painted = now;
        Back.Margin = Soft ? default : Body.Margin;   // чёткие края — фон ровно по содержимому
        ArtBox.OpacityMask = Soft ? Fade(Colors.Black) : null;
        // панели задач под виджетом сейчас нет — подкладываем её цвет, иначе название ложится на текст чужого окна
        Back.Background = !peeking ? null : Fade(shownLight == true ? Color.FromRgb(0xEE, 0xEE, 0xEE) : Color.FromRgb(0x1C, 0x1C, 0x1C));
        HoverBg.Background = Fade(((SolidColorBrush)Resources["Hover"]).Color);
        // Светлая линия — верхний край карточки. Без карточки она висела бы второй линией под краем самой панели задач
        TopLine.BorderBrush = card ? new SolidColorBrush(Color.FromArgb(0x26, 255, 255, 255)) : null;
    }

    // Цвет, который к левому и правому краю плавно пропадает. Чёткие края — просто сплошной цвет
    Brush Fade(Color c)
    {
        if (!Soft) return new SolidColorBrush(c);
        var brush = new LinearGradientBrush { MappingMode = BrushMappingMode.Absolute, EndPoint = new Point(Width, 0) };
        void Add(double x, double k) => brush.GradientStops.Add(new GradientStop(Color.FromArgb((byte)(c.A * k), c.R, c.G, c.B), x / Width));
        // виджет-полоска (на панели почти нет места) — таяние не длиннее половины
        double l = Math.Min(padL + Inside, Width / 2), r = Math.Min(padR + Inside, Width / 2);
        // не по прямой, а сначала медленно, потом быстрее: по прямой край всё равно виден
        Add(0, 0); Add(l * 0.35, 0.22); Add(l * 0.7, 0.72); Add(l, 1);
        Add(Width - r, 1); Add(Width - r * 0.7, 0.72); Add(Width - r * 0.35, 0.22); Add(Width, 0);
        return brush;
    }

    public void ShowTrack()
    {
        var s = Settings.Current;
        // Новая песня: запоминаем, когда началась (до проверки фона ниже); бегущая строка всё равно стартует после TitleText.Text
        // Сравниваем с исполнителем: у двух песен подряд название бывает одно («Intro», кавер) — иначе фон моргал бы пустым
        var track = Media.Title + "|" + Media.Artist;
        if (shownTrack != track) { shownTrack = track; titleAt = Clock.Now; Anim.Marquee(TitleText, TitleBox); }
        TitleText.Text = Media.Title;
        if (!volumeHint.Showing) ArtistText.Text = Media.Artist;   // крутят колесо — исполнителя вернёт VolumeHint
        Cover.Source = Media.Cover;
        if (!s.TaskbarBlur) BgArt.Source = null;
        // обложка ещё не пришла — держим прошлый фон, но не дольше 6 с, как в мини-плеере (у песни может и не быть обложки)
        else if (Media.Cover != null || !Media.HasPlayer || Clock.Now - titleAt > TimeSpan.FromSeconds(6)) BgArt.Source = Media.Cover;
        PlayButton.Content = Media.IsPlaying ? "" : "";
        PlayButton.ToolTip = Loc.T(Media.IsPlaying ? "Pause" : "Play");   // подсказка как в мини-плеере
        // стиль кнопок — тот же, что выбран для мини-плеера (ShowTrack зовут и при смене настроек)
        Theme.StyleButton(PlayButton, main: true, lit: false);
        Theme.StyleButton(PrevButton, main: false, lit: false);
        Theme.StyleButton(NextButton, main: false, lit: false);
        Controls.Visibility = s.TaskbarControls ? Visibility.Visible : Visibility.Collapsed;
        ShowProgress();
    }

    // Полоска «сколько проиграло». Длину меняем целыми пикселями экрана: виджет перерисовывается, только когда сдвиг видно.
    // У радио и прямых эфиров длины нет — нет и полоски
    void ShowProgress()
    {
        var all = Media.Duration;   // один раз: меняется в фоновом потоке
        var on = Settings.Current.TaskbarProgress && all > TimeSpan.Zero;
        ProgressTrack.Visibility = on ? Visibility.Visible : Visibility.Collapsed;
        if (!on) return;
        var scale = VisualTreeHelper.GetDpi(this).DpiScaleX;
        Progress.Width = Math.Round(ProgressTrack.ActualWidth * Math.Clamp(Media.Position / all, 0, 1) * scale) / scale;
    }

    // Настройки поменялись (бегущая строка, скорость, кнопки) — перезапускаем бегущую строку
    public void Remarquee() => Anim.Marquee(TitleText, TitleBox);

    public const double FullWidth = 290;   // полная ширина виджета (её же берёт мини-плеер, когда его бросают на панель)
    const double MinWidth_ = 200, Gap = 8;

    // Встаём в панель задач: слева / по центру / у часов / где отпустили —
    // но только на свободное место, не поверх значков программ, «Пуска», поиска и погоды
    public void Place()
    {
        var screenW = SystemParameters.PrimaryScreenWidth;
        var (barTop, barH, _, _) = Taskbar.Now();
        Height = Math.Clamp(barH, 0, 40);   // тонкая панель задач (Windows 10, мелкие значки) — виджет не вылезает за неё
        if (!peeking) Top = barTop + (barH - Height) / 2;
        // в фоне уточняем, где сейчас стоят значки (их могли закрепить/открыть). И когда спрятан (игра, трей) —
        // реже (раз в 5 с, см. Tick мини-плеера): иначе после игры виджет встал бы поверх её нового значка и потом прыгнул
        RefreshBusy();

        var tray = TrayLeft();
        var zones = FreeZones(tray);
        // щели уже 80 — не место, если есть щель пошире: виджет стал бы полоской (у часов чаще всего узкая щель справа).
        // Узкие все (много значков на маленьком экране) — встаём в узкую: лучше полоска, чем поверх значков, по которым кликают
        var wide = zones.Where(z => z.End - z.Start >= 80).ToList();
        if (wide.Count > 0) zones = wide;
        var pos = Settings.Current.TaskbarPosition;
        double want = pos switch
        {
            0 => 0,                                   // слева
            1 => (screenW - FullWidth) / 2,           // по центру
            3 when CustomLeft >= 0 => CustomLeft,     // где отпустили
            _ => tray - FullWidth - 6                 // у часов
        };

        // Значков не знаем (Windows 10, StartAllBack) или свободного места нет совсем — свободно наверняка только у часов:
        // слева «Пуск» и поиск, по центру значки программ. Сами перетащили — ставим туда.
        // Windows ещё ни разу не ответила (только запустились) — ставим, куда выбрали: иначе виджет появлялся у часов и через миг прыгал
        if (zones.Count == 0)
        {
            var asked = busy != null || noFrameUntil != default;
            var at = Math.Clamp(pos == 3 || !asked ? want : tray - FullWidth - 6, 0, screenW - FullWidth);
            Put(at, FullWidth, Math.Max(0, at - Gap), Math.Min(at + FullWidth + Gap, tray));   // где соседи, не знаем — фон выходит чуть-чуть
            return;
        }

        // Подходят промежутки, куда виджет влезает хотя бы узким; среди них — ближайший к желаемому месту
        var fit = zones.Where(z => z.End - z.Start >= MinWidth_).ToList();
        if (fit.Count == 0) fit = zones;   // совсем тесно — берём самый подходящий из того, что есть
        var zone = pos == 0 ? fit.First()
                 : pos == 2 ? fit.Last()
                 : fit.OrderBy(z => Distance(z, want, Math.Min(FullWidth, z.End - z.Start))).First();

        // Мягким краям нужно место: если его хватает, содержимое отступает от соседей подальше (сужаться ради этого не будет).
        // С чёткими краями отступ тот же — виджет не прыгает, когда края переключают
        var room = Math.Clamp((zone.End - zone.Start - FullWidth) / 2, 0, Glow - Gap);
        var (start, end) = (zone.Start + room, zone.End - room);
        var width = Math.Clamp(end - start, Math.Min(MinWidth_, end - start), FullWidth);
        // При 125–175% края дробные: End-(End-Start) бывает на 1e-14 меньше Start, и Math.Clamp падал —
        // а с ним и Tick мини-плеера до bar.Visibility (после игры виджет не возвращался)
        var left = pos == 2 ? end - width : Math.Max(start, Math.Min(want, end - width));
        Put(left, width, zone.Start - Gap, zone.End + Gap);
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
    static Task? asking;   // прошлый запрос к Windows ещё идёт

    void RefreshBusy()
    {
        // прошлый запрос висит (Проводник завис) — новый не запускаем, иначе зависшие потоки копятся
        if (asking is { IsCompleted: false } || Clock.Now - busyAt < TimeSpan.FromSeconds(1.5)) return;
        var scale = Taskbar.Scale;   // не у окна: пока виджет ни разу не показали (панель спрятана), оно масштаба не знает
        var ask = Task.Run(() => ReadBusy(scale));
        asking = ask;
        // Windows не ответила за 2 с — не ждём, попробуем в следующий раз
        Task.WhenAny(ask, Task.Delay(2000)).ContinueWith(done => Dispatcher.BeginInvoke(() =>
        {
            busyAt = Clock.Now;
            if (done.Result != ask || ask.Result == null) return;
            var changed = busy == null || !busy.SequenceEqual(ask.Result);
            busy = ask.Result;
            if (changed && IsVisible && !Dragging) Place();   // значки сдвинулись — переставляемся сразу
        }));
    }

    // Полоса значков панели задач. Пока Проводник жив, она та же — ищем её один раз, а не обходим всю панель каждые 1,5 с
    static AutomationElement? frame, bar;   // bar — сама панель задач: по её ширине переводим пиксели
    // Панель без такой полосы (Windows 10, StartAllBack) — не обходим её всю каждые 1,5 с: после 10 промахов подряд пробуем раз в 30 с.
    // Первые промахи — каждые 1,5 с, как раньше: после входа и перезапуска Проводника полоса появляется чуть позже окна панели,
    // и виджет полминуты стоял бы не на своём месте
    static DateTime noFrameUntil;
    static int misses;   // сколько раз подряд полосу не нашли

    // Кнопки на панели задач: «Пуск», поиск, погода, значки программ. Их места — то, что занято
    static List<(double L, double R)>? ReadBusy(double scale)
    {
        try
        {
            if (frame == null && Clock.Now < noFrameUntil) return null;
            var trayWnd = FindWindow("Shell_TrayWnd", null);
            bar ??= AutomationElement.FromHandle(trayWnd);
            frame ??= bar.FindFirst(TreeScope.Descendants,
                new PropertyCondition(AutomationElement.ClassNameProperty, "Taskbar.TaskbarFrameAutomationPeer"));
            if (frame == null) { noFrameUntil = Clock.Now + TimeSpan.FromSeconds(++misses < 10 ? 1.5 : 30); return null; }
            misses = 0;
            // UI Automation всегда отдаёт настоящие пиксели экрана, а Windows нам — свои, если масштаб сменили после запуска.
            // Переводим по ширине самой панели: она начинается с x = 0 и там, и там. Масштаб не менялся — k = 1
            var p = bar.Current.BoundingRectangle;
            var k = GetWindowRect(trayWnd, out var w) && w.Right > w.Left && p.Width > 0 ? (w.Right - w.Left) / p.Width : 1;
            // Полосу ищем выше, до кэша: найденная под кэшем она была бы без живой ссылки, и FindAll падал бы
            var cache = new CacheRequest { AutomationElementMode = AutomationElementMode.None };   // только прямоугольники, одним вызовом, без живых ссылок на элементы Проводника
            cache.Add(AutomationElement.BoundingRectangleProperty);
            AutomationElementCollection buttons;
            using (cache.Activate()) buttons = frame.FindAll(TreeScope.Children, System.Windows.Automation.Condition.TrueCondition);
            var list = new List<(double, double)>();
            foreach (AutomationElement button in buttons)
            {
                var r = button.Cached.BoundingRectangle;
                if (!r.IsEmpty && r.Width > 0) list.Add((r.Left * k / scale, r.Right * k / scale));
            }
            if (list.Count == 0) { frame = bar = null; return null; }   // «Пуск» есть всегда: пусто — полоса устарела (Проводник перезапустился), ищем заново
            return list;
        }
        catch { frame = bar = null; return null; }   // Windows не ответила, Проводник перезапустился или панель другая (Windows 10) — работаем по-старому
    }

    // Где начинаются значки у часов. Не нашли — считаем, что они занимают ~290 пикселей справа
    double TrayLeft()
    {
        var tray = FindWindowEx(FindWindow("Shell_TrayWnd", null), IntPtr.Zero, "TrayNotifyWnd", null);
        if (tray != IntPtr.Zero && GetWindowRect(tray, out var r) && r.Left > 0)
            return r.Left / Taskbar.Scale;
        return SystemParameters.PrimaryScreenWidth - 290;
    }

    void OnDown(object s, MouseButtonEventArgs e)
    {
        PlayerMenu.CloseNow();   // обычно Windows закрывает меню сама, и этот клик до виджета не доходит; здесь — если меню фокуса не получило
        var before = new Point(Left, Top);
        Dragging = true;   // пока тащат, таймер мини-плеера не ставит виджет на место
        try { DragMove(); }               // ждёт, пока кнопку мыши отпустят
        finally { Dragging = false; }     // даже если DragMove упал — флаг не залипнет
        if (Left == before.X && Top == before.Y) { Clicked?.Invoke(); return; }

        if (Top + Height / 2 < SystemParameters.PrimaryScreenHeight - Taskbar.Height - 4)
        {
            PulledOut?.Invoke(new Point(BodyLeft, Top));   // вытащили вверх
            return;
        }
        CustomLeft = Math.Max(0, BodyLeft);   // передвинули вдоль панели; за левым краем — значит «в самом начале», а не «не задано» (-1)
        Moved?.Invoke();
        Place();
    }

    void OnEnter(object s, MouseEventArgs e) => Anim.To(HoverBg, OpacityProperty, 1, 120);
    void OnLeave(object s, MouseEventArgs e) => Anim.To(HoverBg, OpacityProperty, 0, 200);

    // Правая кнопка — меню: каким плеером управлять и настройки
    void OnMenu(object s, MouseButtonEventArgs e) => PlayerMenu.Toggle(this, e);

    void OnPrev(object s, RoutedEventArgs e) => Media.Previous();
    void OnPlay(object s, RoutedEventArgs e) => Media.PlayPause();
    void OnNext(object s, RoutedEventArgs e) => Media.Next();
}
