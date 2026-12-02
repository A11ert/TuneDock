using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;

namespace TuneDock;

// Окно настроек. Какая настройка за что отвечает — написано в Tag у каждого элемента в XAML
public partial class SettingsWindow : Window
{
    static SettingsWindow? instance;

    public static void Open()
    {
        instance ??= new SettingsWindow();
        instance.Show();
        instance.Activate();
    }

    SettingsWindow()
    {
        InitializeComponent();
        // Мелкий экран или крупный масштаб: окно без рамки и не растягивается — не даём ему вылезти за экран (содержимое прокрутится)
        var a = SystemParameters.WorkArea;
        Height = Math.Min(Height, a.Height);
        Width = Math.Min(Width, a.Width);
        SourceInitialized += (_, _) => Glass.Apply(this);
        KeyDown += (_, e) => { if (e.Key == Key.Escape) Close(); };
        Closed += (_, _) => { instance = null; Settings.Changed -= Sync; };
        Loaded += (_, _) =>
        {
            Connect(Root);
            Sync();
            Settings.Changed += Sync;   // настройку поменяли не здесь (например, перетащили виджет) — показываем новое
        };
    }

    readonly List<Action> syncers = new();
    bool syncing;   // пока сами расставляем значения — не сохраняем их обратно

    // Обходим все элементы окна: подписываемся на изменения и запоминаем, как показать текущее значение
    void Connect(DependencyObject parent)
    {
        foreach (var child in LogicalTreeHelper.GetChildren(parent).OfType<DependencyObject>())
        {
            switch (child)
            {
                case RadioButton r when r.Tag is string tag:   // "Имя:значение"
                    var (name, value) = Split(tag);
                    syncers.Add(() => r.IsChecked = Settings.Get(name).ToString() == value);
                    r.Checked += (_, _) => { if (!syncing) Settings.Set(name, value); };
                    break;

                case CheckBox c when c.Tag is string tag:      // "Имя" — вкл/выкл
                    syncers.Add(() => c.IsChecked = (bool)Settings.Get(tag));
                    c.Checked += (_, _) => { if (!syncing) Settings.Set(tag, true); };
                    c.Unchecked += (_, _) => { if (!syncing) Settings.Set(tag, false); };
                    break;

                case Slider sl when sl.Tag is string tag:      // "Имя" — число
                    syncers.Add(() =>
                    {
                        sl.Value = Convert.ToDouble(Settings.Get(tag));
                        TintValue.Text = $"{sl.Value:0}%";   // если значение то же (например 0), ValueChanged не сработает — подпись ставим сами
                    });
                    sl.ValueChanged += (_, e) =>
                    {
                        TintValue.Text = $"{e.NewValue:0}%";
                        var v = (int)Math.Round(e.NewValue);
                        // целое число не поменялось — не сохраняем и не перерисовываем все окна заново
                        if (!syncing && v != Convert.ToInt32(Settings.Get(tag))) Settings.Set(tag, v);
                    };
                    break;
            }
            Connect(child);
        }
    }

    void Sync()
    {
        syncing = true;
        foreach (var s in syncers) s();
        syncing = false;
    }

    static (string, string) Split(string tag)
    {
        var i = tag.IndexOf(':');
        return (tag[..i], tag[(i + 1)..]);
    }

    // Выбрали раздел слева — показываем его страницу (плавно выезжает снизу)
    void OnNav(object s, RoutedEventArgs e)
    {
        if (PageLook == null) return;   // ещё строится окно
        var page = s == NavMini ? PageMini : s == NavBar ? PageBar : s == NavToast ? PageToast
                 : s == NavSystem ? PageSystem : PageLook;
        foreach (var p in new[] { PageLook, PageMini, PageBar, PageToast, PageSystem })
            p.Visibility = p == page ? Visibility.Visible : Visibility.Collapsed;
        Anim.Appear(page, 12, 240);
    }

    void OnDrag(object s, MouseButtonEventArgs e) => DragMove();
    void OnClose(object s, RoutedEventArgs e) => Close();
}
