using System.Collections.ObjectModel;
using System.Runtime.InteropServices;
using System.Text.RegularExpressions;
using System.Windows;
using System.Windows.Input;

namespace TuneDock;

// Плейлист из аккаунта YouTube Music или Spotify. Spotify — id плейлиста там (у YouTube Music null),
// Snapshot — номер версии: не поменялся — песни заново не загружаем
public record Playlist(string Name, string Url, string? Spotify = null, string? Snapshot = null)
{
    [System.Text.Json.Serialization.JsonIgnore] public string Glyph => Spotify == TuneDock.Spotify.Liked ? "\uEB51" : "\uE8D6";   // ♥ у «Любимых треков», нота у остальных
}

public partial class LibraryWindow : Window
{
    readonly ObservableCollection<Playlist> playlists = new();
    readonly ObservableCollection<Playlist> spotifyLists = new();   // отдельно: по playlists решаем, вошли ли в YouTube Music
    readonly bool spotify = Settings.Current.SpotifyPlayer;   // какой сервис показываем; сменят в настройках — окно закроется
    bool closed, signingIn, closingAnimated, shown;
    bool warming;   // сейчас запускается встроенный плеер — потерю фокуса не считаем «кликом мимо»
    readonly Window anchor;   // мини-плеер или виджет в панели задач, рядом с которым стоим
    double AnchorTop => anchor is BarWindow bar ? bar.ShownTop : anchor.Top;
    // Окно по горячей клавише: стоит не у плеера, а там, где мышь (она — в середине окна), на её мониторе
    readonly Point? at;
    readonly Rect area;
    readonly IntPtr before;   // активное окно до нас (игра) — при закрытии клавишей возвращаем ему фокус
    // Игра «на весь экран» по-настоящему (так у osu!) от потери фокуса сама сворачивается — то есть из-за нас.
    // Запоминаем, была ли она на экране, — чтобы потом вернуть
    readonly bool gameUp;
    DateTime? focusedAt;   // когда забрали фокус у игры
    bool clickedAway;      // закрылись от клика основной кнопкой мимо (а не от Win+D, Alt+Tab, правого клика)
    bool keysFromHotkey;   // Alt / Win ещё зажаты от горячей клавиши (Alt + ~) — пока их не отпустили, это не «уход»
    public static bool Returning;   // ждём, вернуть ли игру после клика мимо, — мини-плеер пока не вылезает на рабочий стол
    public static IntPtr QuickHandle;   // открытое окно у мыши (его видит Fullscreen.cs), 0 — нет

    public bool Quick => at != null;
    public bool Leaving => closingAnimated;   // уже сворачивается — горячая клавиша откроет новое окно, а не «закроет» это ещё раз

    [DllImport("user32.dll")] static extern IntPtr GetForegroundWindow();
    [DllImport("user32.dll")] static extern bool SetForegroundWindow(IntPtr hwnd);
    [DllImport("user32.dll")] static extern bool IsIconic(IntPtr hwnd);
    [DllImport("user32.dll")] static extern bool ShowWindowAsync(IntPtr hwnd, int cmd);
    [DllImport("user32.dll")] static extern uint GetWindowThreadProcessId(IntPtr hwnd, out int pid);
    [DllImport("user32.dll")] static extern short GetAsyncKeyState(int key);
    [DllImport("user32.dll")] static extern uint SendInput(uint count, ref Input input, int size);
    struct Input { public uint Type; public MouseInput Mouse; }   // INPUT: Type = 0 — мышь (поле Mouse на x64 стоит с 8-го байта: в нём есть указатель)
    struct MouseInput { public int Dx, Dy; public uint Data, Flags, Time; public IntPtr Extra; }

