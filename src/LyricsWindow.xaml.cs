using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Media.Animation;
using System.Windows.Threading;

namespace TuneDock;

// Панель с текстом песни: прилипает сверху к мини-плееру или к виджету в панели задач (у верхнего края экрана — снизу).
// Фон — как у плеера, над которым она стоит (размытая обложка). Видна, пока у песни есть текст и она играет: плавно проявляется и гаснет. Мышь панель не замечает — клики и колесо
// уходят тому, что под ней. Строчку, которую поют, видно ярко; началась новая — текст плавно едет вверх
public partial class LyricsWindow : Window
{
    [DllImport("user32.dll")] static extern int GetWindowLong(IntPtr hwnd, int index);
    [DllImport("user32.dll")] static extern int SetWindowLong(IntPtr hwnd, int index, int value);

    const double Gap = 8;          // между панелью и плеером
    const double Pad = 4;          // сверху до прошлой строчки
    const double Dim = 0.4;        // строчки, которые сейчас не поют
    const double Size = 14, Space = 5;   // шрифт строчек и отступ между ними
    const double Slide = 6;        // насколько панель выезжает из-за плеера, пока проявляется

    Window? host;                  // к чему прилипли: мини-плеер или виджет
    double scale = 1;              // размер мини-плеера из настроек (у виджета 1)
    bool shown;                    // панель должна быть видна (проявляется или уже на экране)
    bool below;                    // стоит под плеером (над ним не хватило места)
    DateTime offSince;             // с какого момента текста нет или пауза (default — текст есть и играет)
    string[]? built;               // для какого текста созданы строчки
    int lit = -1;                  // какая строчка горит
    int bgStyle = -1;              // какой стиль фона из обложки уже стоит

    public LyricsWindow()
    {
        InitializeComponent();
        SourceInitialized += (_, _) =>
        {
            // WS_EX_TRANSPARENT вместе с WS_EX_LAYERED (его WPF ставит сам у прозрачных окон) — мышь проходит насквозь;
            // WS_EX_NOACTIVATE — окно не забирает фокус
            var hwnd = new WindowInteropHelper(this).Handle;
            SetWindowLong(hwnd, -20, GetWindowLong(hwnd, -20) | 0x20 | 0x08000000);
        };
        Look();
        Settings.Changed += Look;
        Theme.Changed += Look;   // и тема панели задач (Theme.Changed приходит и на неё)
        Root.SizeChanged += (_, _) => Corners();
        Media.Changed += () => Dispatcher.BeginInvoke(Cover);   // новая обложка (Media.Changed приходит из фонового потока)
        Lyrics.Changed += Fill;
        // ширина поменялась (виджет стал уже) — строчки переносятся иначе, и та, что поют, должна остаться на своём месте
        List.SizeChanged += (_, _) => Rescroll(animate: false);
        // пока панель была спрятана, её не раскладывали — встаём к нужной строчке, когда она снова на экране
        IsVisibleChanged += (_, _) => { if (IsVisible) Dispatcher.BeginInvoke(DispatcherPriority.Loaded, () => Rescroll(animate: false)); };
    }

    bool OnBar => host is BarWindow;

    // Углы: над виджетом — как у виджета (6), над мини-плеером — по настройке: скруглённые, слегка или прямые
    void Corners()
    {
        var r = OnBar ? 6 : Settings.Current.Corners switch { 1 => 4, 2 => 0, _ => 8 };
        Root.Clip = new RectangleGeometry(new Rect(0, 0, Root.ActualWidth, Root.ActualHeight), r, r);
    }

    static readonly Brush Dark = Frozen(0x20), Light = Frozen(0xF3), BarDark = Frozen(0x1C), BarLight = Frozen(0xEE);
    static Brush Frozen(byte v) { var b = new SolidColorBrush(Color.FromRgb(v, v, v)); b.Freeze(); return b; }

