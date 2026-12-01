using System.IO;
using System.Runtime.InteropServices;
using System.Text.Json;
using System.Windows;
using System.Windows.Input;
using System.Windows.Media.Animation;
using System.Windows.Threading;

namespace TuneDock;

// Где мини-плеер: свободно, в стене слева/справа или в панели задач
public enum Side { None, Left, Right, Taskbar }

// Где стоит мини-окно — запоминаем между запусками
public record WindowPos(Side Dock, double Left, double Top, double BarLeft = -1);

public partial class MiniWindow : Window
{
    [DllImport("user32.dll")] static extern bool GetCursorPos(out POINT p);
    struct POINT { public int X, Y; }

    static readonly string PosFile = Path.Combine(YouTube.Folder, "window.json");
    const double Peek = 6;        // сколько пикселей торчит из стены
    const double BarWidth = 290;  // ширина виджета в панели задач

    LibraryWindow? library;
    BarWindow? bar;            // виджет в панели задач (есть, только когда плеер «в панели»)
    DateTime libraryClosedAt, mouseNearAt;
    bool userHidden, dragging, gone, fullscreen, fullscreenRaw;
    DateTime? noFullscreenSince;   // с какого момента игры на весь экран нет (для плавного возвращения)
    bool tucked;               // спрятан в стене (торчит 6 px) — анимаций там не видно, не тратим на них кадры
    Side dock;                 // свободно / в стене / в панели задач
    double homeLeft, homeTop;  // где стоит, если свободно
    bool taskbarLost;          // панель задач пропала (перезапуск Проводника) — когда вернётся, вернём и виджет
    double barLeft = -1;       // где стоит в панели задач
    double? target;            // куда окно едет сейчас
    string? shownTrack;
    string? marqueeKey;        // с какими настройками бегущая строка уже запущена
    int ticks;

    // Настройки, от которых зависит бегущая строка: включена ли, скорость анимаций, кнопки в виджете (меняют ширину названия)
    static string MarqueeKey()
    {
        var s = Settings.Current;
        return $"{s.Marquee}|{s.AnimSpeed}|{s.TaskbarControls}";
    }

    // Высота панели задач снизу (0 — если панель не снизу)
    static double TaskbarHeight => SystemParameters.PrimaryScreenHeight - SystemParameters.WorkArea.Bottom;