    public LibraryWindow(Window mini, Point? at = null, Rect area = default)
    {
        InitializeComponent();
        PlaylistList.ItemsSource = playlists;
        SpotifyList.ItemsSource = spotifyLists;
        (spotify ? YtmPart : SpotifyPart).Visibility = Visibility.Collapsed;
        if (spotify) AccountButton.Visibility = Visibility.Collapsed;   // вход в Spotify — в его окне и в настройках
        OpenButton.SetResourceReference(ToolTipProperty, spotify ? "L.OpenSpotify" : "L.OpenYTM");
        SearchBox.SetResourceReference(TagProperty, spotify ? "L.SearchSpotify" : "L.SearchHint");

        // Рядом с плеером, по правому краю. Высота окна — по содержимому (без пустого места),
        // поэтому до первого показа прячем его за экран, а потом ставим над плеером
        anchor = mini;
        this.at = at;
        var a = at != null ? area : SystemParameters.WorkArea;
        this.area = a;
        MaxHeight = Math.Min(MaxHeight, a.Height - 24);   // с отступами 12 сверху и снизу (см. TargetTop) не залезаем на панель задач и виджет
        Left = at is Point mouse
            ? Math.Max(a.Left + 12, Math.Min(mouse.X - Width / 2, a.Right - Width - 12))
            : Math.Clamp(mini.Left + mini.Width - Width, a.Left + 12, a.Right - Width - 12);
        Top = -10000;
        if (at != null)
        {
            before = GetForegroundWindow();
            GetWindowThreadProcessId(before, out var pid);
            if (pid == Environment.ProcessId) before = IntPtr.Zero;   // было наше окно (настройки) — фокус вернёт сама Windows
            gameUp = before != IntPtr.Zero && !IsIconic(before);
            keysFromHotkey = Modifiers();
            var mine = IntPtr.Zero;   // после закрытия у окна уже нет номера — запоминаем его заранее
            SourceInitialized += (_, _) => QuickHandle = mine = new System.Windows.Interop.WindowInteropHelper(this).Handle;
            Closed += (_, _) => { if (QuickHandle == mine) QuickHandle = IntPtr.Zero; };   // новое окно у мыши могли открыть, пока это сворачивалось
            NowRow.Visibility = Visibility.Visible;   // в игре мини-плеер и виджет спрятаны — песню переключаем отсюда
            ShowNow();
        }

        // Появление: окно чуть снизу въезжает на место, содержимое проявляется
        Body.Opacity = 0;
        ContentRendered += (_, _) =>
        {
            if (closingAnimated) return;   // окно уже закрывается — не перебиваем анимацию закрытия, иначе Close не вызовется
            var top = TargetTop();
            Top = top + 20;
            Anim.SlideWindow(this, TopProperty, top, 220);   // покадрово: анимация WPF двигала окно рывками
            Anim.To(Body, OpacityProperty, 1, 200);
            shown = true;
        };
        // Содержимое изменилось (открыли песни, вернулись назад) — окно выросло/уменьшилось, держим его у плеера
        SizeChanged += (_, _) =>
        {
            if (!shown || closingAnimated) return;
            Anim.StopSlide(this, TopProperty);
            // Окно по горячей клавише растёт вниз от того же верха (иначе строка, по которой кликнули, уезжала бы), лишь бы влезло
            Top = Quick ? Math.Max(area.Top + 12, Math.Min(Top, area.Bottom - ActualHeight - 12)) : TargetTop();
        };

        SourceInitialized += (_, _) => Glass.Apply(this);
        // Пока смотрите плейлисты, в фоне запускаем встроенный плеер — к клику по песне он уже готов.
        // С низким приоритетом: сначала окно плавно откроется, потом уже плеер
        Loaded += (_, _) =>
        {
            // Встроенным плеером ни разу не пользовались (нет его профиля) — WebView2 не трогаем: он живёт до выхода из программы
            // (сотни МБ), а тому, кто слушает в браузере или в приложении, не нужен. Войдут — плеер запустит кнопка входа.
            // Профиль есть, а плейлистов в памяти нет (кэш стёрли после ошибки 401/403, файл не записался) — запускаем как раньше:
            // вход в профиле, скорее всего, жив, и список вернётся сам
            if (spotify && SpotifyWindow.IsRunning) return;
            if (playlists.Count == 0 && !PlayerWindow.IsRunning
                && !System.IO.Directory.Exists(spotify ? SpotifyWindow.Folder : System.IO.Path.Combine(YouTube.Folder, "webview")))
            { StatusText.Text = spotify ? Loc.T("SignInSpotifyHint") : Loc.T("SignInYTMHint") + ". " + Loc.T("ChooseSpotifyHint"); return; }
            Dispatcher.BeginInvoke(System.Windows.Threading.DispatcherPriority.ApplicationIdle, new Action(() =>
            {
                // Создание окна плеера на миг забирает фокус у этого окна — а без фокуса оно закрывается.
                // Поэтому на время запуска плеера не закрываемся и потом возвращаем себе фокус
                warming = true;
                if (spotify) SpotifyWindow.Warm(); else PlayerWindow.Warm();
                Dispatcher.BeginInvoke(System.Windows.Threading.DispatcherPriority.ApplicationIdle, new Action(() =>
                {
                    warming = false;
                    if (closed) return;
                    // Пока плеер запускался, кликнули мимо (например, в игру) — фокус нам уже не вернуть: закрываемся, как при клике мимо.
                    // Если же фокус ушёл, потому что игра свернулась из-за нас, — забираем его (см. Deactivated)
                    if (!Activate() && !(!UserLeaving() && GameJustMinimized() && TakeFocus())) { Close(); return; }
                    if (!spotify) _ = LoadPlaylists();   // плейлисты берём из YouTube Music во встроенном плеере — он уже запущен
                }));
            }));
        };
        // Клавиши: Esc — закрыть; пробел — пауза, ← → — песня назад / вперёд, ↑ ↓ — громкость музыки.
        // Так в игре песню меняют, не целясь мышью: Alt + ~, →, Alt + ~. В поиске клавиши печатают как обычно
        KeyDown += (_, e) =>
        {
            if (e.Key == Key.Escape) { Close(); return; }
            if (SearchBox.IsKeyboardFocused || Keyboard.Modifiers != ModifierKeys.None) return;
            switch (e.Key)
            {
                case Key.Space: Media.PlayPause(); break;
                case Key.Left: Media.Previous(); break;
                case Key.Right: Media.Next(); break;
                case Key.Up or Key.Down: Nudge(MusicRow.IsEnabled ? MusicSlider : VolumeSlider, e.Key == Key.Up ? 2 : -2); break;
                default: return;
            }
            e.Handled = true;   // иначе стрелки увели бы фокус в поиск
        };
        // Колесо над ползунками и над «что играет» — громкость, 2% на щелчок, как над мини-плеером
        VolumeSlider.MouseWheel += (_, e) => { Nudge(VolumeSlider, e.Delta / 60.0); e.Handled = true; };
        MusicRow.MouseWheel += (_, e) => { Nudge(MusicSlider, e.Delta / 60.0); e.Handled = true; };
        NowRow.MouseWheel += (_, e) => { Nudge(MusicRow.IsEnabled ? MusicSlider : VolumeSlider, e.Delta / 60.0); e.Handled = true; };

        // Клик в любое другое место — окно закрывается (кроме момента входа в YouTube Music)
        Closed += (_, _) => closed = true;
        Deactivated += (_, _) =>
        {
            if (signingIn || warming) return;
            var leaving = UserLeaving();   // смотрим сразу, пока кнопка или клавиша ещё нажата
            var primary = Held(PrimaryButton);
            Dispatcher.BeginInvoke(() =>
            {
                if (closed || warming) return;
                // Игра свернулась, и Windows отдала фокус окну под ней, а не нам, — мы не уходили: забираем фокус обратно
                if (!leaving && GameJustMinimized() && TakeFocus()) return;
                clickedAway = primary;
                Close();
            });
        };
        // Вернулись в окно (например, после входа в YouTube Music) — авто-закрытие снова работает, плейлисты обновляем
        Activated += (_, _) =>
        {
            if (!signingIn) return;
            signingIn = false;
            Topmost = true;
            _ = LoadPlaylists();
        };

        // Громкость обновляем два раза в секунду (её могли поменять кнопками на клавиатуре)
        var timer = new System.Windows.Threading.DispatcherTimer { Interval = TimeSpan.FromMilliseconds(500) };
        timer.Tick += (_, _) => Tick();
        timer.Start();
        Closed += (_, _) => timer.Stop();

        // Сменилась песня — переносим подсветку в списке песен (и обновляем «что играет» в окне по горячей клавише)
        Action mark = () => Dispatcher.BeginInvoke(() => { MarkNow(); if (Quick) ShowNow(); });
        Media.Changed += mark;
        Closed += (_, _) => Media.Changed -= mark;
        Tick();

        // Сервис сменили в настройках, а это окно ещё открыто (вход в YouTube Music, не до конца свернулось) — оно про прежний сервис
        Action service = () => { if (Settings.Current.SpotifyPlayer != spotify) Close(); };
        Settings.Changed += service;
        Closed += (_, _) => Settings.Changed -= service;
        if (!spotify) { ShowCached(); return; }

        // Плейлисты Spotify — если его подключили в настройках (подключить и отключить могут и при открытом окне)
        Action lists = () => Dispatcher.BeginInvoke(() => { if (!closed) _ = LoadSpotify(); });
        Spotify.Changed += lists;
        Closed += (_, _) => Spotify.Changed -= lists;
        _ = LoadSpotify();
    }

