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

    // Плавно двигаем окно по вертикали. Обычная анимация WPF для Window.Top шла рывками: окно проскакивало весь путь
    // за 4–5 кадров и потом стояло. Здесь положение считаем перед каждым кадром экрана (Rendering) по настоящему времени.
    // accelerate — разгон (уезжаем), иначе торможение в конце (приезжаем)
    static readonly ConditionalWeakTable<Window, EventHandler> slides = new();

    public static void SlideWindow(Window w, double toTop, int ms, bool accelerate = false, Action? done = null)
    {
        if (slides.TryGetValue(w, out var old)) { CompositionTarget.Rendering -= old; slides.Remove(w); }   // прошлое движение этого окна отменяем
        if (Speed == 0) { w.Top = toTop; done?.Invoke(); return; }   // анимации выключены — сразу на место

        var from = w.Top;
        var total = ms * Speed;
        var clock = System.Diagnostics.Stopwatch.StartNew();
        EventHandler tick = null!;
        tick = (_, _) =>
        {
            var t = Math.Min(1, clock.Elapsed.TotalMilliseconds / total);
            var k = accelerate ? t * t * t : 1 - Math.Pow(1 - t, 3);   // кубическая кривая, как у остальных анимаций
            w.Top = from + (toTop - from) * k;
            if (t < 1) return;
            CompositionTarget.Rendering -= tick;
            slides.Remove(w);
            done?.Invoke();
        };
        slides.AddOrUpdate(w, tick);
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

    // Бегущая строка: если название не влезает — медленно прокручиваем его туда и обратно
    public static void Marquee(TextBlock text, FrameworkElement box)
    {
        text.Dispatcher.BeginInvoke(DispatcherPriority.Loaded, () =>
        {
            var t = Shift(text);
            t.BeginAnimation(TranslateTransform.XProperty, null);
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
            var anim = new DoubleAnimationUsingKeyFrames { RepeatBehavior = RepeatBehavior.Forever };
            // Частоту кадров не снижаем: при 30 кадрах строка и остальные анимации окна шли рывками
            anim.KeyFrames.Add(new LinearDoubleKeyFrame(0, KeyTime.FromTimeSpan(pause)));
            anim.KeyFrames.Add(new LinearDoubleKeyFrame(-extra, KeyTime.FromTimeSpan(pause + run)));
            anim.KeyFrames.Add(new LinearDoubleKeyFrame(-extra, KeyTime.FromTimeSpan(pause + run + pause)));
            anim.KeyFrames.Add(new LinearDoubleKeyFrame(0, KeyTime.FromTimeSpan(pause + run + pause + TimeSpan.FromMilliseconds(400))));
            t.BeginAnimation(TranslateTransform.XProperty, anim);
        });
    }
}
