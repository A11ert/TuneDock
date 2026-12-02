using System.Diagnostics;
using System.IO;
using System.Windows;
using System.Windows.Interop;   // RenderMode
using System.Windows.Media;

namespace TuneDock;

public partial class App : Application
{
    static Mutex? single;

    // Сюда пишем время перезапусков из-за поломки отрисовки и флаг «рисовать без видеокарты»
    static string RestartsFile => Path.Combine(YouTube.Folder, "render-restarts.txt");
    static string SoftwareFlag => Path.Combine(YouTube.Folder, "software-render");

    protected override void OnStartup(StartupEventArgs e)
    {
        // Программа уже запущена — вторую копию не открываем.
        // Исключение — перезапуск после поломки отрисовки: старая копия вот-вот закроется, ждём её до 5 с
        single = new Mutex(true, "TuneDock.SingleInstance", out var first);
        if (!first && !(e.Args.Contains("--restarted") && WaitForOld()))
        {
            Environment.Exit(0);   // вторая копия: сразу выходим, окна даже не создаются
            return;
        }

        // Видеокарта уже несколько раз ломала отрисовку — рисуем окна процессором (чуть медленнее, зато не ломается).
        // Ставится до первого окна, иначе не подействует
        if (File.Exists(SoftwareFlag)) RenderOptions.ProcessRenderMode = RenderMode.SoftwareOnly;

        // Ошибка в любом окне не должна закрывать программу: записываем её в файл и работаем дальше
        DispatcherUnhandledException += (_, ex) =>
        {
            Log(ex.Exception);
            ex.Handled = true;
            // Но если сломалась сама отрисовка окон (не хватило видеопамяти, сбросился драйвер видеокарты),
            // окна дальше остаются пустыми серыми, а мини-плеер застывает — такое лечится только перезапуском
            if (IsRenderFailure(ex.Exception)) RestartAfterRenderFailure();
        };

        Theme.Start();   // цвета должны быть готовы до того, как откроется первое окно
        Loc.Start();     // тексты на выбранном языке — тоже до первого окна
        Autostart.Start();
        base.OnStartup(e);
    }

    static bool WaitForOld()
    {
        try { return single!.WaitOne(TimeSpan.FromSeconds(5)); }
        catch (AbandonedMutexException) { return true; }   // старая копия закрылась, не отпустив замок — он теперь наш
    }

    static void Log(Exception e)
    {
        try
        {
            Directory.CreateDirectory(YouTube.Folder);   // на новом компьютере папки ещё нет — без неё ошибка не запишется
            var log = Path.Combine(YouTube.Folder, "error.log");
            // файл не больше ~1 МБ, чтобы повторяющаяся ошибка (например, в таймере) не забила диск
            if (!File.Exists(log) || new FileInfo(log).Length < 1_000_000)
                File.AppendAllText(log, DateTime.Now + " " + e + Environment.NewLine + Environment.NewLine);
        }
        catch { }   // не вышло записать — не страшно
    }

    // Поломка отрисовки WPF: нехватка памяти под отрисовку окна (OutOfMemoryException из HwndTarget),
    // падение потока отрисовки (UCEERR_RENDERTHREADFAILURE = 0x88980406) или его вариант
    // «An unspecified error occurred on the render thread» из канала отрисовки (DUCE)
    static bool IsRenderFailure(Exception e) =>
        e is OutOfMemoryException
        || (uint)e.HResult == 0x88980406
        || e.StackTrace?.Contains("System.Windows.Interop.HwndTarget") == true
        || e.StackTrace?.Contains("System.Windows.Media.MediaContext") == true
        || e.StackTrace?.Contains("System.Windows.Media.Composition.DUCE") == true
        || e.Message.Contains("render thread", StringComparison.OrdinalIgnoreCase);

    static bool restarting;

    static void RestartAfterRenderFailure()
    {
        if (restarting) return;
        restarting = true;
        try
        {
            // Запоминаем перезапуски за последние 30 минут: второй раз подряд — дальше рисуем без видеокарты,
            // четвёртый — больше не перезапускаемся (что-то совсем не так, не хотим мигать перезапусками бесконечно)
            var now = DateTime.Now;
            var recent = (File.Exists(RestartsFile) ? File.ReadAllLines(RestartsFile) : Array.Empty<string>())
                .Select(l => long.TryParse(l, out var t) ? new DateTime(t) : DateTime.MinValue)
                .Where(t => now - t < TimeSpan.FromMinutes(30)).ToList();
            if (recent.Count >= 3) return;
            recent.Add(now);
            File.WriteAllLines(RestartsFile, recent.Select(t => t.Ticks.ToString()));
            if (recent.Count >= 2) File.WriteAllText(SoftwareFlag, "");

            // Отпускаем замок «одна копия», запускаем новую копию и сразу закрываемся
            single?.ReleaseMutex();
            Process.Start(new ProcessStartInfo(Environment.ProcessPath!, "--restarted") { UseShellExecute = false });
        }
        catch { return; }   // не вышло запустить новую копию — остаёмся как есть, чем закрыться совсем
        PlayerWindow.Quitting = true;
        Tray.Stop();             // убираем значок у часов, иначе он висел бы, пока не наведёшь мышь
        Environment.Exit(0);     // окна не закрываем по-хорошему: их отрисовка уже сломана
    }
}