    // Уже входили в YouTube Music раньше: сразу показываем плейлисты из памяти, а свежие подтягиваем в фоне (после запуска плеера, см. Loaded)
    void ShowCached()
    {
        var cached = Cache.Playlists();
        // «Понравившаяся музыка» в памяти могла остаться на старом языке — берём текущий
        if (cached != null) foreach (var p in cached) playlists.Add(p.Url.EndsWith("list=LM") ? p with { Name = Loc.T("LikedMusic") } : p);
        ShowAccountButton();   // после плейлистов из памяти — по ним подсказка знает, что уже входили
    }

    // Закрытие: содержимое гаснет, а окно «сворачивается» к плееру (стекло окна прозрачным не делается — раньше
    // пустая плитка доезжала вниз и пропадала рывком), потом закрываемся по-настоящему
    bool collapsed;   // сворачивание закончилось — теперь закрываемся по-настоящему

    protected override void OnClosing(System.ComponentModel.CancelEventArgs e)
    {
        if (collapsed || PlayerWindow.Quitting) return;
        e.Cancel = true;   // и второе закрытие (Esc, клик мимо) посреди сворачивания ждёт его конца, а не обрывает
        if (closingAnimated) return;
        closingAnimated = true;
        GiveBackFocus();
        Anim.StopSlide(this, TopProperty);   // ещё въезжали — останавливаемся там, где окно видно
        Anim.To(Body, OpacityProperty, 0, 120);
        // Закрываем уже после OnClosing (при выключенных анимациях done вызывается сразу, а Close внутри OnClosing
        // роняет WPF) и только один раз (окно могли уже закрыть, пока шла анимация).
        // Окно над плеером — сворачиваемся вниз, к нему; под плеером (и окно по горячей клавише) — вверх
        Anim.CollapseWindow(this, Body, keepBottom: !Quick && Top < AnchorTop, 200,
            done: () => Dispatcher.BeginInvoke(() => { collapsed = true; if (!closed) Close(); }));
    }

