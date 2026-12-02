using System.IO;
using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Threading;

namespace TuneDock;

public partial class App : Application
{
    static Mutex? single;
    static bool softwareFallback;
    static string? lastErrorText;
    static long lastErrorTick;
    static int suppressedErrors;
    const long ErrorCooldownMs = 10_000;

    public static bool SoftwareRendering =>
        softwareFallback || RenderOptions.ProcessRenderMode == RenderMode.SoftwareOnly;

    protected override void OnStartup(StartupEventArgs e)
    {
        // Программа уже запущена — вторую копию не открываем
        single = new Mutex(true, "TuneDock.SingleInstance", out var first);
        if (!first) { Environment.Exit(0); return; }   // вторая копия: сразу выходим, окна даже не создаются

        // Ошибка в любом окне не должна закрывать программу: записываем её в файл и работаем дальше
        DispatcherUnhandledException += (_, ex) =>
        {
            if (IsRenderFailure(ex.Exception) && !softwareFallback)
            {
                softwareFallback = true;
                RenderOptions.ProcessRenderMode = RenderMode.SoftwareOnly;
                // Откладываем перерисовку из WndProc, чтобы не зайти в UpdateWindowSettings повторно
                Dispatcher.BeginInvoke(DispatcherPriority.Background, RecoverSoftwareRendering);
            }
            LogError(ex.Exception);
            ex.Handled = true;
        };

        Exit += (_, _) => FlushSuppressedErrors();

        Theme.Start();   // цвета должны быть готовы до того, как откроется первое окно
        Loc.Start();     // тексты на выбранном языке — тоже до первого окна
        Autostart.Start();
        base.OnStartup(e);
    }

    static bool IsRenderFailure(Exception? ex)
    {
        for (; ex != null; ex = ex.InnerException)
        {
            if (ex is not (OutOfMemoryException or COMException)) continue;
            var stack = ex.StackTrace ?? "";
            var site = ex.TargetSite?.DeclaringType?.FullName ?? "";
            if (stack.Contains("HwndTarget", StringComparison.Ordinal)
                || stack.Contains("MediaContext", StringComparison.Ordinal)
                || stack.Contains("DUCE.", StringComparison.Ordinal)
                || site.Contains("HwndTarget", StringComparison.Ordinal)
                || site.Contains("MediaContext", StringComparison.Ordinal)
                || (ex is COMException com && unchecked((uint)com.HResult) == 0x88980406))
                return true;
        }
        return false;
    }

    static void RecoverSoftwareRendering()
    {
        if (Current == null) return;
        Theme.NotifyRenderModeChanged();
        foreach (Window w in Current.Windows)
        {
            try
            {
                if (PresentationSource.FromVisual(w) is HwndSource src && src.CompositionTarget != null)
                    src.CompositionTarget.RenderMode = RenderMode.SoftwareOnly;
                if (w is MiniWindow mini) mini.RefreshVisuals();
                else if (w is BarWindow bar) bar.RefreshVisuals();
                w.InvalidateVisual();
                (w.Content as UIElement)?.InvalidateVisual();
            }
            catch { }
        }
    }

    static void LogError(Exception ex)
    {
        try
        {
            var text = ex.ToString();
            var now = Environment.TickCount64;
            if (text == lastErrorText && now - lastErrorTick < ErrorCooldownMs)
            {
                suppressedErrors++;
                return;
            }

            Directory.CreateDirectory(YouTube.Folder);   // на новом компьютере папки ещё нет — без неё ошибка не запишется
            var log = Path.Combine(YouTube.Folder, "error.log");
            // файл не больше ~1 МБ, чтобы повторяющаяся ошибка (например, в таймере) не забила диск
            if (File.Exists(log) && new FileInfo(log).Length >= 1_000_000) return;

            var prefix = suppressedErrors > 0
                ? $"{DateTime.Now} (предыдущая ошибка повторилась ещё {suppressedErrors} раз){Environment.NewLine}"
                : "";
            suppressedErrors = 0;
            lastErrorText = text;
            lastErrorTick = now;
            File.AppendAllText(log, $"{prefix}{DateTime.Now} {text}{Environment.NewLine}{Environment.NewLine}");
        }
        catch { }   // не вышло записать — не страшно
    }

    static void FlushSuppressedErrors()
    {
        if (suppressedErrors <= 0) return;
        try
        {
            var log = Path.Combine(YouTube.Folder, "error.log");
            if (!File.Exists(log) || new FileInfo(log).Length < 1_000_000)
                File.AppendAllText(log, $"{DateTime.Now} (предыдущая ошибка повторилась ещё {suppressedErrors} раз){Environment.NewLine}{Environment.NewLine}");
            suppressedErrors = 0;
        }
        catch { }
    }
}
