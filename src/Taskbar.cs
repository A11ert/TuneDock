using System.Runtime.InteropServices;
using System.Windows;

namespace TuneDock;

// Панель задач Windows внизу главного экрана: где она прямо сейчас (в единицах WPF).
// Обычная отнимает место у рабочей области — по ней и считаем. Та, что «скрывается автоматически», места не отнимает:
// смотрим, где само её окно. Спрятанное, оно съезжает вниз, и на экране остаётся полоска в пару пикселей
static class Taskbar
{
    [DllImport("user32.dll", CharSet = CharSet.Unicode)] static extern IntPtr FindWindow(string cls, string? title);
    [DllImport("user32.dll")] static extern bool GetWindowRect(IntPtr hwnd, out Rect r);
    [DllImport("user32.dll")] static extern bool IsWindowVisible(IntPtr hwnd);
    [DllImport("user32.dll")] static extern uint GetDpiForSystem();
    struct Rect { public int Left, Top, Right, Bottom; }

    static string cls = "Shell_TrayWnd";
    public static IntPtr Window => FindWindow(cls, null);   // не запоминаем: Проводник может перезапуститься
    public static double Scale => GetDpiForSystem() / 96.0;   // пиксели экрана в одной единице WPF

    // Height 0 — внизу панели нет (она сверху, сбоку, спрятана другой программой или Проводник перезапускается).
    // Hides — скрывается сама; Hidden — сейчас спрятана
    public static (double Top, double Height, bool Hides, bool Hidden) Now()
    {
        double screen = SystemParameters.PrimaryScreenHeight, work = SystemParameters.WorkArea.Bottom;
        var byWork = screen - work > 20 ? (work, screen - work, false, false) : (screen, 0, false, false);
        var hwnd = Window;
        if (!IsWindowVisible(hwnd) || !GetWindowRect(hwnd, out var r)) return byWork;
        double top = r.Top / Scale, height = (r.Bottom - r.Top) / Scale;
        if (r.Right - r.Left <= r.Bottom - r.Top || top < screen / 2) return byWork;   // сбоку или сверху
        // Автоскрытие только что включили: панель уже уехала, а место на экране Windows освобождает лишь через секунду-две —
        // верим самой панели, иначе виджет всё это время висел бы один на пустой полосе
        if (screen - work > 20 && top <= work + 1) return byWork;
        return (top, height, true, screen - top <= 4);
    }

    public static double Height => Now().Height;
}