    // Окно по горячей клавише закрыли клавишей, Esc или крестиком — сразу возвращаем фокус игре.
    // Кликнули мимо — фокус уже там, куда кликнули, не трогаем. Кроме одного случая: игра из-за нас свернулась,
    // а кликнули (основной кнопкой) по рабочему столу на её мониторе — там, где она была: возвращаем игру.
    // Панель задач («Пуск», кнопки программ) и правый клик (меню рабочего стола) не трогаем
    void GiveBackFocus()
    {
        if (before == IntPtr.Zero) return;
        if (GetForegroundWindow() == new System.Windows.Interop.WindowInteropHelper(this).Handle) { BringGameBack(); return; }
        if (!clickedAway || !gameUp || !IsIconic(before) || !Fullscreen.IsDesktop(GetForegroundWindow())
            || !System.Windows.Forms.Screen.FromHandle(before).Equals(System.Windows.Forms.Screen.FromPoint(System.Windows.Forms.Cursor.Position))) return;
        // Решаем, когда кнопку отпустили и за время двойного клика не нажали снова: двойной клик по значку,
        // рамка выделения или перетаскивание значка — это работа на рабочем столе. Держат дольше 2 с — тоже не трогаем
        var timer = new System.Windows.Threading.DispatcherTimer { Interval = TimeSpan.FromMilliseconds(50) };
        int held = 0, free = 0, wait = System.Windows.Forms.SystemInformation.DoubleClickTime / 50;
        var start = System.Windows.Forms.Cursor.Position;
        var drag = System.Windows.Forms.SystemInformation.DragSize;   // на сколько пикселей сдвинуть с нажатой кнопкой — уже «тянут»
        void Stop() { timer.Stop(); Returning = false; }
        timer.Tick += (_, _) =>
        {
            if (Held(PrimaryButton))
            {
                var p = System.Windows.Forms.Cursor.Position;
                if (free > 0 || ++held >= 40 || Math.Abs(p.X - start.X) > drag.Width || Math.Abs(p.Y - start.Y) > drag.Height) Stop();
                return;
            }
            if (++free < wait) return;
            Stop();
            if (IsIconic(before) && Fullscreen.IsDesktop(GetForegroundWindow())) BringGameBack();
        };
        Returning = true;
        timer.Start();
    }

    void BringGameBack()
    {
        ClaimInput();   // после клика мимо фокус уже не наш — без этого Windows не дала бы передать его игре
        // SW_RESTORE без ожидания: обычный ShowWindow ждёт, пока игра развернётся (а она ещё меняет режим экрана),
        // и если игра зависла, вместе с ней завис бы и TuneDock — мини-плеер, виджет, значок в трее
        if (IsIconic(before)) ShowWindowAsync(before, 9);
        SetForegroundWindow(before);
    }

    // Фокус ушёл не потому, что ушли сами, а потому что игра только что свернулась из-за нас и Windows отдала его окну
    // под ней (так бывает с играми «поверх всех окон»). Игра сворачивается вскоре после того, как мы забрали фокус
    // (до 3 с: перед этим она может ещё вернуть экрану обычное разрешение)
    bool GameJustMinimized() => gameUp && IsIconic(before) && focusedAt is { } t && Clock.Now - t < TimeSpan.FromSeconds(3);

    // Ушли сами: кликнули мимо (кнопка мыши в этот миг ещё нажата) или переключаются клавишами (Alt+Tab, Win).
    // Alt / Win, зажатые ещё от горячей клавиши, не в счёт: окно открылось, пока их держат
    bool UserLeaving()
    {
        var keys = Modifiers();
        if (!keys) keysFromHotkey = false;
        return Held(1) || Held(2) || Held(4) || Held(0x09) || (keys && !keysFromHotkey);   // кнопки мыши; Tab (Alt+Tab, пока Alt держат от горячей клавиши)
    }

    static bool Modifiers() => Held(0x12) || Held(0x5B) || Held(0x5C);   // Alt; левый и правый Win

    static int PrimaryButton => SystemParameters.SwapButtons ? 2 : 1;   // основная кнопка мыши (у левши — правая)
    static bool Held(int key) => GetAsyncKeyState(key) < 0;   // нажата — старший бит

    // Забрать фокус Windows разрешает только программе, которая получила последнее нажатие или движение мыши.
    // По горячей клавише это мы, но по боковой кнопке мыши — нет, а шевельнули мышь, пока окно создавалось, — тем более.
    // Пустое событие мыши (без движения и кнопок, ни игра, ни браузер его не замечают) делает «последний ввод» нашим
    // (так делает и PowerToys). Иначе окно не стало бы активным и тут же закрылось бы
    static void ClaimInput() { var empty = new Input(); SendInput(1, ref empty, Marshal.SizeOf<Input>()); }

    public bool TakeFocus() { ClaimInput(); focusedAt ??= Clock.Now; return Activate(); }

    // Что играет — только в окне по горячей клавише
    void ShowNow()
    {
        NowTitle.Text = Media.Title;
        NowArtist.Text = Media.Artist;
        NowCover.Source = Media.Cover;
        NowPlay.Content = Media.IsPlaying ? "" : "";   // пауза / play
        NowPlay.ToolTip = Loc.T(Media.IsPlaying ? "Pause" : "Play");
        Theme.StyleButton(NowPlay, main: true, lit: false);   // вид кнопок — как в мини-плеере
        Theme.StyleButton(NowPrev, main: false, lit: false);
        Theme.StyleButton(NowNext, main: false, lit: false);
        Theme.StyleButton(NowLike, main: false, lit: false);   // кружок, как у соседних кнопок (цвет сердечка ставит ShowLike — после)
        MiniWindow.ShowLike(NowLike);
    }

    void OnLike(object s, RoutedEventArgs e) => Media.ToggleLike();
    void OnPrev(object s, RoutedEventArgs e) => Media.Previous();
    void OnPlay(object s, RoutedEventArgs e) => Media.PlayPause();
    void OnNext(object s, RoutedEventArgs e) => Media.Next();

