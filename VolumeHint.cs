using System.Windows.Controls;
using System.Windows.Documents;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Threading;

namespace TuneDock;

// Колесо мыши над мини-плеером или виджетом меняет громкость. На месте исполнителя (или строчки песни) на секунду видно,
// что поменяли: нота — громкость музыки, динамик — общая громкость Windows, и сколько стало процентов
sealed class VolumeHint
{
    static readonly FontFamily Icons = new("Segoe Fluent Icons, Segoe MDL2 Assets");

    readonly TextBlock text;
    readonly Action restore;   // вернуть исполнителя (или строчку песни)
    readonly DispatcherTimer timer = new() { Interval = TimeSpan.FromMilliseconds(1200) };

    public bool Showing => timer.IsEnabled;   // пока видна громкость — исполнителя на это место не пишем

    public VolumeHint(TextBlock text, Action restore)
    {
        this.text = text;
        this.restore = restore;
        timer.Tick += (_, _) => { timer.Stop(); restore(); };   // время вышло — снова исполнитель (или строчка песни)
    }

    int pending;   // прокрутка, которую ещё не применили
    bool queued;

    // Каждая смена громкости — обход звуковых устройств Windows. Быстро крутят — шагов десятки в секунду:
    // копим их и применяем разом, когда окно разберётся с вводом (низкий приоритет), иначе плеер подтормаживал бы
    public void Wheel(MouseWheelEventArgs e)
    {
        e.Handled = true;
        pending += e.Delta;
        if (queued) return;
        queued = true;
        text.Dispatcher.BeginInvoke(DispatcherPriority.Background, Apply);
    }

    void Apply()
    {
        queued = false;
        var delta = pending;
        pending = 0;
        if (Volume.Wheel(delta) is not var (music, percent)) return;   // тачпад: шаг ещё не набрался
        Anim.ResetLine(text);   // длинная строчка песни могла ехать — громкость пишем с начала строки
        text.Inlines.Clear();
        text.Inlines.Add(new Run(music ? "" : "") { FontFamily = Icons, FontSize = text.FontSize - 2 });
        text.Inlines.Add(new Run($"  {percent}%"));
        timer.Stop();   // крутят дальше — держим ещё 1,2 с от последнего шага
        timer.Start();
    }
}
