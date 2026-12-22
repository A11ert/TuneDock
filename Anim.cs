using System.Globalization;
using System.Runtime.CompilerServices;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Media.Animation;
using System.Windows.Threading;

namespace TuneDock;

// Все анимации программы в одном месте
static class Anim
{
    static readonly IEasingFunction Smooth = new CubicEase { EasingMode = EasingMode.EaseOut };

    // Последняя запущенная анимация каждого свойства (слабые ссылки: закрытые окна и строки не держим в памяти)
    static readonly ConditionalWeakTable<DependencyObject, Dictionary<DependencyProperty, AnimationTimeline>> last = new();

    // Плавно меняем любое число-свойство (позицию окна, прозрачность...). В конце — обычное значение, без «залипания»
    // Скорость анимаций из настроек: выкл / быстро / обычно / медленно
    static double Speed => Settings.Current.AnimSpeed switch { 0 => 0, 1 => 0.6, 3 => 1.6, _ => 1 };

    public static void To(DependencyObject obj, DependencyProperty prop, double to, int ms, int delay = 0, Action? done = null)
    {
        if (Speed == 0)   // анимации выключены — сразу ставим конечное значение
        {
            if (obj is IAnimatable a0) a0.BeginAnimation(prop, null);
            last.GetOrCreateValue(obj).Remove(prop);   // прошлая анимация этого свойства больше не «текущая»
            obj.SetValue(prop, to);
            done?.Invoke();
            return;
        }
        ms = (int)(ms * Speed);
        delay = (int)(delay * Speed);
        var anim = new DoubleAnimation(to, TimeSpan.FromMilliseconds(ms))
        {
            EasingFunction = Smooth,
            BeginTime = TimeSpan.FromMilliseconds(delay)
        };
        last.GetOrCreateValue(obj)[prop] = anim;
        anim.Completed += (_, _) =>
        {
            // Анимацию уже заменили другой или остановили через BeginAnimation(null) — WPF всё равно присылает Completed.
            // Тогда ничего не трогаем, иначе старая анимация собьёт новую и вернёт свойство к старому значению
            if (!last.GetOrCreateValue(obj).TryGetValue(prop, out var cur) || cur != anim
                || !DependencyPropertyHelper.GetValueSource(obj, prop).IsAnimated) return;
            last.GetOrCreateValue(obj).Remove(prop);
            if (obj is IAnimatable a) a.BeginAnimation(prop, null);
            obj.SetValue(prop, to);
            done?.Invoke();
        };
        ((IAnimatable)obj).BeginAnimation(prop, anim);
    }

    // Плавно двигаем окно (Window.TopProperty или Window.LeftProperty). Обычная анимация WPF для Top/Left шла рывками:
    // окно проскакивало весь путь за 4–5 кадров и потом стояло. Здесь положение считаем перед каждым кадром экрана
    // (Rendering) по настоящему времени. Пока окно едет, Rendering приходит часто (сдвиг окна сам вызывает перерисовку) —
    // это ~2 мс работы на шаг и только на 0,2 с, зато движение самое плавное (с ограничением частоты под мышью было 30 кадров).
    // accelerate — разгон (уезжаем), иначе торможение в конце (приезжаем).
    // Новое движение того же свойства отменяет прошлое (его done не вызывается) — как у Anim.To
    static readonly ConditionalWeakTable<Window, Dictionary<DependencyProperty, EventHandler>> slides = new();

    public static void SlideWindow(Window w, DependencyProperty prop, double to, int ms, bool accelerate = false, Action? done = null)
    {
        StopSlide(w, prop);
        if (Speed == 0 || Math.Abs((double)w.GetValue(prop) - to) < 0.5) { w.SetValue(prop, to); done?.Invoke(); return; }   // анимации выключены или окно уже на месте — сразу (иначе 0,2 с кадры рисуются впустую)

        var from = (double)w.GetValue(prop);
        var total = ms * Speed;
        var clock = System.Diagnostics.Stopwatch.StartNew();
        var finished = false;   // вложенный Rendering (из SetWindowPos у CollapseWindow) мог уже завершить этот шаг — второй раз done не зовём
        EventHandler tick = null!;
        tick = (_, _) =>
        {
            if (finished) return;
            var t = Math.Min(1, clock.Elapsed.TotalMilliseconds / total);
            var k = accelerate ? t * t * t : 1 - Math.Pow(1 - t, 3);   // кубическая кривая, как у остальных анимаций
            w.SetValue(prop, from + (to - from) * k);
            if (t < 1) return;
            finished = true;
            StopSlide(w, prop);
            done?.Invoke();
        };
        if (!slides.TryGetValue(w, out var map))
        {
            slides.Add(w, map = new());
            // Окно закрыли посреди движения — WPF спокойно принимает Top/Left и у закрытого окна, поэтому останавливаем сами
            w.Closed += (_, _) => { foreach (var p in map.Keys.ToList()) StopSlide(w, p); };
        }
        map[prop] = tick;
        CompositionTarget.Rendering += tick;
    }