    bool quietRows;   // список уже был на экране — при обновлении строки не появляются заново

    // Строки плейлистов появляются по очереди, сверху вниз
    void OnRowLoaded(object s, RoutedEventArgs e)
    {
        if (quietRows) return;
        var row = (FrameworkElement)s;
        var p = (Playlist)row.DataContext;
        var i = p.Spotify == null ? playlists.IndexOf(p) : playlists.Count + spotifyLists.IndexOf(p);
        Anim.Appear(row, 6, 220, 80 + Math.Min(i, 12) * 35);
    }

    void ShowAccountButton() =>   // после запуска вход ещё не проверяли — плейлисты из памяти значат, что входили
        AccountButton.ToolTip = YouTube.IsSignedIn || playlists.Count > 0 ? Loc.T("RefreshPlaylists") : Loc.T("SignInYTM");

    // Вошли — значок просто обновляет список. Не вошли — открываем YouTube Music, чтобы войти.
    // Выйти можно только через меню в трее
    async void OnAccount(object s, RoutedEventArgs e)
    {
        if (YouTube.IsSignedIn || playlists.Count > 0) { await LoadPlaylists(); return; }
        try
        {
            warming = true;   // запуск плеера на миг забирает фокус — не закрываемся (как в Loaded)
            try { await PlayerWindow.Ready(); } finally { warming = false; }
            signingIn = true;    // пока входят, окно не закрывается; вернутся в него — обновим плейлисты
            Topmost = false;     // окно YouTube Music не должно прятаться под нами
            StatusText.Text = Loc.T("SignInHint");
            PlayerWindow.Open();
        }
        catch (Exception ex) { Activate(); StatusText.Text = Loc.T("Failed") + ex.Message; }   // нет WebView2; фокус могли забрать — возвращаем, иначе клик мимо окно не закроет
    }

    bool loading;

    async Task LoadPlaylists()
    {
        if (loading) return;   // уже грузим — второй раз параллельно не надо
        loading = true;
        if (playlists.Count == 0) StatusText.Text = Loc.T("Loading");   // в памяти пусто — покажем, что грузим
        try
        {
            var mine = await YouTube.LoadMyPlaylists();
            // Список не поменялся — ничего не трогаем, чтобы строки не мигали
            if (!playlists.SequenceEqual(mine))
            {
                quietRows = playlists.Count > 0;   // строки уже показаны (из памяти) — меняем их без анимации
                playlists.Clear();
                foreach (var p in mine) playlists.Add(p);
            }
            if (YouTube.IsSignedIn) Cache.SavePlaylists(mine);   // пока грузили, могли выйти из аккаунта — тогда не сохраняем
            StatusText.Text = "";
            _ = Prefetch(playlists.ToList());
        }
        catch (NotSignedInException)
        {
            // не вошли (или вышли) — плейлисты прошлого входа не показываем
            playlists.Clear();
            Cache.Clear();
            StatusText.Text = Loc.T("SignInYTMHint");
        }
        catch (Exception ex)
        {
            StatusText.Text = Loc.T("Failed") + YouTube.Why(ex);
        }
        finally { loading = false; }
        ShowAccountButton();
    }

    // Плейлисты Spotify: уже загруженные показываем сразу, свежие подтягиваем в фоне. Не подключён — рядом с логотипом
    // предлагаем подключить; играть и искать можно и без этого
    async Task LoadSpotify()
    {
        SpotifyStatus.Cursor = Spotify.Connected ? null : Cursors.Hand;   // клик откроет настройки
        if (!Spotify.Connected) { spotifyLists.Clear(); SpotifyStatus.Text = Loc.T(Spotify.Expired ? "SpotifyExpired" : "SpotifyNotConnected"); return; }
        Show(Spotify.Loaded);
        SpotifyStatus.Text = spotifyLists.Count == 0 ? Loc.T("Loading") : "";
        try
        {
            var fresh = await Task.Run(Spotify.Playlists);
            if (!closed && Spotify.Connected) { Show(fresh); SpotifyStatus.Text = ""; }
        }
        catch (Exception ex) { SpotifyStatus.Text = Spotify.Why(ex); }

        void Show(List<Playlist>? list)
        {
            if (list == null || spotifyLists.Skip(1).SequenceEqual(list.Skip(1)) && spotifyLists.Count > 0) return;   // не поменялось (первые — «Любимые треки») — строки не мигают
            if (spotifyLists.Count > 0) quietRows = true;
            spotifyLists.Clear();
            foreach (var p in list) spotifyLists.Add(p.Spotify == Spotify.Liked ? p with { Name = Loc.T("LikedSongs") } : p);   // язык могли сменить
        }
    }

    // Заранее загружаем песни плейлистов, которых ещё нет в памяти — тогда и первый клик мгновенный
    static bool prefetching;
    static async Task Prefetch(List<Playlist> list)
    {
        if (prefetching) return;
        prefetching = true;
        try
        {
            foreach (var p in list)
            {
                if (!YouTube.IsSignedIn) break;   // вышли из аккаунта — дальше в фоне не грузим
                var id = ListId(p);
                if (Cache.Has(id)) continue;   // уже есть — сам файл не читаем, только проверяем
                try
                {
                    var tracks = await YouTube.LoadTracks(id);
                    if (YouTube.IsSignedIn) Cache.SaveTracks(id, tracks);   // пока грузили, могли выйти — чужие песни не сохраняем
                }
                catch { }   // не вышло — загрузим, когда откроют
            }
        }
        finally { prefetching = false; }   // что бы ни случилось, в следующий раз загрузка снова сработает
    }

