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

    LibraryWindow? library;
    BarWindow? bar;            // виджет в панели задач (есть, только когда плеер «в панели»)
    LyricsWindow? lyrics;      // панель с текстом песни над плеером или виджетом
    DateTime libraryClosedAt, mouseNearAt;
    bool userHidden, dragging, gone, fullscreen, fullscreenRaw;
    DateTime? noFullscreenSince;   // с какого момента игры на весь экран нет (для плавного возвращения)
    bool tucked;               // спрятан в стене (торчит 6 px) — анимаций там не видно, не тратим на них кадры
    Side dock;                 // свободно / в стене / в панели задач
    double homeLeft, homeTop;  // где стоит, если свободно
    bool taskbarLost;          // панель задач пропала (перезапуск Проводника) или её не было при запуске — когда появится, вернём и виджет
    double barLeft = -1;       // где стоит в панели задач
    double? target;            // куда окно едет сейчас
    string? shownTrack;
    bool? shownPlaying;        // пауза или играет — с каким состоянием бегущая строка уже запущена
    string? marqueeKey;       // с какими настройками бегущая строка уже запущена
    readonly DispatcherTimer timer = new();               // поле: ApplySize меняет частоту под режим
    readonly VolumeHint volumeHint;                       // громкость колесом — видна на месте исполнителя
    DateTime progressAt, fullscreenAt, placedAt;          // когда последний раз обновляли (Clock.Now)

    // Настройки, от которых зависит бегущая строка: включена ли, скорость анимаций, кнопки в виджете (меняют ширину названия)
    static string MarqueeKey()
    {
        var s = Settings.Current;
        return $"{s.Marquee}|{s.AnimSpeed}|{s.TaskbarControls}";
    }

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
        volumeHint = new VolumeHint(ArtistText);
        MouseWheel += (_, e) => volumeHint.Wheel(e);   // колесо над плеером — громкость
        MouseRightButtonUp += (_, e) => PlayerMenu.Toggle(this, e);   // правая кнопка — то же меню, что у виджета
        Media.Changed += () => Dispatcher.BeginInvoke(ShowTrack);
        Media.TrackChanged += () => Dispatcher.BeginInvoke(OnTrackChanged);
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
            if (dock == Side.Taskbar && Taskbar.Height <= 20)
            {
                taskbarLost = true;
                dock = Side.None;   // панели снизу больше нет — снова мини-плеер (в файл не пишем: как в LoadPos, при следующем запуске виджет вернётся)
                ApplySize();
                Anim.StopSlide(this, LeftProperty);
                Left = WantedLeft();   // сразу на место, а не лететь из-за экрана
                return;
            }
            if (BackToTaskbar()) return;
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
            Resume.Choose = ShowLibrary;
            Tray.Start(ShowLibrary, () => userHidden = !userHidden, Exit);
            Updates.Start(Exit);   // после значка: о новой версии сообщает он
            Lyrics.Start();
            lyrics = new LyricsWindow();
            Hotkey.Start(ToggleQuick);
            SideButton.Start(ToggleQuick);   // то же окно по боковой кнопке мыши (если выбрана в настройках)
            ShowTrack();   // сразу «ничего не играет», даже если служба Windows ответит не скоро (или никогда)
            await Media.Start();
        };

        // Полоска прогресса, выезд из стены, прятки в играх: у стены 20 раз в секунду, иначе 10 (частоту ставит ApplySize)
        // Ошибка внутри Tick навсегда останавливает DispatcherTimer (WPF взводит его снова, только если обработчик вышел без ошибки) —
        // ловим и отдаём общему обработчику: error.log и перезапуск при поломке отрисовки — как раньше, а таймер живёт дальше
        timer.Tick += (_, _) =>
        {
            try { Tick(); }
            catch (Exception ex) { Dispatcher.BeginInvoke(() => System.Runtime.ExceptionServices.ExceptionDispatchInfo.Throw(ex)); }
        };
        timer.Start();
    }

    // Панель задач вернулась — возвращаем туда и виджет
    bool BackToTaskbar()
    {
        if (!taskbarLost || dock != Side.None || Taskbar.Height <= 20) return false;
        taskbarLost = false;
        dock = Side.Taskbar;
        ApplySize();
        return true;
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
            trackAt = Clock.Now;
            _ = RecheckBackground();   // у песни без обложки событий может больше не быть — проверим фон сами
        }
        // Пауза — строка встаёт в начало и стоит (иначе крутилась бы вечно и грузила процессор), снова играет — бежит
        if (shownPlaying != Media.IsPlaying) { shownPlaying = Media.IsPlaying; Remarquee(); bar?.Remarquee(); }
        Anim.SwapCover(CoverImage, CoverNext, Media.Cover);
        bar?.ShowTrack();
        UpdateEq();
        ShowBackground();
        ShowAccent();

        // Повтор одной песни — свой значок; цвет и вид кнопок (кружок акцента / бледные) задаёт SetToggle
        RepeatButton.Content = Media.Repeat == Windows.Media.MediaPlaybackAutoRepeatMode.Track ? "" : "";
        // Перемешано ли сейчас: плеер сам говорит Windows; наш флаг — только для встроенного YouTube Music (у Spotify и др. он чужой)
        SetToggle(ShuffleButton, Media.ShuffleAvailable, Media.CanShuffle ? Media.Shuffle : Media.IsEmbedded && Media.ShuffledByUs, "Shuffle");
        SetToggle(RepeatButton, Media.RepeatAvailable, Media.Repeat != Windows.Media.MediaPlaybackAutoRepeatMode.None, "Repeat");

        PlayButton.Content = Media.IsPlaying ? "" : "";   // пауза / play
        PlayButton.ToolTip = Loc.T(Media.IsPlaying ? "Pause" : "Play");
        if (ShowLike(LikeButton)) Remarquee();   // кнопка появилась/пропала — название стало уже/шире, бегущая строка пересчитывает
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
        // Включено — выделяем так же, как «играть» в выбранном стиле кнопок, чтобы сразу было видно; выключено — обычный значок
        var lit = available && on;
        Theme.StyleButton(b, main: false, lit);
        b.Opacity = !available ? 0.25 : lit ? 1 : 0.6;
        // ничего не играет — просто название кнопки, винить браузер не за что
        b.ToolTip = available || !Media.HasPlayer ? Loc.T(name) : Loc.T("NotSupported");   // видна и на выключенной кнопке (ShowOnDisabled в XAML)
    }

    // ♥: есть только у встроенного YouTube Music; в «Понравившихся» — залитое сердце цвета акцента, нет — контур.
    // Возвращает true, если кнопка появилась или пропала
    public static bool ShowLike(System.Windows.Controls.Button b)
    {
        var v = Media.Liked is null ? Visibility.Collapsed : Visibility.Visible;
        var toggled = b.Visibility != v;
        b.Visibility = v;
        var liked = Media.Liked == true;
        b.Content = liked ? "" : "";   // HeartFill / Heart
        if (liked) b.SetResourceReference(System.Windows.Controls.Control.ForegroundProperty, "Accent");
        else b.ClearValue(System.Windows.Controls.Control.ForegroundProperty);
        b.Opacity = liked ? 1 : 0.6;   // как у выключенных повтора и перемешивания
        b.ToolTip = Loc.T(liked ? "Unlike" : "Like");
        return toggled;
    }

    void SetTexts()
    {
        TitleText.Text = Media.Title;
        if (!volumeHint.Showing) ArtistText.Text = Media.Artist;   // крутят колесо — исполнителя вернёт VolumeHint
        Remarquee();
    }

    // Бегущая строка крутится, только когда окно не спрятано в стене
    void Remarquee()
    {
        if (!tucked) { Anim.Marquee(TitleText, TitleBox); return; }
        // Останавливаем через ту же очередь, что и Marquee: тогда запущенный чуть раньше Marquee не включит её снова
        Dispatcher.BeginInvoke(DispatcherPriority.Loaded, () =>
        {
            if (tucked) Anim.StopMarquee(TitleText);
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
        var part = Media.Duration > TimeSpan.Zero ? Math.Clamp(Media.Position / Media.Duration, 0, 1) : 0;   // отрицательная ширина уронила бы Tick
        Progress.Width = ProgressTrack.ActualWidth * part;
        // Пока ползунок тянут или по нему кликнули (кнопка мыши ещё зажата) — не дёргаем его,
        // иначе клик по полоске перематывал бы обратно на текущее место
        if (!SeekSlider.IsMouseCaptureWithin && !(SeekSlider.IsMouseOver && Mouse.LeftButton == MouseButtonState.Pressed))
        {
            SeekSlider.Value = part;
            // У радио и прямых эфиров длины нет — вместо вечных «0:00 / 0:00» время не показываем
            var live = Media.Duration <= TimeSpan.Zero;
            PositionText.Text = live ? "" : Time(Media.Position);
            DurationText.Text = live ? "" : Time(Media.Duration);
        }
    }

    void Tick()
    {
        // Пороги чуть меньше круглых: у Clock.Now шаг ~16 мс, иначе тики через раз проскакивали бы мимо.
        // Время запоминаем до работы: если шаг упадёт, следующие тики всё равно дойдут до остальных проверок
        var now = Clock.Now;
        // Прогресс обновляем, только когда окно видно (и не спрятано в стене), и около 4 раз в секунду — чаще глаз не заметит
        if (IsVisible && !tucked && now - progressAt >= TimeSpan.FromMilliseconds(230)) { progressAt = now; UpdateProgress(); }

        if (now - fullscreenAt >= TimeSpan.FromMilliseconds(80))   // 10 раз в секунду: проверка очень дешёвая, а игра прячет/возвращает плеер почти сразу
        {
            fullscreenAt = now;
            fullscreenRaw = Fullscreen.IsActive();
            // Прячемся сразу, а показываемся, только когда игры на весь экран нет уже 0,4 с подряд:
            // при выходе из игры Windows ещё мгновение «дёргает» её окно, и виджет мелькал
            if (fullscreenRaw) noFullscreenSince = null;
            else noFullscreenSince ??= Clock.Now;
            var calm = noFullscreenSince != null && Clock.Now - noFullscreenSince >= TimeSpan.FromMilliseconds(400);
            // Окно у мыши открыли в игре, а она свернулась (см. LibraryWindow.GiveBackFocus) — пока окно открыто и пока решаем,
            // вернуть ли игру, не вылезаем: она скоро вернётся. Не вернулась — покажемся сразу после этого
            fullscreen = Settings.Current.HideInFullscreen
                && (fullscreenRaw || (fullscreen && (!calm || library is { Quick: true } || LibraryWindow.Returning)));
        }
        // Текст песни — над тем, что видно: виджетом в панели задач или мини-плеером. В игре, в стене, под плейлистами или меню и спрятанным через трей — нет
        if (lyrics != null)
        {
            var onBar = dock == Side.Taskbar && bar != null;
            // заезжает в стену — гаснет сразу, а не уезжает туда вместе с плеером (формулы те же, что в WantedLeft)
            var area = SystemParameters.WorkArea;
            var go = WantedLeft();
            var toWall = dock == Side.Right ? go == area.Right - Peek : dock == Side.Left && go == area.Left - Width + Peek;
            lyrics.Follow(onBar ? bar! : this, !userHidden && !fullscreen && library == null && !PlayerMenu.IsOpen && (onBar ? bar!.IsVisible : !gone && !tucked && !toWall), onBar ? 1 : Zoom.ScaleX);
        }
        if (dragging) return;

        // В панели задач вместо мини-плеера живёт виджет: прячем его в играх, раз в 1,5 с поправляем место
        if (dock == Side.Taskbar && bar != null)
        {
            SetTucked(false);
            Visibility = Visibility.Hidden;
            bar.Allow(!userHidden && !fullscreen);
            // пока тащат — не трогаем; спрятан — панель задач опрашиваем реже (раз в 5 с, а не 1,5): в игре это лишняя работа,
            // но значки должны быть свежими, когда виджет вернётся
            if (!bar.Dragging && now - placedAt >= TimeSpan.FromSeconds(bar.IsVisible ? 1.5 : 5)) { placedAt = now; bar.Place(); }
            return;
        }

        // Скрывающаяся панель задач места на экране не занимает, и о её возвращении Windows не сообщает — проверяем сами
        if (taskbarLost && now - placedAt >= TimeSpan.FromSeconds(1.5)) { placedAt = now; if (BackToTaskbar()) return; }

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
        Anim.SlideWindow(this, LeftProperty, want, hide ? 300 : 220, accelerate: hide, done: () =>   // покадрово (анимация WPF шла рывками); уезжаем с разгоном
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

        // Сбоку подключили монитор (или туда переехала панель задач) — стены сейчас нет: стоим у края целиком.
        // dock не меняем: отключат монитор — окно само снова спрячется в стену, а мимолётный сбой при смене разрешения не сбросит стену навсегда
        if (!Wall(dock)) return dock == Side.Right ? a.Right - Width : a.Left;

        // В стене: мышь рядом (или открыты плейлисты) — выезжаем, ушла — через полсекунды заезжаем обратно
        if (MouseNear()) mouseNearAt = Clock.Now;
        var peek = library is { Quick: false } || PlayerMenu.IsOpen || Clock.Now - mouseNearAt < TimeSpan.FromMilliseconds(500);   // окно по горячей клавише стоит у мыши, не у плеера
        return dock == Side.Right
            ? (peek ? a.Right - Width : a.Right - Peek)
            : (peek ? a.Left : a.Left - Width + Peek);
    }

    // Стена — только у внешнего края основного экрана: если там другой монитор или боковая панель задач, «спрятанное» окно торчало бы на нём целиком
    static bool Wall(Side s)
    {
        var a = SystemParameters.WorkArea;
        return s == Side.Left
            ? SystemParameters.VirtualScreenLeft > -1 && a.Left < 1
            : SystemParameters.VirtualScreenLeft + SystemParameters.VirtualScreenWidth < SystemParameters.PrimaryScreenWidth + 1
              && a.Right > SystemParameters.PrimaryScreenWidth - 1;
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
    // 2 — растянута на всё окно ×1.8, самое сильное размытие, какое умеет WPF (100 px после масштаба) — «цветное облако», 80%;
    // 3 — как первый, но едва заметный (30%)
    void ShowBackground()
    {
        var style = Settings.Current.MiniBackground;
        // Новая песня, а её обложка ещё не пришла — до 6 с оставляем прошлый фон, чтобы он не пропадал на секунду
        if (style != 0 && Media.Cover == null && Media.HasPlayer && style == shownBgStyle && BgLayer.Visibility == Visibility.Visible
            && Clock.Now - trackAt < TimeSpan.FromSeconds(6)) return;
        if (style == 0 || Media.Cover == null)
        {
            BgLayer.BeginAnimation(OpacityProperty, null);   // фон гас ради новой обложки — отменяем, иначе он вернёт картинку в спрятанный слой
            BgLayer.Visibility = Visibility.Collapsed;
            BgArt.Source = null;
            return;
        }
        // та же обложка и тот же стиль — ничего не делаем (ShowTrack вызывается и на паузу, и на смену времени).
        // Сравниваем с bgCover, а не с BgArt.Source: пока старый фон гаснет, в картинке ещё старая обложка
        if (Media.Cover == bgCover && style == shownBgStyle && BgLayer.Visibility == Visibility.Visible) return;
        shownBgStyle = style;
        var cover = bgCover = Media.Cover;
        var opacity = style switch { 2 => 0.8, 3 => 0.3, _ => 1.0 };

        // Новая обложка проявляется плавно. Важно: анимируем прозрачность всего слоя BgLayer, а не самой картинки внутри.
        // Слой «запечён» (BitmapCache): размытие считается один раз, а прозрачность слоя видеокарта меняет даром.
        // Если анимировать картинку внутри — размытие пересчитывается на каждом кадре, и смена трека тормозит
        void Swap()
        {
            BgArt.Stretch = style == 2 ? System.Windows.Media.Stretch.Fill : System.Windows.Media.Stretch.UniformToFill;
            BgScale.ScaleX = BgScale.ScaleY = style == 2 ? 1.8 : 1.2;
            BgBlur.Radius = style == 2 ? 62 : 50;   // WPF всё равно режет размытие до 100 px (62×1.8 ≥ 100 даже в компактном размере), а запас картинки считает по полному радиусу — 200 раздувал кэш в разы
            BgArt.OpacityMask = style == 1 ? EdgeFade : null;
            BgArt.Opacity = opacity;
            BgArt.Source = cover;
            Anim.To(BgLayer, OpacityProperty, 1, 400);
        }
        // Фон уже на экране — старый сначала быстро гаснет, потом проявляется новый (раньше старый пропадал рывком)
        if (BgLayer.Visibility == Visibility.Visible) Anim.To(BgLayer, OpacityProperty, 0, 150, done: Swap);
        else { BgLayer.Visibility = Visibility.Visible; BgLayer.Opacity = 0; Swap(); }
    }

    // Через 6 с смотрим на фон ещё раз: у новой песни так и нет обложки — убираем фон прошлой
    async Task RecheckBackground()
    {
        await Task.Delay(6100);   // await в UI-потоке — и продолжение в UI-потоке, WPF трогать можно
        ShowBackground();
        ShowAccent();
        bar?.ShowTrack();         // и фон виджета в панели задач: там тот же предел 6 с
    }

    // Цвет кнопок из обложки (если выбран) меняется вместе с фоном: новая обложка ещё не пришла — до 6 с держим прошлый
    void ShowAccent()
    {
        if (Media.Cover != null || !Media.HasPlayer || Clock.Now - trackAt > TimeSpan.FromSeconds(6)) Theme.SetCover(Media.Cover);
    }

    int shownBgStyle;   // какой стиль фона уже на экране
    System.Windows.Media.Imaging.BitmapImage? bgCover;   // какая обложка на фоне (или уже проявляется вместо старой)
    DateTime trackAt;   // когда началась показанная песня — прошлый фон держим не дольше 6 с

    // Маска «края растворяются»: в центре обложка видна целиком, к краям — исчезает
    public static readonly System.Windows.Media.Brush EdgeFade = MakeEdgeFade();   // и у панели с текстом песни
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
                bar.Moved += () =>
                {
                    barLeft = bar.CustomLeft;
                    SavePos();
                    // передвинули сами — значит «где отпустил», как при броске мини-плеера (иначе виджет прыгал бы обратно)
                    if (Settings.Current.TaskbarPosition != 3) Settings.Set("TaskbarPosition", 3);
                };
                bar.PulledOut += PullOutOfTaskbar;
            }
            bar.CustomLeft = barLeft;
            bar.Allow(!userHidden && !fullscreen);   // в игре / спрятан через трей / панель спрятана — не мигаем
            bar.Place();
            bar.ShowTrack();
            // Мини-плеер убираем за экран. Visibility до первого показа не трогаем:
            // иначе Windows его так и не покажет и не запустится чтение «что играет» и значок в трее
            Anim.StopSlide(this, LeftProperty);
            Left = -20000;
            if (IsLoaded) Visibility = Visibility.Hidden;
        }
        else
        {
            bar?.Allow(false);
            if (!gone) Visibility = Visibility.Visible;
            var scale = s.Size switch { 0 => 0.9, 2 => 1.15, _ => 1.0 };
            Zoom.ScaleX = Zoom.ScaleY = scale;
            SeekRow.Visibility = s.ShowSeekbar ? Visibility.Visible : Visibility.Collapsed;
            ProgressTrack.Visibility = s.ShowSeekbar ? Visibility.Collapsed : Visibility.Visible;
            RepeatButton.Visibility = ShuffleButton.Visibility = s.ShowRepeatShuffle ? Visibility.Visible : Visibility.Collapsed;
            Theme.StyleButton(PlayButton, main: true, lit: false);   // стиль кнопок из настроек (повтор/перемешивание красит SetToggle)
            Theme.StyleButton(PrevButton, main: false, lit: false);
            Theme.StyleButton(NextButton, main: false, lit: false);
            Width = 310 * scale;
            Height = (s.ShowSeekbar ? 120 : 102) * scale;
            Top = Math.Clamp(homeTop, a.Top, Math.Max(a.Top, a.Bottom - Height));   // на экране поджимаем, а запомненное место не трогаем
        }
        target = null;   // пересчитать, куда вставать по горизонтали

        // Мышь у стены ловим 20 раз в секунду (выезд должен быть мгновенным), в остальных режимах хватает 10 — вдвое меньше пробуждений.
        // Interval присваиваем, только если он поменялся: сеттер перезапускает таймер, и при перетаскивании ползунка в настройках тики не наступали бы вовсе
        var iv = TimeSpan.FromMilliseconds(dock is Side.Left or Side.Right ? 50 : 100);
        if (timer.Interval != iv) timer.Interval = iv;
    }

    static string Time(TimeSpan t) => $"{(int)t.TotalMinutes}:{t.Seconds:00}";

    // Плеер не умеет перематывать (или нет длины) — клик ничего не делает, ползунок сам вернётся
    void OnSeek(object s, MouseButtonEventArgs e) { if (Media.CanSeek) Media.Seek(SeekSlider.Value * Media.Duration); }
    // Кнопку перекрасит ShowTrack по Media.Changed (горит, пока очередь перемешана — Media.ShuffledByUs)
    void OnShuffle(object s, RoutedEventArgs e) => Media.ToggleShuffle();
    void OnRepeat(object s, RoutedEventArgs e) => Media.CycleRepeat();
    void OnLike(object s, RoutedEventArgs e) => Media.ToggleLike();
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
        PlayerMenu.CloseNow();   // как у виджета: на случай, если меню фокуса не получило
        // Останавливаем выезд/заезд, чтобы окно тащилось с того места, где его видно
        var now = Left;
        Anim.StopSlide(this, LeftProperty);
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

        var barH = Taskbar.Height;
        if (barH > 20 && centerY > SystemParameters.PrimaryScreenHeight - barH)
        {
            // Опустили на панель задач — превращаемся в виджет внутри неё, там, где отпустили
            dock = Side.Taskbar;
            barLeft = Math.Max(0, Left + Width / 2 - BarWindow.FullWidth / 2);   // у левого края не уходим в минус: -1 значит «не задано»
            homeLeft = Math.Clamp(homeLeft, a.Left, a.Right - 310);
            SavePos();
            Settings.Set("TaskbarPosition", 3);   // «где отпустил»; заодно применит режим
            if (Taskbar.Now().Hidden) bar!.Peek();
            return;
        }
        else
        {
            homeTop = Math.Clamp(Top, a.Top, Math.Max(a.Top, a.Bottom - Height));   // отпустили ниже края — запоминаем место, которое видно

            // Отпустили у края экрана — окно «вдавливается» в стену
            const double snap = 8;
            if (Wall(Side.Left) && Left <= a.Left + snap) dock = Side.Left;
            else if (Wall(Side.Right) && Left + Width >= a.Right - snap) dock = Side.Right;
            else { dock = Side.None; homeLeft = Math.Clamp(Left, a.Left, a.Right - 310); }
        }
        ApplySize();
        Left = WantedLeft();
        mouseNearAt = Clock.Now;   // не прячемся мгновенно — даём убрать мышь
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
        Anim.StopSlide(this, LeftProperty);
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
        if (Clock.Now - libraryClosedAt < TimeSpan.FromMilliseconds(400)) return;

        // Плейлисты открываются над тем, что сейчас на экране: виджетом в панели задач или мини-плеером
        OpenLibrary(new LibraryWindow(dock == Side.Taskbar && bar != null ? bar : this));
    }

    // Горячая клавиша: окно открыто — закрываем, закрыто — открываем там, где мышь (она — в середине окна), хоть поверх игры.
    // Нажатие горячей клавиши Windows считает вводом в нашу программу — поэтому окну и можно забрать фокус у игры
    void ToggleQuick()
    {
        if (library is { Leaving: false }) { library.Close(); return; }   // уже сворачивается (кликнули в игру) — открываем новое
        GetCursorPos(out var p);
        // Монитор, где мышь (игра может быть и на втором). Пиксели экрана → единицы WPF
        var screen = System.Windows.Forms.Screen.FromPoint(new System.Drawing.Point(p.X, p.Y)).WorkingArea;
        var toWpf = PresentationSource.FromVisual(this)?.CompositionTarget.TransformFromDevice ?? System.Windows.Media.Matrix.Identity;
        var area = new Rect(toWpf.Transform(new Point(screen.Left, screen.Top)), toWpf.Transform(new Point(screen.Right, screen.Bottom)));
        OpenLibrary(new LibraryWindow(this, toWpf.Transform(new Point(p.X, p.Y)), area));
    }

    void OpenLibrary(LibraryWindow w)
    {
        library = w;
        w.Closed += (_, _) => { if (library == w) library = null; libraryClosedAt = Clock.Now; };   // старое досворачивалось уже при новом — новое не забываем
        w.Show();
        if (w.Quick) w.TakeFocus();   // забираем фокус у игры (см. TakeFocus)
        else w.Activate();
    }

    void LoadPos()
    {
        try
        {
            if (JsonSerializer.Deserialize<WindowPos>(File.ReadAllText(PosFile)) is { } p)
            {
                dock = p.Dock == Side.Taskbar && Taskbar.Height <= 20 ? Side.None : p.Dock;
                taskbarLost = p.Dock == Side.Taskbar && dock == Side.None;   // панели задач сейчас нет (Проводник ещё не запустился) — вернём виджет, когда она появится
                if ((dock is Side.Left or Side.Right) && !Wall(dock)) dock = Side.None;   // справа/слева теперь соседний монитор — стену не восстанавливаем
                // запомненное место не поджимаем: на экран его вписывают WantedLeft и ApplySize
                homeLeft = p.Left;
                homeTop = p.Top;
                barLeft = p.BarLeft < 0 && p.BarLeft != -1 ? 0 : p.BarLeft;   // старые файлы могли запомнить минус у левого края — это «в самом начале», а -1 так и значит «не задано»
            }
        }
        catch { }   // файла ещё нет — стоим в углу по умолчанию
    }

    // Не смогли сохранить позицию (файл занят) — не страшно, SafeWrite не роняет программу
    void SavePos() =>
        Cache.SafeWrite(PosFile, JsonSerializer.Serialize(new WindowPos(dock, homeLeft, homeTop, barLeft)));
}
