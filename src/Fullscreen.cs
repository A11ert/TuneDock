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
    [DllImport("user32.dll")] static extern uint GetWindowThreadProcessId(IntPtr hwnd, out int pid);

    struct Rect { public int Left, Top, Right, Bottom; }
    struct MonitorInfo { public int Size; public Rect Monitor, Work; public int Flags; }

    static bool presenting;
    static DateTime presentingAt;
    static bool last;   // прошлый ответ
    static IntPtr game; // окно, которое в прошлый раз было на весь экран

    public static bool IsActive() => last = Check();

    static bool Check()
    {
        // У Windows спрашиваем только про режим презентации (4). Сигналы «идёт игра» (2, 3) Windows
        // снимает с опозданием на 2–3 секунды после выхода из игры — поэтому игру определяем сами, ниже.
        // Режим презентации включают руками и редко, а каждый вопрос будит Проводник (десятки мкс его
        // процессора) — спрашиваем раз в секунду, а не при каждой проверке (10 раз в секунду)
        if (Clock.Now - presentingAt >= TimeSpan.FromSeconds(1))
        {
            presentingAt = Clock.Now;
            presenting = SHQueryUserNotificationState(out var state) == 0 && state == 4;
        }
        if (presenting) return true;

        // Игры «в окне без рамки»: активное окно закрывает весь монитор
        var fg = GetForegroundWindow();
        if (fg == IntPtr.Zero || fg == GetShellWindow()) return false;
        // Окно у мыши поверх игры (горячая клавиша, боковая кнопка): пока игра на весь экран, ответ не меняем — иначе мини-плеер
        // и виджет вылезали бы поверх игры, пока окно открыто. Другие наши окна (настройки, YouTube Music) — как обычные:
        // открыли из игры настройки — мини-плеер виден, и изменения в нём сразу видно
        if (fg == LibraryWindow.QuickHandle) return last && Covers(game);
        var cls = new StringBuilder(64);
        GetClassName(fg, cls, 64);
        // рабочий стол и окна Alt+Tab / Win+Tab (Windows 11 и Windows 10) — они тоже на весь экран, но это не игра.
        // Панели задач (основная и на втором мониторе) — тоже «окна-инструменты», но не оверлей: без них ниже ответ «игра»
        // залипал бы, пока панель в фокусе (Win+B / Win+T в игре, игру закрыли с панели)
        if (cls.ToString() is "WorkerW" or "Progman" or "Shell_TrayWnd" or "Shell_SecondaryTrayWnd"
            or "XamlExplorerHostIslandWindow" or "MultitaskingViewFrame") return false;
        // CoreWindow — это и системные панели («Пуск», поиск, эмодзи, быстрые настройки), и окна UWP-программ
        // (Медиаплеер, игры из Store) на весь экран. Системные панели запускаются из папки Windows, программы из Store — из WindowsApps
        if (cls.ToString() == "Windows.UI.Core.CoreWindow" && FromWindows(fg)) return false;

        // окно с заголовком — это обычное окно, не игра
        const int Caption = 0x00C00000;   // WS_CAPTION; -16 = GWL_STYLE
        if ((GetWindowLong(fg, -16) & Caption) == Caption) return false;

        // Прозрачные слои поверх экрана (оверлей NVIDIA и т.п.) тоже без рамки и на весь экран, и иногда на миг
        // становятся активными — виджет из-за этого прятался на полсекунды. У них есть флаг «окно-инструмент»,
        // «не становится активным» или «пропускает клики сквозь себя»; у игр таких флагов нет. -20 = GWL_EXSTYLE
        const int ToolWindow = 0x00000080, ClickThrough = 0x00000020, NoActivate = 0x08000000;
        // Оверлей поверх игры не меняет ответ, пока сама игра ещё на весь экран: без игры виджет не прячется (как раньше),
        // а в игре не вылезает поверх оверлея. Игру закрыли или свернули, а фокус остался на оверлее — снова показываемся
        if ((GetWindowLong(fg, -20) & (ToolWindow | ClickThrough | NoActivate)) != 0) return last && Covers(game);

        if (!Covers(fg)) return false;
        game = fg;
        return true;
    }

    // Рабочий стол (в Windows 11 24H2 и новее — Progman, значки — его дочернее окно; раньше значки жили и в WorkerW).
    // Панель задач — нет: её кнопки срабатывают на отпускании и сами решают, какое окно показать
    public static bool IsDesktop(IntPtr hwnd)
    {
        if (hwnd == IntPtr.Zero) return false;
        if (hwnd == GetShellWindow()) return true;
        var cls = new StringBuilder(64);
        GetClassName(hwnd, cls, 64);
        return cls.ToString() is "Progman" or "WorkerW";
    }

    // На весь экран — окно ровно совпадает с монитором (игры, видео в браузере на весь экран).
    // Обычное развёрнутое окно заходит за края на несколько пикселей рамки — его не считаем
    // (это важно, когда панель задач скрывается сама). Развёрнутость (IsZoomed) не проверяем:
    // браузер, развёрнутый до перехода в полноэкранное видео, остаётся «развёрнутым».
    // Окна уже нет (GetWindowRect не ответит) или оно свёрнуто (стоит на -32000) — не на весь экран
    static bool Covers(IntPtr hwnd)
    {
        var info = new MonitorInfo { Size = Marshal.SizeOf<MonitorInfo>() };
        if (hwnd == IntPtr.Zero || !GetWindowRect(hwnd, out var w) || !GetMonitorInfo(MonitorFromWindow(hwnd, 2), ref info)) return false;
        // игра на другом мониторе нам не мешает: плеер, виджет и уведомление живут на основном мониторе
        if ((info.Flags & 1) == 0) return false;   // MONITORINFOF_PRIMARY
        var m = info.Monitor;
        return Math.Abs(w.Left - m.Left) <= 1 && Math.Abs(w.Top - m.Top) <= 1
            && Math.Abs(w.Right - m.Right) <= 1 && Math.Abs(w.Bottom - m.Bottom) <= 1;
    }

    // путь не узнали — считаем системной панелью, как раньше
    static bool FromWindows(IntPtr hwnd)
    {
        GetWindowThreadProcessId(hwnd, out var pid);
        var path = Volume.ExePath(pid);
        return path == "" || path.StartsWith(Environment.GetFolderPath(Environment.SpecialFolder.Windows) + "\\", StringComparison.OrdinalIgnoreCase);
    }
}