    bool updatingVolume;

    void Tick()
    {
        if (!Modifiers()) keysFromHotkey = false;   // Alt / Win от горячей клавиши отпустили — дальше они снова значат «уходим»
        // Вход бросили: YouTube Music закрыли, пока были в другом окне, — фокус к нам уже не вернётся.
        // Закрываемся как при клике мимо, иначе окно висит за другими, а мини-плеер не заезжает в стену
        if (signingIn && !IsActive && !PlayerWindow.Shown) { Close(); return; }
        // Читаем громкость одним запросом: каждое чтение — запрос к звуковой службе Windows
        var (level, muted) = Volume.Read();
        // Пока пользователь тянет ползунок, не дёргаем его
        if (!VolumeSlider.IsMouseCaptureWithin)
        {
            updatingVolume = true;
            VolumeSlider.Value = Math.Round(level * 100);
            updatingVolume = false;
        }
        MuteButton.ToolTip = Loc.T(muted ? "Unmute" : "Mute");   // подсказка говорит, что сделает клик
        TickMusic();
        MuteButton.Content = muted || level == 0 ? "" : "";
    }

    void OnMute(object s, RoutedEventArgs e) => Volume.ToggleMute();

    static void Nudge(System.Windows.Controls.Slider s, double by) => s.Value = Math.Clamp(s.Value + by, 0, 100);   // громкость поменяет ValueChanged

    void OnVolume(object s, RoutedPropertyChangedEventArgs<double> e)
    {
        if (updatingVolume || !IsLoaded) return;
        Volume.SetLevel((float)(e.NewValue / 100));   // громкость и «включить звук» одним запросом
    }

    // Громкость только музыки (звук играющей программы, как в микшере громкости Windows)
    void TickMusic()
    {
        var music = Volume.ReadMusic();
        MusicRow.IsEnabled = music != null;
        MusicRow.Opacity = music != null ? 1 : 0.4;
        if (music is not var (level, muted)) { MusicMuteButton.ToolTip = Loc.T("MusicVolumeNone"); return; }
        if (!MusicSlider.IsMouseCaptureWithin)
        {
            updatingVolume = true;
            MusicSlider.Value = Math.Round(level * 100);
            updatingVolume = false;
        }
        MusicMuteButton.Content = muted || level == 0 ? "" : "";   // перечёркнутый динамик / нота
        MusicMuteButton.ToolTip = Loc.T("MusicVolume") + " — " + Loc.T(muted ? "Unmute" : "Mute");
    }

    void OnMusicMute(object s, RoutedEventArgs e) { Volume.ToggleMusicMute(); TickMusic(); }

    void OnMusicVolume(object s, RoutedPropertyChangedEventArgs<double> e)
    {
        if (updatingVolume || !IsLoaded) return;
        Volume.SetMusic((float)(e.NewValue / 100));
    }

    void OnClose(object s, RoutedEventArgs e) => Close();
    void OnDrag(object s, MouseButtonEventArgs e) => DragMove();

    async void OnSearch(object s, KeyEventArgs e)
    {
        if (e.Key != Key.Enter || SearchBox.Text.Trim() == "") return;
        var text = Uri.EscapeDataString(SearchBox.Text.Trim());
        SearchBox.Text = "";
        try
        {
            if (spotify)
            {
                if (!await StartSpotify()) return;
                await SpotifyWindow.Play("https://open.spotify.com/search/" + text);
                OpenSpotify();
                return;
            }
            await StartPlayer();
            await PlayerWindow.Play("https://music.youtube.com/search?q=" + text);
            PlayerWindow.Open();   // результаты поиска надо увидеть, поэтому показываем YouTube Music
        }
        catch (Exception ex) { StatusText.Text = Loc.T("Failed") + ex.Message; }   // нет WebView2 — пишем ошибку, а не показываем пустое окно
    }

    // Над плеером, а если сверху нет места — под ним; окно по горячей клавише — серединой на мышь. Не вылезая за экран
    double TargetTop()
    {
        var a = Quick ? area : SystemParameters.WorkArea;
        var h = ActualHeight;
        var top = at is Point p ? p.Y - h / 2 : AnchorTop - h - 12;
        if (!Quick && top < a.Top + 12) top = AnchorTop + anchor.ActualHeight + 12;
        return Math.Max(a.Top + 12, Math.Min(top, a.Bottom - h - 12));   // если окно выше экрана — прижимаем к верху (Clamp тут упал бы)
    }

    Playlist? opened;            // плейлист, чьи песни сейчас на экране
    string openedId = "";

    static string ListId(Playlist p) => Regex.Match(p.Url ?? "", @"[?&]list=([\w-]+)").Groups[1].Value;