    // Остановить движение окна на месте (например, его начали тащить мышью или поставили куда-то сразу)
    public static void StopSlide(Window w, DependencyProperty prop)
    {
        w.BeginAnimation(prop, null);   // и старую анимацию WPF, если она была
        if (slides.TryGetValue(w, out var map) && map.Remove(prop, out var old)) CompositionTarget.Rendering -= old;
    }

    [System.Runtime.InteropServices.DllImport("user32.dll")]
    static extern bool IsWindow(IntPtr hwnd);

    [System.Runtime.InteropServices.DllImport("user32.dll")]
    static extern bool SetWindowPos(IntPtr hwnd, IntPtr after, int x, int y, int cx, int cy, uint flags);
    [System.Runtime.InteropServices.DllImport("user32.dll")]
    static extern bool GetWindowRect(IntPtr hwnd, out WinRect r);
    struct WinRect { public int Left, Top, Right, Bottom; }

    // Закрытие окна со стеклом (Mica/Acrylic): стекло нельзя сделать прозрачным, и пустая плитка пропадала рывком.
    // Поэтому окно «сворачивается»: высота уходит в ноль к краю keepBottom (нижнему) или к верхнему —
    // с разгоном (accelerate) или, если надо быстро освободить место под мышью, с торможением.
    // Положение и высоту меняем одним вызовом Windows, чтобы край не дрожал. content — содержимое окна:
    // его высоту закрепляем, чтобы окно его просто обрезало, а не раскладывало заново на каждом кадре
    public static void CollapseWindow(Window w, FrameworkElement content, bool keepBottom, int ms, Action done, bool accelerate = true)
    {
        var hwnd = new System.Windows.Interop.WindowInteropHelper(w).Handle;
        if (Speed == 0 || hwnd == IntPtr.Zero || !GetWindowRect(hwnd, out var r)) { done(); return; }
        content.Height = content.ActualHeight;
        content.VerticalAlignment = keepBottom ? VerticalAlignment.Bottom : VerticalAlignment.Top;   // видна часть у края, к которому сворачиваемся
        w.SizeToContent = SizeToContent.Manual;   // дальше высоту задаём мы, а не содержимое
        var total = ms * Speed;
        var clock = System.Diagnostics.Stopwatch.StartNew();
        var busy = false; var finished = false;
        EventHandler tick = null!;
        tick = (_, _) =>
        {
            // Смена высоты сразу перерисовывает окно, и Rendering приходит снова — изнутри SetWindowPos.
            // Такой вложенный вызов пропускаем, иначе вызовы шли цепочкой. А вложенный проход от чужого сворачивания
            // (два окна сворачиваются сразу) мог уже сделать наш последний шаг — тогда finished, и done второй раз не зовём
            if (busy || finished) return;
            if (!IsWindow(hwnd)) { CompositionTarget.Rendering -= tick; return; }   // окно уже уничтожено — нечего сворачивать
            var t = Math.Min(1, clock.Elapsed.TotalMilliseconds / total);
            var k = accelerate ? t * t * t : 1 - Math.Pow(1 - t, 3);
            var h = Math.Max(1, (int)Math.Round((r.Bottom - r.Top) * (1 - k)));
            if (t >= 1) { finished = true; CompositionTarget.Rendering -= tick; }   // последний шаг — отписываемся заранее; finished — на случай, если этот же шаг снова вызовет Rendering чужого SetWindowPos
            const uint NoZOrder = 0x0004, NoActivate = 0x0010;
            busy = true;
            try { SetWindowPos(hwnd, IntPtr.Zero, r.Left, keepBottom ? r.Bottom - h : r.Top, r.Right - r.Left, h, NoZOrder | NoActivate); }
            finally { busy = false; }
            if (t >= 1) done();
        };
        CompositionTarget.Rendering += tick;
    }