    public MiniWindow()
    {
        InitializeComponent();

        // По умолчанию — правый нижний угол над панелью задач
        var area = SystemParameters.WorkArea;
        homeLeft = area.Right - 310 - 12;
        homeTop = area.Bottom - 120 - 12;
        LoadPos();
        ApplySize();
        Left = WantedLeft();

        SourceInitialized += (_, _) =>
        {
            Glass.Apply(this);
            Glass.NoActivate(this);   // клик по мини-окну не забирает фокус у большого окна
        };
        Media.Changed += () => Dispatcher.Invoke(ShowTrack);
        Media.TrackChanged += () => Dispatcher.Invoke(OnTrackChanged);
        marqueeKey = MarqueeKey();
        Settings.Changed += () =>
        {
            ApplySize();
            ShowTrack();
            // Бегущую строку перезапускаем, только если поменяли то, что на неё влияет
            // (иначе каждый шаг ползунка затемнения сбрасывал бы её в начало)
            var key = MarqueeKey();
            if (key == marqueeKey) return;
            marqueeKey = key;
            Remarquee();                         // бегущую строку могли включить/выключить
            bar?.Remarquee();                    // и у виджета в панели задач
        };

        // Поменялось место на экране (другое разрешение, панель задач спряталась) — заново вписываем окно
        SystemParameters.StaticPropertyChanged += (_, e) =>
        {
            if (e.PropertyName != nameof(SystemParameters.WorkArea) || dragging) return;
            if (dock == Side.Taskbar && TaskbarHeight <= 20)
            {
                taskbarLost = true;
                dock = Side.None;   // панели снизу больше нет — снова мини-плеер (в файл не пишем: как в LoadPos, при следующем запуске виджет вернётся)
                ApplySize();
                BeginAnimation(LeftProperty, null);
                Left = WantedLeft();   // сразу на место, а не лететь из-за экрана
                return;
            }
            if (taskbarLost && dock == Side.None && TaskbarHeight > 20)
            {
                taskbarLost = false;   // панель задач вернулась — возвращаем туда и виджет
                dock = Side.Taskbar;
                ApplySize();
                return;
            }
            ApplySize();   // ApplySize поджимает окно под новый экран и переставляет виджет
        };
        // Спрятали окно — эквалайзер и бегущая строка останавливаются, показали — запускаются снова
        IsVisibleChanged += (_, _) =>
        {
            UpdateEq();
            Remarquee();
        };
        Loaded += async (_, _) =>
        {
            Tray.Start(ShowLibrary, () => userHidden = !userHidden, Exit);
            ShowTrack();   // сразу «ничего не играет», даже если служба Windows ответит не скоро (или никогда)
            await Media.Start();
        };

        // 20 раз в секунду: полоска прогресса, выезд из стены, прятки в играх
        var timer = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(50) };
        timer.Tick += (_, _) => Tick();
        timer.Start();
    }

    void ShowTrack()
    {
        // Новый трек — текст плавно уезжает и приезжает (первый раз — просто ставим)
        var track = Media.Title + "|" + Media.Artist;
        if (track != shownTrack)
        {
            if (shownTrack == null) SetTexts();
            else Anim.SwapText(TextColumn, SetTexts);
            shownTrack = track;
        }
        Anim.SwapCover(CoverImage, CoverNext, Media.Cover);
        bar?.ShowTrack();
        UpdateEq();
        ShowBackground();

        // Повтор / перемешать: включено — цветом акцента, выключено — полупрозрачные (как во FluentFlyout)
        ShuffleButton.SetResourceReference(ForegroundProperty, Media.Shuffle || Media.ShuffledByUs ? "Accent" : "Fg");
        RepeatButton.SetResourceReference(ForegroundProperty,
            Media.Repeat == Windows.Media.MediaPlaybackAutoRepeatMode.None ? "Fg" : "Accent");
        RepeatButton.Content = Media.Repeat == Windows.Media.MediaPlaybackAutoRepeatMode.Track ? "" : "";
        SetToggle(ShuffleButton, Media.ShuffleAvailable, Media.Shuffle || Media.ShuffledByUs, "Shuffle");
        SetToggle(RepeatButton, Media.RepeatAvailable, Media.Repeat != Windows.Media.MediaPlaybackAutoRepeatMode.None, "Repeat");

        PlayButton.Content = Media.IsPlaying ? "" : "";   // пауза / play
        PlayButton.ToolTip = Loc.T(Media.IsPlaying ? "Pause" : "Play");
        Tray.SetText(Media.Artist == "" ? Media.Title : Media.Title + " — " + Media.Artist);
    }

    // Эквалайзер танцует, только когда его видно — иначе анимация зря рисует кадры без остановки
    void UpdateEq()
    {
        var on = IsVisible && !tucked && Media.IsPlaying && Settings.Current.Equalizer;   // в стене его тоже не видно
        if (on == (Eq.Visibility == Visibility.Visible)) return;   // ничего не поменялось
        var dance = (Storyboard)FindResource("EqDance");
        if (on) dance.Begin(this, true); else dance.Stop(this);
        Eq.Visibility = on ? Visibility.Visible : Visibility.Collapsed;
    }

    // Кнопка повтора/перемешивания: включено — ярко, выключено — полупрозрачно,
    // а если плеер (например, браузер) такое не умеет — совсем бледная, не нажимается и объясняет почему
    static void SetToggle(System.Windows.Controls.Button b, bool available, bool on, string name)
    {
        b.IsEnabled = available;
        // Включено — кнопка-кружок цвета акцента (как «играть»), чтобы сразу было видно; выключено — обычный значок
        var lit = available && on;
        b.Style = (Style)Application.Current.FindResource(lit ? "AccentButton" : "IconButton");
        if (lit) b.ClearValue(ForegroundProperty);           // цвет значка на кружке задаёт сам стиль (OnAccent)
        else b.SetResourceReference(ForegroundProperty, "Fg");
        b.Opacity = !available ? 0.25 : lit ? 1 : 0.6;
        // ничего не играет — просто название кнопки, винить браузер не за что
        b.ToolTip = available || !Media.HasPlayer ? Loc.T(name) : Loc.T("NotSupported");
        System.Windows.Controls.ToolTipService.SetShowOnDisabled(b, true);
    }

    void SetTexts()
    {
        TitleText.Text = Media.Title;
        ArtistText.Text = Media.Artist;
        Remarquee();
    }

    // Бегущая строка крутится, только когда окно не спрятано в стене
    void Remarquee()
    {
        if (!tucked) { Anim.Marquee(TitleText, TitleBox); return; }
        // Останавливаем через ту же очередь, что и Marquee: тогда запущенный чуть раньше Marquee не включит её снова
        Dispatcher.BeginInvoke(DispatcherPriority.Loaded, () =>
        {
            if (tucked) Anim.Shift(TitleText).BeginAnimation(System.Windows.Media.TranslateTransform.XProperty, null);
        });
    }

    // Заехали в стену / выехали из неё: останавливаем или снова запускаем эквалайзер и бегущую строку
    void SetTucked(bool v)
    {
        if (tucked == v) return;
        tucked = v;
        UpdateEq();
        Remarquee();
        if (!v) UpdateProgress();   // выезжаем — полоска сразу свежая, не ждём следующего обновления
    }

    void UpdateProgress()
    {
        var part = Media.Duration > TimeSpan.Zero ? Media.Position / Media.Duration : 0;
        Progress.Width = ProgressTrack.ActualWidth * part;
        // Пока ползунок тянут или по нему кликнули (кнопка мыши ещё зажата) — не дёргаем его,
        // иначе клик по полоске перематывал бы обратно на текущее место
        if (!SeekSlider.IsMouseCaptureWithin && !(SeekSlider.IsMouseOver && Mouse.LeftButton == MouseButtonState.Pressed))
        {
            SeekSlider.Value = part;
            PositionText.Text = Time(Media.Position);
            DurationText.Text = Time(Media.Duration);
        }
    }

    void Tick()
    {
        // Прогресс обновляем, только когда окно видно (и не спрятано в стене), и 4 раза в секунду — чаще глаз не заметит
        if (IsVisible && !tucked && ticks % 5 == 0) UpdateProgress();

        if (ticks++ % 2 == 0)   // 10 раз в секунду: проверка очень дешёвая, а игра прячет/возвращает плеер почти сразу
        {
            fullscreenRaw = Fullscreen.IsActive();
            // Прячемся сразу, а показываемся, только когда игры на весь экран нет уже 0,4 с подряд:
            // при выходе из игры Windows ещё мгновение «дёргает» её окно, и виджет мелькал
            if (fullscreenRaw) noFullscreenSince = null;
            else noFullscreenSince ??= DateTime.Now;
            var calm = noFullscreenSince != null && DateTime.Now - noFullscreenSince >= TimeSpan.FromMilliseconds(400);
            fullscreen = Settings.Current.HideInFullscreen && (fullscreenRaw || (fullscreen && !calm));
        }
        if (dragging) return;

        // В панели задач вместо мини-плеера живёт виджет: прячем его в играх, раз в 1,5 с поправляем место
        if (dock == Side.Taskbar && bar != null)
        {
            SetTucked(false);
            Visibility = Visibility.Hidden;
            bar.Visibility = userHidden || fullscreen ? Visibility.Hidden : Visibility.Visible;
            if (ticks % 30 == 0 && !bar.Dragging) bar.Place();   // пока виджет тащат — не ставим его на место
            return;
        }

        // Возвращаемся после игры: сначала делаем окно видимым, потом въезжаем
        var hide = userHidden || fullscreen;
        if (!hide && gone) { gone = false; Visibility = Visibility.Visible; }

        var want = WantedLeft();
        // Окно должно стоять «в стене» (торчат 6 px)? Те же формулы, что в WantedLeft
        var a = SystemParameters.WorkArea;
        var inWall = !hide && (dock == Side.Right ? want == a.Right - Peek : dock == Side.Left && want == a.Left - Width + Peek);
        if (!inWall) SetTucked(false);   // начали выезжать — анимации включаем сразу

        if (target is double t && Math.Abs(t - want) < 0.5) return;
        target = want;
        Anim.To(this, LeftProperty, want, hide ? 300 : 220, done: () =>
        {
            if (hide) { gone = true; Visibility = Visibility.Hidden; }   // уехало за экран — прячем совсем
            if (inWall && target == want) SetTucked(true);                // заехало в стену до конца — анимации выключаем
        });
    }

    // Где окно должно стоять прямо сейчас (по горизонтали)
    double WantedLeft()
    {
        var a = SystemParameters.WorkArea;
        if (dock == Side.Taskbar) return -20000;   // мини-плеер спрятан за экраном, в панели — виджет
        bool leftHalf = dock == Side.Left || (dock == Side.None && homeLeft + Width / 2 < a.Left + a.Width / 2);

        // Игра / спрятали через трей — уезжаем за ближний край экрана
        if (userHidden || fullscreen) return leftHalf ? a.Left - Width - 8 : a.Right + 8;
        if (dock == Side.None) return Math.Clamp(homeLeft, a.Left, Math.Max(a.Left, a.Right - Width));   // большой размер / меньший экран — поджимаем только показ

        // В стене: мышь рядом (или открыты плейлисты) — выезжаем, ушла — через полсекунды заезжаем обратно
        if (MouseNear()) mouseNearAt = DateTime.Now;
        var peek = library != null || DateTime.Now - mouseNearAt < TimeSpan.FromMilliseconds(500);
        return dock == Side.Right
            ? (peek ? a.Right - Width : a.Right - Peek)
            : (peek ? a.Left : a.Left - Width + Peek);
    }

    bool MouseNear()
    {
        if (!GetCursorPos(out var p) || PresentationSource.FromVisual(this) is not { } src) return false;
        var m = src.CompositionTarget.TransformFromDevice.Transform(new Point(p.X, p.Y));
        const double gap = 12;
        return m.X >= Left - gap && m.X <= Left + Width + gap && m.Y >= Top - gap && m.Y <= Top + Height + gap;
    }

    // Новая песня — на пару секунд показываем уведомление (но не в игре и не поверх плейлистов)
    void OnTrackChanged()
    {
        if (library == null && !fullscreenRaw && Settings.Current.ToastEnabled) TrackToast.Pop();
    }

    // Режим: виджет в панели задач или обычный мини-плеер (его размер — из настроек)
    // Фон из обложки — три стиля, как во FluentFlyout:
    // 1 — обложка ×1.2, размытие 50, края плавно растворяются;
    // 2 — растянута на всё окно ×1.8, сильное размытие 200 («цветное облако»), 80%;
    // 3 — как первый, но едва заметный (30%)
    void ShowBackground()
    {
        var style = Settings.Current.MiniBackground;
        // Новая песня, а её обложка ещё не пришла — оставляем прошлый фон, чтобы он не пропадал на секунду
        if (style != 0 && Media.Cover == null && Media.HasTrack && style == shownBgStyle && BgLayer.Visibility == Visibility.Visible) return;
        if (style == 0 || Media.Cover == null)
        {
            BgLayer.Visibility = Visibility.Collapsed;
            BgArt.Source = null;
            return;
        }
        // та же обложка и тот же стиль — ничего не делаем (ShowTrack вызывается и на паузу, и на смену времени)
        if (BgArt.Source == Media.Cover && style == shownBgStyle && BgLayer.Visibility == Visibility.Visible) return;
        shownBgStyle = style;

        BgArt.Stretch = style == 2 ? System.Windows.Media.Stretch.Fill : System.Windows.Media.Stretch.UniformToFill;
        BgScale.ScaleX = BgScale.ScaleY = style == 2 ? 1.8 : 1.2;
        BgBlur.Radius = style == 2 ? 200 : 50;
        BgArt.OpacityMask = style == 1 ? EdgeFade : null;
        var opacity = style switch { 2 => 0.8, 3 => 0.3, _ => 1.0 };

        // Новая обложка проявляется плавно. Важно: анимируем прозрачность всего слоя BgLayer, а не самой картинки внутри.
        // Слой «запечён» (BitmapCache): размытие считается один раз, а прозрачность слоя видеокарта меняет даром.
        // Если анимировать картинку внутри — размытие пересчитывается на каждом кадре, и смена трека тормозит
        BgArt.Opacity = opacity;
        BgArt.Source = Media.Cover;
        BgLayer.Visibility = Visibility.Visible;
        BgLayer.Opacity = 0;
        Anim.To(BgLayer, OpacityProperty, 1, 400);
    }

    int shownBgStyle;   // какой стиль фона уже на экране

    // Маска «края растворяются»: в центре обложка видна целиком, к краям — исчезает
    static readonly System.Windows.Media.Brush EdgeFade = MakeEdgeFade();
    static System.Windows.Media.Brush MakeEdgeFade()
    {
        var b = new System.Windows.Media.RadialGradientBrush(
            System.Windows.Media.Color.FromArgb(255, 0, 0, 0), System.Windows.Media.Color.FromArgb(0, 0, 0, 0))
        { RadiusX = 0.75, RadiusY = 0.9 };
        b.Freeze();
        return b;
    }

    void ApplySize()
    {
        var s = Settings.Current;
        var a = SystemParameters.WorkArea;

        if (dock == Side.Taskbar)
        {
            if (bar == null)
            {
                bar = new BarWindow();
                bar.Clicked += ToggleLibrary;
                bar.Moved += () => { barLeft = bar.CustomLeft; SavePos(); };
                bar.PulledOut += PullOutOfTaskbar;
            }
            bar.CustomLeft = barLeft;
            if (!userHidden && !fullscreen) bar.Show();   // в игре / спрятан через трей — не мигаем, покажет Tick
            bar.Place();
            bar.ShowTrack();
            // Мини-плеер убираем за экран. Visibility до первого показа не трогаем:
            // иначе Windows его так и не покажет и не запустится чтение «что играет» и значок в трее
            BeginAnimation(LeftProperty, null);
            Left = -20000;
            if (IsLoaded) Visibility = Visibility.Hidden;
        }
        else
        {
            bar?.Hide();
            if (!gone) Visibility = Visibility.Visible;
            var scale = s.Size switch { 0 => 0.9, 2 => 1.15, _ => 1.0 };
            Zoom.ScaleX = Zoom.ScaleY = scale;
            SeekRow.Visibility = s.ShowSeekbar ? Visibility.Visible : Visibility.Collapsed;
            ProgressTrack.Visibility = s.ShowSeekbar ? Visibility.Collapsed : Visibility.Visible;
            RepeatButton.Visibility = ShuffleButton.Visibility = s.ShowRepeatShuffle ? Visibility.Visible : Visibility.Collapsed;
            Width = 310 * scale;
            Height = (s.ShowSeekbar ? 120 : 102) * scale;
            Top = Math.Clamp(homeTop, a.Top, Math.Max(a.Top, a.Bottom - Height));   // на экране поджимаем, а запомненное место не трогаем
        }
        target = null;   // пересчитать, куда вставать по горизонтали
    }

    static string Time(TimeSpan t) => $"{(int)t.TotalMinutes}:{t.Seconds:00}";

    // Плеер не умеет перематывать (или нет длины) — клик ничего не делает, ползунок сам вернётся
    void OnSeek(object s, MouseButtonEventArgs e) { if (Media.CanSeek) Media.Seek(SeekSlider.Value * Media.Duration); }
    void OnShuffle(object s, RoutedEventArgs e)
    {
        // Кнопка загорается и горит, пока очередь перемешана (Media.ShuffledByUs) — ShowTrack сам её покрасит
        Media.ToggleShuffle();
        ShowTrack();
    }
    void OnRepeat(object s, RoutedEventArgs e) => Media.CycleRepeat();
    void OnPrev(object s, RoutedEventArgs e) => Media.Previous();
    void OnPlay(object s, RoutedEventArgs e) => Media.PlayPause();
    void OnNext(object s, RoutedEventArgs e) => Media.Next();

    void Exit()
    {
        PlayerWindow.Quitting = true;
        Tray.Stop();
        Application.Current.Shutdown();
    }

    void OnEmptyClick(object s, MouseButtonEventArgs e)
    {
        // Останавливаем выезд/заезд, чтобы окно тащилось с того места, где его видно
        var now = Left;
        BeginAnimation(LeftProperty, null);
        Left = now;

        var before = new Point(Left, Top);
        dragging = true;
        try { DragMove(); }                          // ждёт, пока кнопку мыши отпустят
        finally { dragging = false; }                // даже если DragMove упал — флаг не залипнет
        target = null;

        if (Left == before.X && Top == before.Y)     // окно не сдвинулось — значит это клик
        {
            ToggleLibrary();
            return;
        }

        taskbarLost = false;   // пользователь сам переставил окно — его выбор главнее
        var a = SystemParameters.WorkArea;
        var centerY = Top + Height / 2;

        if (TaskbarHeight > 20 && centerY > a.Bottom)
        {
            // Опустили на панель задач — превращаемся в виджет внутри неё, там, где отпустили
            dock = Side.Taskbar;
            barLeft = Left + Width / 2 - BarWidth / 2;
            homeLeft = Math.Clamp(homeLeft, a.Left, a.Right - 310);
            SavePos();
            Settings.Set("TaskbarPosition", 3);   // «где отпустил»; заодно применит режим
            return;
        }
        else
        {
            homeTop = Math.Clamp(Top, a.Top, Math.Max(a.Top, a.Bottom - Height));   // отпустили ниже края — запоминаем место, которое видно

            // Отпустили у края экрана — окно «вдавливается» в стену
            const double snap = 8;
            if (Left <= a.Left + snap) dock = Side.Left;
            else if (Left + Width >= a.Right - snap) dock = Side.Right;
            else { dock = Side.None; homeLeft = Math.Clamp(Left, a.Left, a.Right - 310); }
        }
        ApplySize();
        Left = WantedLeft();
        mouseNearAt = DateTime.Now;   // не прячемся мгновенно — даём убрать мышь
        SavePos();
    }

    // Виджет вытащили из панели задач вверх — снова обычный мини-плеер в том месте
    void PullOutOfTaskbar(Point p)
    {
        var a = SystemParameters.WorkArea;
        dock = Side.None;
        homeLeft = Math.Clamp(p.X, a.Left, a.Right - 310);
        homeTop = Math.Clamp(p.Y - 80, a.Top, a.Bottom - 120);
        ApplySize();
        BeginAnimation(LeftProperty, null);
        Left = homeLeft;
        SavePos();
    }

    // Большое окно открыто — закрываем, закрыто — открываем
    void ToggleLibrary()
    {
        if (library != null) library.Close();
        else ShowLibrary();
    }

    void ShowLibrary()
    {
        if (library != null) { library.Activate(); return; }
        // Клик по значку в трее сначала сам закрывает окно (оно теряет фокус) — не открываем его тут же снова
        if (DateTime.Now - libraryClosedAt < TimeSpan.FromMilliseconds(400)) return;

        // Плейлисты открываются над тем, что сейчас на экране: виджетом в панели задач или мини-плеером
        library = new LibraryWindow(dock == Side.Taskbar && bar != null ? bar : this);
        library.Closed += (_, _) => { library = null; libraryClosedAt = DateTime.Now; };
        library.Show();
        library.Activate();
    }

    void LoadPos()
    {
        try
        {
            if (JsonSerializer.Deserialize<WindowPos>(File.ReadAllText(PosFile)) is { } p)
            {
                var a = SystemParameters.WorkArea;
                dock = p.Dock == Side.Taskbar && TaskbarHeight <= 20 ? Side.None : p.Dock;
                homeLeft = Math.Clamp(p.Left, a.Left, a.Right - 310);
                homeTop = Math.Clamp(p.Top, a.Top, a.Bottom - 102);
                barLeft = p.BarLeft;
            }
        }
        catch { }   // файла ещё нет — стоим в углу по умолчанию
    }

    // Не смогли сохранить позицию (файл занят) — не страшно, SafeWrite не роняет программу
    void SavePos() =>
        Cache.SafeWrite(PosFile, JsonSerializer.Serialize(new WindowPos(dock, homeLeft, homeTop, barLeft)));
}