    // Всё, кроме самой обложки: основа, затемнение, линия сверху, цвет текста, углы.
    // Над виджетом — цвета панели задач (она бывает тёмной при светлых окнах), как у самого виджета (BarWindow.ApplyTaskbarColors)
    void Look()
    {
        if (OnBar)
        {
            var light = Tray.TaskbarLight();
            Base.Background = light ? BarLight : BarDark;
            Resources["Fg"] = light ? Brushes.Black : Brushes.White;   // строчки берут Fg отсюда, а не из общей темы
            DimLayer.Visibility = Visibility.Collapsed;
            Edge.Visibility = Visibility.Visible;
        }
        else
        {
            Base.Background = Theme.IsLight ? Light : Dark;
            Resources.Remove("Fg");   // как в мини-плеере — из темы программы
            DimLayer.Visibility = Visibility.Visible;
            Edge.Visibility = Visibility.Collapsed;
        }
        Corners();
        Cover();
    }

    // Размытая обложка, как у плеера: у мини-плеера — стиль из настроек (MiniWindow.ShowBackground),
    // у виджета — на 40 %, если в настройках включено «размытая обложка как фон»
    void Cover()
    {
        var s = Settings.Current;
        var style = OnBar ? (s.TaskbarBlur ? 10 : 0) : s.MiniBackground;
        var cover = Media.Cover;
        if (style == 0 || cover == null)
        {
            BgLayer.Visibility = Visibility.Collapsed;
            BgArt.Source = null;
            return;
        }
        if (cover == BgArt.Source && style == bgStyle) return;   // Media.Changed приходит и на смену времени — та же обложка
        bgStyle = style;
        BgArt.Stretch = style == 2 ? Stretch.Fill : Stretch.UniformToFill;
        BgScale.ScaleX = BgScale.ScaleY = style switch { 2 => 1.8, 10 => 1.0, _ => 1.2 };
        BgBlur.Radius = style switch { 2 => 62, 10 => 40, _ => 50 };
        BgArt.OpacityMask = style == 1 ? MiniWindow.EdgeFade : null;
        BgArt.Opacity = style switch { 2 => 0.8, 3 => 0.3, 10 => 0.4, _ => 1.0 };
        BgArt.Source = cover;
        BgLayer.Visibility = Visibility.Visible;
    }

    // Зовёт мини-плеер 10–20 раз в секунду: к чему прилипнуть, можно ли сейчас показываться (не в игре, не в стене, без плейлистов)
    public void Follow(Window host, bool allowed, double scale)
    {
        if (this.host != host)
        {
            if (this.host != null)
            {
                this.host.LocationChanged -= OnHostMoved; this.host.SizeChanged -= OnHostMoved; this.host.IsVisibleChanged -= OnHostShown;
                Vanish();   // мини-плеер стал виджетом или наоборот — на новом месте панель проявится заново
            }
            this.host = host;
            host.LocationChanged += OnHostMoved;   // плеер едет (выезжает из стены, его тащат) — панель едет вместе с ним
            host.SizeChanged += OnHostMoved;
            host.IsVisibleChanged += OnHostShown;
            Look();   // фон — как у нового плеера
        }
        if (this.scale != scale) { this.scale = scale; Zoom.ScaleX = Zoom.ScaleY = scale; if (IsVisible) Place(); }
        if (Lyrics.Texts != null && Lyrics.Texts != built) Fill();   // текст пришёл, пока панели ещё не было

        // Текста нет или пауза — уже видная панель гаснет не сразу: между песнями плеер на миг встаёт на паузу,
        // а Windows присылает длину новой песни чуть позже названия — текст из кэша приходит следом. Спрятанную это не касается
        var on = Lyrics.Texts != null && Media.IsPlaying;
        if (on) offSince = default;
        else if (offSince == default) offSince = Clock.Now;
        var keep = shown && Clock.Now - offSince < TimeSpan.FromMilliseconds(600);
        Set(allowed && built != null && (on || keep));
    }

    void OnHostMoved(object? s, EventArgs e) { if (IsVisible) Place(); }

    // Плеер спрятали (стал виджетом, виджет вытащили из панели задач) — панель пропадает сразу, а не висит над пустым местом
    void OnHostShown(object s, DependencyPropertyChangedEventArgs e)
    {
        if (((Window)s).IsVisible) return;
        if (s is BarWindow && Taskbar.Now().Hidden) Set(false);   // виджет уехал вместе с панелью задач — гаснем плавно
        else Vanish();
    }

    void Vanish()
    {
        shown = false;
        BeginAnimation(OpacityProperty, null);
        Opacity = 0;
        Hide();
    }

