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
        if (hwnd != IntPtr.Zero && HwndSource.FromHwnd(hwnd)?.CompositionTarget is { } target)
        {
            target.BackgroundColor = Colors.Transparent;
            if (App.SoftwareRendering) target.RenderMode = RenderMode.SoftwareOnly;
        }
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
        // Номер в настройках -> значение Windows: Mica = 2, Acrylic = 3, Mica Alt = 4, без эффекта = 1.
        // Если прозрачность отключена в Windows, отключаем системный фон, иначе DWM рисует серую заглушку
        var backdrop = !Theme.TransparencyEnabled() || s.Backdrop == 3 ? 1
            : s.Backdrop switch { 0 => 2, 2 => 4, _ => 3 };
        Set(hwnd, Backdrop, backdrop);
        // Скруглённые = 2, слегка = 3, прямые = 1
        Set(hwnd, Corners, s.Corners switch { 1 => 3, 2 => 1, _ => 2 });
        Set(hwnd, DarkMode, Theme.IsLight ? 0 : 1);
    }

    [DllImport("user32.dll")]
    static extern bool SetWindowPos(IntPtr hwnd, IntPtr after, int x, int y, int cx, int cy, uint flags);

    [DllImport("user32.dll", CharSet = CharSet.Unicode)]
    static extern IntPtr FindWindow(string cls, string? title);

    [DllImport("user32.dll")]
    static extern IntPtr GetWindow(IntPtr hwnd, uint cmd);

    // Поднять окно поверх панели задач, только если она действительно перекрыла его или потерян Topmost
    public static void BringToTop(Window w)
    {
        var hwnd = new WindowInteropHelper(w).Handle;
        if (hwnd == IntPtr.Zero) return;
        const int ExStyle = -20, TopmostFlag = 0x0008;   // GWL_EXSTYLE, WS_EX_TOPMOST
        const uint Prev = 3;                              // GW_HWNDPREV
        var needsRaise = (GetWindowLong(hwnd, ExStyle) & TopmostFlag) == 0;
        if (!needsRaise)
        {
            var tray = FindWindow("Shell_TrayWnd", null);
            if (tray != IntPtr.Zero)
            {
                var steps = 0;
                for (var cur = GetWindow(hwnd, Prev); cur != IntPtr.Zero && steps < 512; cur = GetWindow(cur, Prev), steps++)
                {
                    if (cur == tray) { needsRaise = true; break; }
                }
            }
        }
        if (!needsRaise) return;
        SetWindowPos(hwnd, new IntPtr(-1), 0, 0, 0, 0, 0x0001 | 0x0002 | 0x0010 | 0x0200);
    }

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
