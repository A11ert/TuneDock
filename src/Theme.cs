using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Media.Imaging;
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
        // Поменяли тему или прозрачность в Windows или наши настройки — перекрашиваемся сразу
        ui.ColorValuesChanged += (_, _) => Application.Current?.Dispatcher.BeginInvoke(Refresh);
        try { ui.AdvancedEffectsEnabledChanged += (_, _) => Application.Current?.Dispatcher.BeginInvoke(Refresh); }
        catch { }   // очень старая Windows без этого события — проверим прозрачность при следующей смене темы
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

        ApplyAccent();

        // Затемнение поверх стекла. «Без эффекта» — сплошной фон
        var tint = (byte)(s.Tint * 255 / 100);
        // Windows 10 и Windows 11 до 22H2 не умеют Mica/Acrylic — под окном было бы голое «стекло», текст не читается.
        // И если в Windows выключены «Эффекты прозрачности», стекло становится глухим серым фоном, а наше затемнение
        // поверх делало окна мутно-серыми. В этих случаях берём обычный сплошной фон
        var solid = s.Backdrop == 3 || !OperatingSystem.IsWindowsVersionAtLeast(10, 0, 22621) || !Transparency();
        var dim = IsLight ? Color.FromArgb(tint, 255, 255, 255) : Color.FromArgb(tint, 0, 0, 0);
        var plain = IsLight ? Color.FromRgb(0xF3, 0xF3, 0xF3) : Color.FromRgb(0x20, 0x20, 0x20);
        Set("Tint", solid ? plain : dim);
        // Для мини-плеера: сплошная подложка (только без стекла) под обложкой и прозрачное затемнение над ней,
        // иначе сплошной Tint закрывает фон из обложки. Без стекла затемнения нет — мини-плеер того же цвета, что и другие окна
        Set("Base", solid ? plain : Colors.Transparent);
        Set("Dim", solid ? Colors.Transparent : dim);

        if (IsLight)
        {
            Set("Fg", "#1A1A1A"); Set("Fg2", "#99000000"); Set("Fg3", "#73000000"); Set("Mono", "#000000");   // Mono — чужой логотип: только чёрный или белый
            Set("Card", "#80FFFFFF"); Set("FieldBg", "#B3FFFFFF");
            Set("Hover", "#14000000"); Set("Track", "#26000000");
        }
        else
        {
            Set("Fg", "#FFFFFF"); Set("Fg2", "#BBFFFFFF"); Set("Fg3", "#80FFFFFF"); Set("Mono", "#FFFFFF");
            Set("Card", "#1AFFFFFF"); Set("FieldBg", "#26FFFFFF");
            Set("Hover", "#33FFFFFF"); Set("Track", "#33FFFFFF");
        }
    }

    static void ApplyAccent()
    {
        var s = Settings.Current;
        // Акцент: цвет Windows, а если в настройках свой цвет или «из обложки» — он
        var a = ui.GetColorValue(IsLight ? UIColorType.AccentDark1 : UIColorType.AccentLight2);
        var accent = Color.FromRgb(a.R, a.G, a.B);
        // Испорченный цвет в settings.json (правили руками) — остаётся цвет Windows, иначе программа не запустится
        try
        {
            // свой цвет — ровно тот, что выбрали (как кружок в настройках), и в светлой теме тоже
            if (s.Accent == FromCover) accent = CoverAccent() ?? accent;   // обложки нет — цвет Windows
            else if (!string.IsNullOrEmpty(s.Accent)) accent = (Color)ColorConverter.ConvertFromString(s.Accent);
        }
        catch { }
        Set("Accent", accent);
        // Текст на кнопке цвета акцента: чёрный на светлом акценте, белый на тёмном
        var bright = 0.299 * accent.R + 0.587 * accent.G + 0.114 * accent.B > 150;
        Set("OnAccent", bright ? Colors.Black : Colors.White);
    }

    // --- Цвет из обложки ---
    public const string FromCover = "cover";   // так он записан в настройке Accent
    static BitmapSource? cover, measured;      // обложка на экране и та, для которой цвет уже посчитан
    static (double Hue, double Sat) tone;

    // На экране другая обложка — кнопки перекрашиваются вместе с ней. Changed не зовём: фон, углы и значок от акцента не зависят
    public static void SetCover(BitmapSource? c)
    {
        if (c == cover) return;
        cover = c;
        if (Settings.Current.Accent == FromCover) ApplyAccent();
    }

    static Color? CoverAccent()
    {
        if (cover == null) return null;
        if (cover != measured) { tone = CoverColor.Tone(cover); measured = cover; }
        return CoverColor.Readable(tone.Hue, tone.Sat, IsLight);
    }

    // Стиль кнопок из настроек (мини-плеер и виджет в панели задач): 0 акцент (как во FluentFlyout), 1 минимальный,
    // 2 мягкий (все в кружках), 3 контур. main — «играть/пауза», lit — включённый повтор/перемешивание
    public static void StyleButton(System.Windows.Controls.Button b, bool main, bool lit)
    {
        var key = Settings.Current.ButtonStyle switch
        {
            1 => "IconButton",                                  // всё простыми значками
            2 => lit ? "AccentButton" : "SoftButton",            // всё в полупрозрачных кружках, включённое — кружок акцента
            3 => main || lit ? "OutlineButton" : "IconButton",   // «играть» и включённое — в кольце акцента
            _ => main || lit ? "AccentButton" : "IconButton"     // «играть» и включённое — круг акцента
        };
        b.Style = (Style)Application.Current.FindResource(key);   // цвет значка задаёт сам стиль: Fg, OnAccent или Accent
        // В минимальном стиле включённое видно только по цвету значка
        if (lit && key == "IconButton") b.SetResourceReference(Control.ForegroundProperty, "Accent");
        else b.ClearValue(Control.ForegroundProperty);
    }

    // Включены ли в Windows «Эффекты прозрачности» (Параметры → Персонализация → Цвета)
    static bool Transparency()
    {
        try { return ui.AdvancedEffectsEnabled; }
        catch { return true; }   // не смогли спросить — считаем, что включены, как у большинства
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