    // Проявиться (выезжая из-за плеера) или погаснуть
    void Set(bool show)
    {
        if (show == shown) return;
        shown = show;
        var shift = Anim.Shift(Body);
        if (show)
        {
            Place();
            if (!IsVisible) { Opacity = 0; shift.Y = below ? -Slide : Slide; Show(); }
            Anim.To(this, OpacityProperty, 1, 220);
            Anim.To(shift, TranslateTransform.YProperty, 0, 220);
        }
        else
        {
            Anim.To(this, OpacityProperty, 0, 180, done: () => { if (!shown) Hide(); });   // спрятанное окно Windows не рисует
            Anim.To(shift, TranslateTransform.YProperty, below ? -Slide : Slide, 180);
        }
    }

    // Над плеером, шириной с плеер; сверху не влезает (плеер у верхнего края экрана) — под ним
    void Place()
    {
        if (host == null) return;
        var a = SystemParameters.WorkArea;
        var h = Body.Height * scale;
        below = host is not BarWindow && host.Top - Gap - h < a.Top;
        var bar = host as BarWindow;   // у виджета с мягкими краями окно шире содержимого — панель стоит над содержимым
        Left = bar?.BodyLeft ?? host.Left;
        Width = bar?.BodyWidth ?? host.ActualWidth;
        Top = below ? host.Top + host.ActualHeight + Gap : (bar?.ShownTop ?? host.Top) - Gap - h;
    }

    // Текст или строчка сменились
    void Fill()
    {
        var texts = Lyrics.Texts;
        if (texts == null)
        {
            // песня сменилась: старая строчка гаснет, а сам текст остаётся, пока панель гаснет (пустая плитка смотрелась бы хуже)
            if (lit >= 0 && lit < List.Children.Count) To(List.Children[lit], OpacityProperty, Dim, 300);
            lit = -1;
            return;
        }
        var fresh = texts != built;
        if (fresh)
        {
            built = texts;
            lit = -1;
            List.Children.Clear();
            foreach (var t in texts)
            {
                var line = new TextBlock
                {
                    Text = t, TextWrapping = TextWrapping.Wrap, FontSize = Size, FontWeight = FontWeights.SemiBold,
                    Opacity = Dim, Margin = new Thickness(0, 0, 0, Space)
                };
                line.SetResourceReference(TextBlock.ForegroundProperty, "Fg");   // цвет текста — как в мини-плеере (светлая тема — тёмный)
                List.Children.Add(line);
            }
            List.Opacity = 0;
            To(List, OpacityProperty, 1, 250);
        }
        var now = Lyrics.Current;
        if (now != lit)
        {
            if (lit >= 0 && lit < List.Children.Count) To(List.Children[lit], OpacityProperty, Dim, 300);
            if (now >= 0 && now < List.Children.Count) To(List.Children[now], OpacityProperty, 1, 200);
            lit = now;
        }
        // после раскладки: у новых строчек ещё нет места
        Dispatcher.BeginInvoke(DispatcherPriority.Loaded, () => Rescroll(animate: !fresh));
    }

    // Строчка, у которой стоим, — вторая сверху: над ней видна прошлая, под ней две следующие
    void Rescroll(bool animate)
    {
        // текста уже нет (песня сменилась, старый гаснет) — номер строчки относится не к нему, старый текст не двигаем
        if (built == null || Lyrics.Texts != built || List.Children.Count == 0 || !List.IsVisible) return;
        var i = Math.Clamp(Lyrics.Upcoming, 0, List.Children.Count - 1);
        var row = Size * FontFamily.LineSpacing + Space;
        var y = Pad + row - List.Children[i].TranslatePoint(new Point(), List).Y;
        if (animate) To(Scroll, TranslateTransform.YProperty, y, 350);
        else { Scroll.BeginAnimation(TranslateTransform.YProperty, null); Scroll.Y = y; }
    }

    // Панель спрятана или гаснет — без анимации: её кадров никто не увидит
    void To(DependencyObject obj, DependencyProperty prop, double value, int ms)
    {
        if (IsVisible && shown) { Anim.To(obj, prop, value, ms); return; }
        ((IAnimatable)obj).BeginAnimation(prop, null);
        obj.SetValue(prop, value);
    }
}