    // Клик по плейлисту — открываем список его песен (экран 2)
    async void OnPlaylistClick(object s, MouseButtonEventArgs e)
    {
        var p = (Playlist)((FrameworkElement)s).DataContext;
        if (p.Spotify != null) { await OpenSpotifyList(p); return; }
        opened = p;
        openedId = ListId(p);
        TracksTitle.Text = p.Name;
        TrackList.ItemsSource = null;

        // Есть в памяти — показываем сразу, без ожидания
        var cached = Cache.Tracks(openedId);
        if (cached != null) ShowTracks(cached);
        ShowScreen(tracks: true);

        if (cached == null) TracksStatus.Text = Loc.T("LoadingSongs");

        // В фоне сверяемся с YouTube: если в плейлисте что-то поменялось — тихо обновляем список
        try
        {
            var fresh = await YouTube.LoadTracks(openedId);
            if (YouTube.IsSignedIn) Cache.SaveTracks(ListId(p), fresh);   // пока грузили, могли выйти из аккаунта — тогда не сохраняем
            if (opened != p) return;   // пока грузили, вернулись назад или открыли другой
            if (cached == null || !Cache.Same(cached, fresh)) ShowTracks(fresh);
        }
        catch (NotSignedInException)
        {
            ShowAccountButton();
            if (opened == p && cached == null) TracksStatus.Text = Loc.T("SignInToSeeSongs");
        }
        catch (Exception ex)
        {
            // пока грузили, могли открыть другой плейлист — его статус не трогаем
            if (opened == p && cached == null) TracksStatus.Text = Loc.T("LoadFailed") + YouTube.Why(ex);
        }
    }

    // То же для плейлиста Spotify: сначала из памяти или первая страница, потом весь список
    async Task OpenSpotifyList(Playlist p)
    {
        opened = p;
        TracksTitle.Text = p.Name;
        TrackList.ItemsSource = null;
        var had = Spotify.LoadedTracks(p);
        if (had != null) ShowTracks(had);
        else TracksStatus.Text = Loc.T("LoadingSongs");
        ShowScreen(tracks: true);
        try
        {
            var all = await Task.Run(() => Spotify.Tracks(p, first => Dispatcher.BeginInvoke(() =>
            {
                if (opened == p && TrackList.ItemsSource == null) { ShowTracks(first); TracksStatus.Text = Loc.T("LoadingSongs"); }
            })));
            if (opened == p && (had == null || !Cache.Same(had, all))) ShowTracks(all);
        }
        catch (Exception ex) { if (opened == p && had == null) TracksStatus.Text = Spotify.Why(ex); }
    }

    bool animateRows;   // анимируем появление строк только при первом показе списка

    void ShowTracks(List<Track> tracks)
    {
        animateRows = TrackList.ItemsSource == null;   // первый показ — строки появляются по очереди; тихое обновление из сети — без анимации
        TrackList.ItemsSource = tracks;
        TracksStatus.Text = tracks.Count == 0 ? Loc.T("EmptyPlaylist") : Loc.Songs(tracks.Count);
        MarkNow();
    }

    // Переключение экранов: плейлисты <-> песни (новый экран плавно выезжает)
    void ShowScreen(bool tracks)
    {
        SpotifyMark.Visibility = opened?.Spotify != null ? Visibility.Visible : Visibility.Collapsed;   // песни из Spotify — с его логотипом
        PlaylistsView.Visibility = tracks ? Visibility.Collapsed : Visibility.Visible;
        TracksView.Visibility = tracks ? Visibility.Visible : Visibility.Collapsed;
        var shown = tracks ? (FrameworkElement)TracksView : PlaylistsView;
        shown.Opacity = 0;
        Anim.Shift(shown).X = tracks ? 24 : -24;
        Anim.To(shown, OpacityProperty, 1, 200);
        Anim.To(Anim.Shift(shown), System.Windows.Media.TranslateTransform.XProperty, 0, 220);
    }

    void OnBack(object s, RoutedEventArgs e)
    {
        opened = null;
        ShowScreen(tracks: false);
    }

    // «Играть всё» — весь плейлист с начала
    async void OnPlayAll(object s, RoutedEventArgs e)
    {
        if (opened == null) return;
        if (opened.Spotify != null) { await PlaySpotify(Spotify.PlayAll(opened)); return; }
        try
        {
            await PlayerWindow.Play("https://music.youtube.com/watch?list=" + openedId);
            await HintIfNotSignedIn();
        }
        catch (Exception ex) { TracksStatus.Text = Loc.T("Failed") + ex.Message; }   // нет WebView2 или он не запустился — не роняем программу
    }

    // Клик по песне — играем её, а дальше идёт остальной плейлист
    async void OnTrackClick(object s, MouseButtonEventArgs e)
    {
        var t = (Track)((FrameworkElement)s).DataContext;
        if (opened?.Spotify != null) { await PlaySpotify(Spotify.Play(t)); return; }
        try
        {
            await PlayerWindow.Play($"https://music.youtube.com/watch?v={t.VideoId}&list={openedId}");
            await HintIfNotSignedIn();
        }
        catch (Exception ex) { TracksStatus.Text = Loc.T("Failed") + ex.Message; }   // нет WebView2 или он не запустился — не роняем программу
    }

    // Песню Spotify играет встроенный Spotify (окно не показываем)
    async Task PlaySpotify(string url)
    {
        try
        {
            if (await StartSpotify() && !await SpotifyWindow.Play(url)) OpenSpotify();   // там ещё не вошли — пусть войдут
        }
        catch (Exception ex) { TracksStatus.Text = Loc.T("Failed") + ex.Message; }
    }

