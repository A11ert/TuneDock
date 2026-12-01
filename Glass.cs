using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Interop;
using System.Windows.Media;

namespace TuneDock;

// Фон окна Windows 11 (Mica / Acrylic-стекло) и скругление углов — как выбрано в настройках
static class Glass
{
    [DllImport("dwmapi.dll")]
    static extern int DwmSetWindowAttribute(IntPtr hwnd, int attr, ref int value, int size);

    const int DarkMode = 20;      // DWMWA_USE_IMMERSIVE_DARK_MODE
    const int Corners = 33;       // DWMWA_WINDOW_CORNER_PREFERENCE
    const int Backdrop = 38;      // DWMWA_SYSTEMBACKDROP_TYPE

    public static void Apply(Window w)
    {
        var hwnd = new WindowInteropHelper(w).Handle;
        HwndSource.FromHwnd(hwnd).CompositionTarget.BackgroundColor = Colors.Transparent;
        Update(w);

        // Сменилась тема или настройки — обновляем фон и углы
        Action onTheme = () => Update(w);
        Theme.Changed += onTheme;
        w.Closed += (_, _) => Theme.Changed -= onTheme;
    }

    static void Update(Window w)
    {
        var hwnd = new WindowInteropHelper(w).Handle;
        if (hwnd == IntPtr.Zero) return;   // окно ещё не создано — применится в Apply
        var s = Settings.Current;
        // Номер в настройках -> значение Windows: Mica = 2, Acrylic = 3, Mica Alt = 4, без эффекта = 1
        Set(hwnd, Backdrop, s.Backdrop switch { 0 => 2, 2 => 4, 3 => 1, _ => 3 });
        // Скруглённые = 2, слегка = 3, прямые = 1
        Set(hwnd, Corners, s.Corners switch { 1 => 3, 2 => 1, _ => 2 });
        Set(hwnd, DarkMode, Theme.IsLight ? 0 : 1);
    }

    [DllImport("user32.dll")]
    static extern bool SetWindowPos(IntPtr hwnd, IntPtr after, int x, int y, int cx, int cy, uint flags);

    // Поднять окно поверх всех «поверх всех» (панель задач тоже такая и может перекрыть нас)
    public static void BringToTop(Window w) =>
        SetWindowPos(new WindowInteropHelper(w).Handle, new IntPtr(-1), 0, 0, 0, 0, 0x0001 | 0x0002 | 0x0010 | 0x0200);

    [DllImport("user32.dll")]
    static extern int GetWindowLong(IntPtr hwnd, int index);

    [DllImport("user32.dll")]
    static extern int SetWindowLong(IntPtr hwnd, int index, int value);

    // Окно, которое не становится активным при клике (как панель задач)
    public static void NoActivate(Window w)
    {
        var hwnd = new WindowInteropHelper(w).Handle;
        const int ExStyle = -20, NoActivateFlag = 0x08000000;   // GWL_EXSTYLE, WS_EX_NOACTIVATE
        SetWindowLong(hwnd, ExStyle, GetWindowLong(hwnd, ExStyle) | NoActivateFlag);
    }


    static void Set(IntPtr hwnd, int attr, int value) =>
        DwmSetWindowAttribute(hwnd, attr, ref value, sizeof(int));
}