    // Сдвиг элемента (не окна) — через TranslateTransform
    public static TranslateTransform Shift(UIElement el)
    {
        if (el.RenderTransform is not TranslateTransform t) el.RenderTransform = t = new TranslateTransform();
        return t;
    }

    // Появление: снизу вверх + проявление
    public static void Appear(UIElement el, double fromY = 8, int ms = 220, int delay = 0)
    {
        el.Opacity = 0;
        Shift(el).Y = fromY;
        To(el, UIElement.OpacityProperty, 1, ms, delay);
        To(Shift(el), TranslateTransform.YProperty, 0, ms, delay);
    }

    // Смена трека: текст уезжает влево и тает, меняется, приезжает справа
    public static void SwapText(FrameworkElement column, Action setTexts)
    {
        var t = Shift(column);
        To(column, UIElement.OpacityProperty, 0, 120);
        To(t, TranslateTransform.XProperty, -12, 120, done: () =>
        {
            setTexts();
            t.X = 12;
            To(column, UIElement.OpacityProperty, 1, 220);
            To(t, TranslateTransform.XProperty, 0, 220);
        });
    }

    // Смена обложки: новая проявляется поверх старой
    public static void SwapCover(Image front, Image next, ImageSource? cover)
    {
        if (front.Source == cover) return;
        if (cover == null)   // обложки нет — старая плавно гаснет, а не пропадает рывком
        {
            next.Source = front.Source; front.Source = null; next.Opacity = 1;
            To(next, UIElement.OpacityProperty, 0, 300, done: () => next.Source = null);
            return;
        }
        next.Source = cover;
        next.Opacity = 0;
        To(next, UIElement.OpacityProperty, 1, 300, done: () =>
        {
            front.Source = cover;
            next.Opacity = 0;
        });
    }

    // Текущий шаг бегущей строки у каждого названия. BeginAnimation(null) только отцепляет анимацию от свойства, а её часы
    // тикают дальше и гоняют перерисовку с частотой экрана, пока их не соберёт сборщик мусора. Поэтому шаг храним и останавливаем сами;
    // старая цепочка шагов, увидев, что её остановили или перезапустили, дальше не идёт
    static readonly ConditionalWeakTable<TranslateTransform, AnimationClock> marquees = new();

    // Остановить бегущую строку (пауза, окно спрятано или в стене). Сначала забываем шаг — тогда его Completed не продолжит цепочку
    public static void StopMarquee(TextBlock text)
    {
        var t = Shift(text);
        if (marquees.TryGetValue(t, out var c)) { marquees.Remove(t); c.Controller?.Stop(); }
        t.ApplyAnimationClock(TranslateTransform.XProperty, null);   // сразу, без кадра со старым сдвигом
    }

    // Вторая строчка мини-плеера и виджета: исполнитель или строчка песни (Lyrics.Second).
    // Исполнитель не влезает — «…», как раньше. Строчка песни не влезает — шрифт мельче (до 85 %), а если и так не влезает —
    // она один раз проезжает до конца, пока её поют (бегущая строка названия для этого медленная: 2 с паузы, 30 пикселей в секунду).
    // restart — началась новая строчка; без него (окно перерисовывается при каждой смене паузы/времени) тот же текст не трогаем.
    // still — не прокручивать (окно спрятано в стене)
    static readonly ConditionalWeakTable<TextBlock, StrongBox<double>> lineSize = new();