    // Окно YouTube Music не открываем — музыка играет в фоне. Не вошли там в аккаунт — только подсказка
    async Task HintIfNotSignedIn()
    {
        if (!await PlayerWindow.IsSignedIn())
            TracksStatus.Text = Loc.T("NotSignedYTM");
    }

    // Подсвечиваем песню, которая играет сейчас
    void MarkNow()
    {
        if (TrackList.ItemsSource is not List<Track> tracks) return;
        // читаем один раз (Media меняет название из фонового потока); без подстановок, иначе песня «Untitled» не подсветится
        var title = Media.RawTitle;
        // сначала точное совпадение; «содержит» — только если точного нет (иначе горели «Stay» и «Stay With Me» сразу)
        var exact = tracks.Any(t => string.Equals(t.Title, title, StringComparison.OrdinalIgnoreCase));
        bool ByTitle(Track t) => title != "" && (exact
            ? string.Equals(t.Title, title, StringComparison.OrdinalIgnoreCase)
            : title.Length > 3 && t.Title.Contains(title, StringComparison.OrdinalIgnoreCase));
        // Одинаковое название у разных песен (кавер, ремикс) — уточняем по исполнителю. Только если так что-то нашлось:
        // Windows пишет исполнителей по-своему («A и B» вместо «A & B»), и тогда оставляем совпадение по названию
        var artist = Media.Artist ?? "";
        var byArtist = artist != "" && tracks.Any(t => ByTitle(t) && string.Equals(t.Artist, artist, StringComparison.OrdinalIgnoreCase));
        foreach (var t in tracks)
            t.IsNow = ByTitle(t) && (!byArtist || string.Equals(t.Artist, artist, StringComparison.OrdinalIgnoreCase));
    }

    void OnTrackLoaded(object s, RoutedEventArgs e)
    {
        var row = (FrameworkElement)s;
        var i = (TrackList.ItemsSource as List<Track>)?.IndexOf((Track)row.DataContext) ?? 0;
        // Список виртуальный: при прокрутке строки создаются заново — их не анимируем, иначе верхние строки мигают
        if (i >= 12) animateRows = false;
        if (animateRows && i < 12) Anim.Appear(row, 6, 200, i * 30);   // первые строки появляются по очереди
    }

    // Плеер ещё не запущен (для слушателей Spotify его не запускаем, см. Loaded): его запуск на миг забирает фокус —
    // не закрываемся (иначе окно пропадало за 1–3 с до появления YouTube Music, а ошибку запуска никто бы не увидел)
    // и потом возвращаем фокус себе, как в Loaded. Open() потом заберёт его, и окно закроется как при клике мимо
    async Task StartPlayer()
    {
        if (PlayerWindow.IsRunning) return;
        warming = true;
        try { await PlayerWindow.Ready(); }
        finally { warming = false; if (!closed) Activate(); }
    }

    // Кнопка ↗ — окно сервиса, выбранного в настройках
    async void OnShowPlayer(object s, RoutedEventArgs e)
    {
        try
        {
            if (spotify) { if (await StartSpotify()) OpenSpotify(); return; }
            await StartPlayer();
            await PlayerWindow.Ready();
            PlayerWindow.Open();
        }
        catch (Exception ex)   // нет WebView2 — пишем ошибку, а не показываем пустое окно
        {
            StatusText.Text = Loc.T("Failed") + ex.Message;
            if (TracksView.IsVisible) TracksStatus.Text = StatusText.Text;   // открыт список песен — там ошибку тоже видно
        }
    }

    // Встроенный Spotify. Запуск его WebView2 на миг забирает фокус — не закрываемся
    // и возвращаем фокус себе, как в StartPlayer; Open() потом заберёт его, и окно закроется как при клике мимо
    async Task<bool> StartSpotify()
    {
        if (!Settings.Current.SpotifyPlayer) return false;   // окно ещё сворачивается, а выбран уже YouTube Music
        if (!SpotifyWindow.IsRunning)
        {
            warming = true;
            try { await SpotifyWindow.Ready(); }
            finally
            {
                warming = false;
                // Пока запускался, кликнули мимо — фокус уже не вернуть: закрываемся, как при клике мимо (как в Loaded). Музыка всё равно заиграет
                if (!closed && !Activate() && !(!UserLeaving() && GameJustMinimized() && TakeFocus())) Close();
            }
        }
        if (!Settings.Current.SpotifyPlayer) return false;   // пока запускался, выбрали YouTube Music — не создаём Spotify заново
        await SpotifyWindow.Ready();   // окно уже создано, но WebView2 ещё запускается — ждём, иначе при сбое осталось бы пустое окно
        return true;
    }

    void OpenSpotify()
    {
        // Фокус уходит нашему окну Spotify — это обычный уход, а не «игра свернулась из-за нас»: не забираем фокус обратно (см. Deactivated)
        focusedAt = null;
        SpotifyWindow.Open();
    }

    // «Подключите плейлисты» / «вход истёк» рядом с логотипом — открываем настройки на странице «Музыка»
    void OnSpotifyStatus(object s, MouseButtonEventArgs e) { if (!Spotify.Connected) SettingsWindow.Open(music: true); }

    void OnSettings(object s, RoutedEventArgs e) => SettingsWindow.Open();
}
