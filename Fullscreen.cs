using System.Runtime.InteropServices;
using System.Text;

namespace TuneDock;

// Открыта ли сейчас игра или видео на весь экран
static class Fullscreen
{
    [DllImport("shell32.dll")] static extern int SHQueryUserNotificationState(out int state);
    [DllImport("user32.dll")] static extern IntPtr GetForegroundWindow();
    [DllImport("user32.dll")] static extern IntPtr GetShellWindow();
    [DllImport("user32.dll")] static extern bool GetWindowRect(IntPtr hwnd, out Rect r);
    [DllImport("user32.dll")] static extern IntPtr MonitorFromWindow(IntPtr hwnd, uint flags);
    [DllImport("user32.dll")] static extern bool GetMonitorInfo(IntPtr monitor, ref MonitorInfo info);
    [DllImport("user32.dll")] static extern int GetWindowLong(IntPtr hwnd, int index);
    [DllImport("user32.dll", CharSet = CharSet.Unicode)] static extern int GetClassName(IntPtr hwnd, StringBuilder name, int max);

    struct Rect { public int Left, Top, Right, Bottom; }
    struct MonitorInfo { public int Size; public Rect Monitor, Work; public int Flags; }

    public static bool IsActive()
    {
        // У Windows спрашиваем только про режим презентации (4). Сигналы «идёт игра» (2, 3) Windows
        // снимает с опозданием на 2–3 секунды после выхода из игры — поэтому игру определяем сами, ниже
        if (SHQueryUserNotificationState(out var state) == 0 && state == 4) return true;

        // Игры «в окне без рамки»: активное окно закрывает весь монитор
        var fg = GetForegroundWindow();
        if (fg == IntPtr.Zero || fg == GetShellWindow()) return false;
        var cls = new StringBuilder(64);
        GetClassName(fg, cls, 64);
        // рабочий стол, окна Alt+Tab / Win+Tab (Windows 11 и Windows 10) и системные панели Windows (эмодзи,
        // экранная клавиатура, «Пуск», поиск — CoreWindow) — они тоже на весь экран, но это не игра
        if (cls.ToString() is "WorkerW" or "Progman" or "XamlExplorerHostIslandWindow" or "MultitaskingViewFrame"
            or "Windows.UI.Core.CoreWindow") return false;

        // окно с заголовком — это обычное окно, не игра
        const int Caption = 0x00C00000;   // WS_CAPTION; -16 = GWL_STYLE
        if ((GetWindowLong(fg, -16) & Caption) == Caption) return false;

        // Прозрачные слои поверх экрана (оверлей NVIDIA и т.п.) тоже без рамки и на весь экран, и иногда на миг
        // становятся активными — виджет из-за этого прятался на полсекунды. У них есть флаг «окно-инструмент»,
        // «не становится активным» или «пропускает клики сквозь себя»; у игр таких флагов нет. -20 = GWL_EXSTYLE
        const int ToolWindow = 0x00000080, ClickThrough = 0x00000020, NoActivate = 0x08000000;
        if ((GetWindowLong(fg, -20) & (ToolWindow | ClickThrough | NoActivate)) != 0) return false;

        // На весь экран — окно ровно совпадает с монитором (игры, видео в браузере на весь экран).
        // Обычное развёрнутое окно заходит за края на несколько пикселей рамки — его не считаем
        // (это важно, когда панель задач скрывается сама). Развёрнутость (IsZoomed) не проверяем:
        // браузер, развёрнутый до перехода в полноэкранное видео, остаётся «развёрнутым»
        var info = new MonitorInfo { Size = Marshal.SizeOf<MonitorInfo>() };
        if (!GetWindowRect(fg, out var w) || !GetMonitorInfo(MonitorFromWindow(fg, 2), ref info)) return false;
        // игра на другом мониторе нам не мешает: плеер, виджет и уведомление живут на основном мониторе
        if ((info.Flags & 1) == 0) return false;   // MONITORINFOF_PRIMARY
        var m = info.Monitor;
        return Math.Abs(w.Left - m.Left) <= 1 && Math.Abs(w.Top - m.Top) <= 1
            && Math.Abs(w.Right - m.Right) <= 1 && Math.Abs(w.Bottom - m.Bottom) <= 1;
    }
}