    public static void Line(TextBlock text, FrameworkElement box, bool restart = false, bool still = false)
    {
        var value = Lyrics.Second;
        if (!restart && text.Text == value) return;
        var size = ResetLine(text);
        text.Text = value;
        // строчка мельче исполнителя не должна поднимать кнопки под ней: высота — как у обычного шрифта
        box.MinHeight = Math.Ceiling(size * text.FontFamily.LineSpacing);
        if (Lyrics.Line is not { } line || box.ActualWidth <= 0) return;
        var width = new FormattedText(line, CultureInfo.CurrentUICulture, text.FlowDirection,
            new Typeface(text.FontFamily, text.FontStyle, text.FontWeight, text.FontStretch), size, Brushes.Black,
            VisualTreeHelper.GetDpi(text).PixelsPerDip).WidthIncludingTrailingWhitespace;
        var room = box.ActualWidth - 2;
        if (width <= room) return;
        if (width * 0.85 <= room) { text.FontSize = size * room / width; return; }
        text.FontSize = size * 0.85;
        var extra = width * 0.85 - room;
        var left = Lyrics.LineLeft;
        if (Speed == 0 || still || !text.IsVisible || left < 2) return;   // анимации выключены, окно спрятано или строчку сейчас сменят — «…»
        text.TextTrimming = TextTrimming.None;
        text.Margin = new Thickness(0, 0, -extra, 0);   // как у бегущей строки: иначе Grid обрежет строчку ещё до сдвига
        var run = Math.Clamp(left - 1.5, extra / 150, Math.Max(extra / 15, 0.5));   // доезжает за секунду до следующей строчки
        Shift(text).BeginAnimation(TranslateTransform.XProperty,
            new DoubleAnimation(-extra, TimeSpan.FromSeconds(run)) { BeginTime = TimeSpan.FromSeconds(0.6) });
    }

    // Вторую строчку — в обычный вид (без сдвига и мельче шрифта); возвращает её обычный размер шрифта
    public static double ResetLine(TextBlock text)
    {
        var size = lineSize.GetValue(text, t => new StrongBox<double>(t.FontSize)).Value;
        var t = Shift(text);
        t.BeginAnimation(TranslateTransform.XProperty, null);
        t.X = 0;
        text.Margin = new Thickness(0);
        text.FontSize = size;
        text.TextTrimming = TextTrimming.CharacterEllipsis;
        return size;
    }

    // Бегущая строка: если название не влезает — медленно прокручиваем его туда и обратно
    public static void Marquee(TextBlock text, FrameworkElement box)
    {
        text.Dispatcher.BeginInvoke(DispatcherPriority.Loaded, () =>
        {
            StopMarquee(text);
            var t = Shift(text);
            t.X = 0;
            text.TextTrimming = TextTrimming.None;   // меряем название целиком, без «…»
            text.Margin = new Thickness(0);          // и без отступа от прошлой прокрутки (он ниже)
            text.UpdateLayout();
            var extra = text.ActualWidth - box.ActualWidth;
            if (extra <= 2 || !Settings.Current.Marquee || Speed == 0 || !text.IsVisible || !Media.IsPlaying)
            {
                // Не крутим — длинное название кончается «…», а не обрезано посреди буквы (и само подстраивается, когда виджет сужается)
                text.TextTrimming = TextTrimming.CharacterEllipsis;
                return;   // окно спрятано или пауза — не крутим зря
            }

            // Отрицательный отступ: без него Grid обрежет название по своей ширине ещё до сдвига, и уехавший текст пропадёт.
            // Лишнее всё равно прячет сам TitleBox (ClipToBounds)
            text.Margin = new Thickness(0, 0, -extra, 0);
            var pause = TimeSpan.FromSeconds(2);
            var run = TimeSpan.FromSeconds(extra / 30);   // 30 пикселей в секунду
            // Строка едет отдельными шагами, а стоит, пока шаг ждёт своего BeginTime: так в 2-секундных паузах WPF не рисует кадры зря
            // (вечная анимация с ключевыми кадрами тикала и пока текст стоял). Частоту кадров при движении не снижаем: при 30 кадрах были рывки
            void Leg(double to, TimeSpan time)
            {
                var clock = new DoubleAnimation(to, time) { BeginTime = pause }.CreateClock();
                clock.Completed += (_, _) =>
                {
                    if (marquees.TryGetValue(t, out var cur) && cur == clock)   // строку не остановили и не перезапустили
                        Leg(to == 0 ? -extra : 0, to == 0 ? run : TimeSpan.FromMilliseconds(400));
                };
                marquees.AddOrUpdate(t, clock);
                t.ApplyAnimationClock(TranslateTransform.XProperty, clock);   // SnapshotAndReplace: шаг стартует с того места, где встал прошлый
            }
            Leg(-extra, run);
        });
    }
}
