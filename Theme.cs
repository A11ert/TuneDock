using System.Windows;
using System.Windows.Media;
using Windows.UI.ViewManagement;

namespace TuneDock;

// Цвета программы: тема (светлая/тёмная), акцент и затемнение фона — из Windows или из настроек
static class Theme
{
    static readonly UISettings ui = new();
    public static bool IsLight { get; private set; }
    public static event Action? Changed;

    public static void Start()
    {
        Apply();
        // Поменяли тему в Windows или в наших настройках — перекрашиваемся сразу
        ui.ColorValuesChanged += (_, _) => Application.Current.Dispatcher.Invoke(Refresh);
        Settings.Changed += Refresh;
    }

    static void Refresh()
    {
        Apply();
        Changed?.Invoke();
    }

    static void Apply()
    {
        var s = Settings.Current;
        IsLight = s.Theme switch
        {
            1 => true,
            2 => false,
            _ => ui.GetColorValue(UIColorType.Background).R > 128
        };

        // Акцент: свой цвет из настроек или цвет Windows
        Color accent;
        if (s.Accent != "") accent = (Color)ColorConverter.ConvertFromString(s.Accent);
        else
        {
            var a = ui.GetColorValue(IsLight ? UIColorType.AccentDark1 : UIColorType.AccentLight2);
            accent = Color.FromRgb(a.R, a.G, a.B);
        }
        Set("Accent", accent);
        // Текст на кнопке цвета акцента: чёрный на светлом акценте, белый на тёмном
        var bright = 0.299 * accent.R + 0.587 * accent.G + 0.114 * accent.B > 150;
        Set("OnAccent", bright ? Colors.Black : Colors.White);

        // Затемнение поверх стекла. «Без эффекта» — сплошной фон
        var tint = (byte)(s.Tint * 255 / 100);
        if (s.Backdrop == 3) Set("Tint", IsLight ? Color.FromRgb(0xF3, 0xF3, 0xF3) : Color.FromRgb(0x20, 0x20, 0x20));
        else Set("Tint", IsLight ? Color.FromArgb(tint, 255, 255, 255) : Color.FromArgb(tint, 0, 0, 0));

        if (IsLight)
        {
            Set("Fg", "#1A1A1A"); Set("Fg2", "#99000000"); Set("Fg3", "#73000000");
            Set("Card", "#80FFFFFF"); Set("FieldBg", "#B3FFFFFF");
            Set("Hover", "#14000000"); Set("Press", "#26000000"); Set("Track", "#26000000");
        }
        else
        {
            Set("Fg", "#FFFFFF"); Set("Fg2", "#BBFFFFFF"); Set("Fg3", "#80FFFFFF");
            Set("Card", "#1AFFFFFF"); Set("FieldBg", "#26FFFFFF");
            Set("Hover", "#33FFFFFF"); Set("Press", "#55FFFFFF"); Set("Track", "#33FFFFFF");
        }
    }

    static void Set(string key, string hex) => Set(key, (Color)ColorConverter.ConvertFromString(hex));
    static void Set(string key, Color c)
    {
        if (Application.Current.Resources[key] is SolidColorBrush old && old.Color == c) return;   // цвет тот же — окна не перерисовываем
        var b = new SolidColorBrush(c);
        b.Freeze();   // «замороженная» кисть дешевле для всех окон, которые её используют
        Application.Current.Resources[key] = b;
    }
}
