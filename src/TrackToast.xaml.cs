using System.Windows;
using System.Windows.Threading;

namespace TuneDock;

// Уведомление «сейчас играет» внизу по центру экрана: выезжает снизу и уезжает обратно
public partial class TrackToast : Window
{
    static TrackToast? current;
    readonly DispatcherTimer timer = new() { Interval = TimeSpan.FromSeconds(Settings.Current.ToastSeconds) };
    readonly double top, slide;

    TrackToast()
    {
        InitializeComponent();

        // Где показывать — из настроек: 0-2 снизу (слева/по центру/справа), 3-5 сверху. Отступ от края 16, как во FluentFlyout
        var a = SystemParameters.WorkArea;
        var pos = Settings.Current.ToastPosition;
        Left = (pos % 3) switch
        {
            0 => a.Left + 16,
            2 => a.Right - Width - 16,
            _ => a.Left + (a.Width - Width) / 2
        };
        var bottom = pos < 3;
        top = bottom ? a.Bottom - Height - 16 : a.Top + 16;
        slide = bottom ? 40 : -40;   // снизу въезжаем снизу, сверху — сверху
        Top = top + slide;
        Body.Opacity = 0;

        SourceInitialized += (_, _) =>
        {
            Glass.Apply(this);
            Glass.NoActivate(this);   // не отбирает фокус у того, чем вы заняты
        };
        ContentRendered += (_, _) =>
        {
            if (leaving) return;   // уже уезжаем — не перебиваем анимацию ухода, иначе окно не закроется
            Anim.SlideWindow(this, TopProperty, top, 260);
            Anim.To(Body, OpacityProperty, 1, 200);
        };
        timer.Tick += (_, _) => Leave();

        // песня или обложка могли смениться, пока уведомление на экране — показываем то, что играет сейчас
        Action refresh = () => Dispatcher.BeginInvoke(Fill);
        Media.Changed += refresh;
        Closed += (_, _) => { timer.Stop(); Media.Changed -= refresh; };
    }

    bool leaving;   // уже уезжаем — второй раз не запускаем

    // подвели мышь — быстро уходим, чтобы не мешать кликать под уведомлением
    void OnMouseEnter(object s, System.Windows.Input.MouseEventArgs e) => Leave(fast: true);

    void Leave() => Leave(fast: false);

    void Leave(bool fast)
    {
        if (leaving) return;   // таймер и мышь не должны оба закрывать окно
        leaving = true;
        timer.Stop();
        if (current == this) current = null;   // следующая песня покажет новое уведомление
        // Стекло окна (Mica/Acrylic) прозрачным не становится: если гасить только текст, пустая плитка доезжала
        // и пропадала рывком. Поэтому уведомление «сворачивается» к своему краю экрана (снизу — к нижнему, сверху — к верхнему):
        // так оно не заезжает ни на панель задач, ни на соседний монитор. Ушли по таймеру — плавно, с разгоном;
        // мышь подвели — быстро и с торможением, чтобы место под курсором освободилось сразу
        Anim.StopSlide(this, TopProperty);   // ещё въезжали — останавливаемся
        Anim.To(Body, OpacityProperty, 0, fast ? 100 : 200);
        Anim.CollapseWindow(this, Body, keepBottom: slide > 0, fast ? 150 : 260,
            done: () => Dispatcher.BeginInvoke(Close), accelerate: !fast);
    }

    // одно место, где уведомление берёт песню и обложку — для смены трека и для показа
    void Fill()
    {
        TitleText.Text = Media.Title;
        ArtistText.Text = Media.Artist;
        CoverImage.Source = Media.Cover;
    }

    public static void Pop()
    {
        current ??= new TrackToast();
        current.Fill();   // заполняем сами: Media.Changed после смены трека может и не прийти
        current.timer.Stop();   // песни переключают быстро — продлеваем, а не плодим окна
        current.timer.Start();
        current.Show();
    }
}
