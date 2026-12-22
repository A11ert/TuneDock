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
        volumeHint = new VolumeHint(ArtistText, () => Anim.Line(ArtistText, ArtistBox, restart: true));
        MouseWheel += (_, e) => volumeHint.Wheel(e);   // колесо над виджетом — громкость
        void OnLine() { if (!volumeHint.Showing) Anim.Line(ArtistText, ArtistBox, restart: true); }   // поют следующую строчку
        Lyrics.LineChanged += OnLine;
        Closed += (_, _) => Lyrics.LineChanged -= OnLine;
        // виджет сузился (появились значки на панели задач) или спрятал кнопки — строчку песни подгоняем под новую ширину
        ArtistBox.SizeChanged += (_, e) => { if (e.WidthChanged && !volumeHint.Showing) Anim.Line(ArtistText, ArtistBox, restart: true); };
        // Скруглённые углы по текущему размеру (виджет становится уже, если на панели мало места)
        SizeChanged += (_, e) =>
        {
            Root.Clip = new RectangleGeometry(new System.Windows.Rect(0, 0, ActualWidth, ActualHeight), 6, 6);
            if (e.WidthChanged) Anim.Marquee(TitleText, TitleBox);   // виджет стал уже/шире — бегущую строку пересчитываем под новое место
        };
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
        timer.Tick += (_, _) => { if (IsVisible) Glass.BringToTop(this); };
        timer.Start();

        // Windows поднимает панель задач над нами при каждой смене активного окна (открыли Edge, развернули окно,
        // кликнули по значку) — таймер в 300 мс не успевал, и виджет на 0,1–0,3 с пропадал («мерцал»).
        // Поэтому просим Windows сразу сообщать о смене активного окна и поднимаемся в тот же миг.
        // Проводник поднимает панель ещё раз-другой уже после этого сообщения (запись показала 40–60 мс под панелью),
        // поэтому следующие 0,25 с поднимаемся на каждом кадре экрана
        onForeground = (_, _, _, _, _, _, _) => RaiseSoon();
        hook = SetWinEventHook(ForegroundEvent, ForegroundEvent, IntPtr.Zero, onForeground, 0, 0, OutOfContext);
        Closed += (_, _) => { if (hook != IntPtr.Zero) UnhookWinEvent(hook); CompositionTarget.Rendering -= RaiseEveryFrame; };
    }

    delegate void WinEventProc(IntPtr hook, uint ev, IntPtr hwnd, int obj, int child, uint thread, uint time);
    [DllImport("user32.dll")] static extern IntPtr SetWinEventHook(uint min, uint max, IntPtr module, WinEventProc proc, uint pid, uint tid, uint flags);
    [DllImport("user32.dll")] static extern bool UnhookWinEvent(IntPtr hook);
    const uint ForegroundEvent = 0x0003;                       // EVENT_SYSTEM_FOREGROUND — сменилось активное окно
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
    }

    public void ShowTrack()
    {
        var s = Settings.Current;
        // Новая песня: запоминаем, когда началась (до проверки фона ниже); бегущая строка всё равно стартует после TitleText.Text
        // Сравниваем с исполнителем: у двух песен подряд название бывает одно («Intro», кавер) — иначе фон моргал бы пустым
        var track = Media.Title + "|" + Media.Artist;
        if (shownTrack != track) { shownTrack = track; titleAt = Clock.Now; Anim.Marquee(TitleText, TitleBox); }
        TitleText.Text = Media.Title;
        if (!volumeHint.Showing) Anim.Line(ArtistText, ArtistBox);   // крутят колесо — исполнителя вернёт VolumeHint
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
    }

    // Настройки поменялись (бегущая строка, скорость, кнопки) — перезапускаем бегущую строку
    public void Remarquee() => Anim.Marquee(TitleText, TitleBox);

    public const double FullWidth = 290;   // полная ширина виджета (её же берёт мини-плеер, когда его бросают на панель)
    const double MinWidth_ = 200, Gap = 8;

    // Встаём в панель задач: слева / по центру / у часов / где отпустили —
    // но только на свободное место, не поверх значков программ, «Пуска», поиска и погоды
    public void Place()
    {
        var a = SystemParameters.WorkArea;
        var screenW = SystemParameters.PrimaryScreenWidth;
        var barH = SystemParameters.PrimaryScreenHeight - a.Bottom;
        Height = Math.Clamp(barH, 0, 40);   // тонкая панель задач (Windows 10, мелкие значки) — виджет не вылезает за неё
        Top = a.Bottom + (barH - Height) / 2;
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
            Width = FullWidth;
            var asked = busy != null || noFrameUntil != default;
            Left = Math.Clamp(pos == 3 || !asked ? want : tray - FullWidth - 6, 0, screenW - Width);
            return;
        }

        // Подходят промежутки, куда виджет влезает хотя бы узким; среди них — ближайший к желаемому месту
        var fit = zones.Where(z => z.End - z.Start >= MinWidth_).ToList();
        if (fit.Count == 0) fit = zones;   // совсем тесно — берём самый подходящий из того, что есть
        var zone = pos == 0 ? fit.First()
                 : pos == 2 ? fit.Last()
                 : fit.OrderBy(z => Distance(z, want, Math.Min(FullWidth, z.End - z.Start))).First();

        Width = Math.Clamp(zone.End - zone.Start, Math.Min(MinWidth_, zone.End - zone.Start), FullWidth);
        // При 125–175% края дробные: End-(End-Start) бывает на 1e-14 меньше Start, и Math.Clamp падал —
        // а с ним и Tick мини-плеера до bar.Visibility (после игры виджет не возвращался)
        Left = pos == 2 ? zone.End - Width : Math.Max(zone.Start, Math.Min(want, zone.End - Width));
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
        var scale = PresentationSource.FromVisual(this)?.CompositionTarget.TransformToDevice.M11 ?? 1;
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
