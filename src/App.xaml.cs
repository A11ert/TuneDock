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
        // Мы — только что скачанная новая версия: встаём на место старой, запускаем себя оттуда и выходим
        if (e.Args is ["--update", var pid, var target])
        {
            try { Updater.Replace(pid, target); }
            catch (Exception ex) { Log(ex); }
            Environment.Exit(0);
            return;
        }

        // Программа уже запущена — вторую копию не открываем.
        // Исключение — перезапуск после поломки отрисовки или падения: старая копия вот-вот закроется, ждём её до 5 с
        var crashed = e.Args.Contains("--crashed");
        single = new Mutex(true, "TuneDock.SingleInstance", out var first);
        if (!first && !((crashed || e.Args.Contains("--restarted")) && WaitForOld()))
        {
            Environment.Exit(0);   // вторая копия: сразу выходим, окна даже не создаются
            return;
        }

        // Сбой внутри самой Windows роняет программу сразу, поймать его нельзя (так бывает в её службе «что играет» —
        // Windows.Media.MediaControl.dll падает в своём фоновом потоке). Просим Windows запустить нас снова после падения
        // (если программа проработала хотя бы минуту). 4 | 8 — не после обновлений и перезагрузки: тогда запустит автозапуск
        RegisterApplicationRestart("--crashed", 4 | 8);
        if (crashed) Log(new ApplicationException("TuneDock упал (подробности — в журнале Windows «Приложение») и Windows запустила его снова"));

        // Видеокарта уже несколько раз ломала отрисовку — рисуем окна процессором (чуть медленнее, зато не ломается).
        // Но драйвер могли починить: через неделю снова пробуем видеокарту. Ставится до первого окна, иначе не подействует
        try { if (File.Exists(SoftwareFlag) && DateTime.Now - File.GetLastWriteTime(SoftwareFlag) < TimeSpan.FromDays(7)) RenderOptions.ProcessRenderMode = RenderMode.SoftwareOnly; }
        catch { }   // не прочитали дату — рисуем видеокартой, как обычно

        // Ошибка в любом окне не должна закрывать программу: записываем её в файл и работаем дальше
        DispatcherUnhandledException += (_, ex) => { ex.Handled = true; OnError(ex.Exception); };
        // Значок у часов и его меню — WinForms: их ошибки идут не сюда, а в своё окно «Unhandled exception… Continue/Quit».
        // Направляем их туда же (обработчик WinForms — на поток, поэтому ставим здесь, на главном)
        System.Windows.Forms.Application.ThreadException += (_, ex) => OnError(ex.Exception);
        // Ошибка в фоновом потоке всё-таки закрывает программу — хотя бы запишем почему
        AppDomain.CurrentDomain.UnhandledException += (_, ex) => Log((Exception)ex.ExceptionObject);

        Theme.Start();   // цвета должны быть готовы до того, как откроется первое окно
        Loc.Start();     // тексты на выбранном языке — тоже до первого окна
        Autostart.Start();
        base.OnStartup(e);
    }

    [System.Runtime.InteropServices.DllImport("kernel32.dll", CharSet = System.Runtime.InteropServices.CharSet.Unicode)]
    static extern int RegisterApplicationRestart(string args, int flags);

    static bool WaitForOld()
    {
        try { return single!.WaitOne(TimeSpan.FromSeconds(5)); }
        catch (AbandonedMutexException) { return true; }   // старая копия закрылась, не отпустив замок — он теперь наш
    }

    static string? lastError;
    static DateTime lastWrite;   // по Clock.Now
    static int repeats;

    internal static void Log(Exception e)
    {
        try
        {
            // Одна и та же ошибка подряд (например, в таймере много раз в секунду) — пишем не чаще раза в минуту, со счётчиком
            var text = e.ToString();
            if (text == lastError && Clock.Now - lastWrite < TimeSpan.FromMinutes(1)) { repeats++; return; }

            Directory.CreateDirectory(YouTube.Folder);   // на новом компьютере папки ещё нет — без неё ошибка не запишется
            var log = Path.Combine(YouTube.Folder, "error.log");
            // Файл не больше ~1 МБ: старый уходит в error.log.old, новые ошибки пишутся дальше (раньше после 1 МБ не писалось ничего, навсегда)
            if (File.Exists(log) && new FileInfo(log).Length >= 1_000_000) File.Move(log, log + ".old", true);
            var note = repeats > 0 ? $"(предыдущая ошибка повторилась ещё {repeats} раз){Environment.NewLine}" : "";
            File.AppendAllText(log, note + DateTime.Now + " " + text + Environment.NewLine + Environment.NewLine);
            lastError = text; lastWrite = Clock.Now; repeats = 0;
        }
        catch { }   // не вышло записать — не страшно
    }

    static void OnError(Exception e)
    {
        Log(e);
        // Но если сломалась сама отрисовка окон (не хватило видеопамяти, сбросился драйвер видеокарты),
        // окна дальше остаются пустыми серыми, а мини-плеер застывает — такое лечится только перезапуском
        if (IsRenderFailure(e)) RestartAfterRenderFailure();
    }

    // Поломка отрисовки WPF: нехватка памяти под отрисовку окна (OutOfMemoryException из HwndTarget),
    // коды движка отрисовки (UCEERR_/WGXERR_/MILERR_ = 0x88980xxx; 0x88982Fxx — это ошибки картинок WIC, не они),
    // падение потока отрисовки «An unspecified error occurred on the render thread» (его бросает сам MediaContext;
    // на русской Windows текст переведён, поэтому смотрим, кто бросил) или ошибка канала отрисовки (DUCE).
    // Просто HwndTarget/MediaContext в стеке не годятся: через них WPF вызывает Loaded, SizeChanged и кадры анимации —
    // обычная ошибка в нашем обработчике перезапускала программу (музыка останавливалась) и включала рисование без видеокарты
    static bool IsRenderFailure(Exception e) =>
        e is OutOfMemoryException
        || ((uint)e.HResult & 0xFFFFF000) == 0x88980000
        || e.TargetSite?.DeclaringType?.FullName == "System.Windows.Media.MediaContext"
        || e.StackTrace?.Contains("System.Windows.Media.Composition.DUCE") == true
        || (e is System.Runtime.InteropServices.ExternalException
            && e.StackTrace?.Contains("System.Windows.Interop.HwndTarget") == true);

    static bool restarting;

    static void RestartAfterRenderFailure()
    {
        if (restarting) return;
        restarting = true;
        try
        {
            // Запоминаем перезапуски за последние 30 минут: второй раз подряд — дальше рисуем без видеокарты,
            // четвёртый — больше не перезапускаемся (что-то совсем не так, не хотим мигать перезапусками бесконечно)
            // Время по UTC: смена пояса или зимнего времени его не двигает. Записи «из будущего» (часы перевели назад) отбрасываем,
            // иначе они часами считались бы свежими: флаг «без видеокарты» с первой же поломки или вовсе без перезапуска.
            // Clock.Now тут не годится: он обнуляется при перезагрузке, а файл её переживает
            var now = DateTime.UtcNow;
            var recent = (File.Exists(RestartsFile) ? File.ReadAllLines(RestartsFile) : Array.Empty<string>())
                .Select(l => long.TryParse(l, out var t) ? new DateTime(t) : DateTime.MinValue)
                .Where(t => t <= now && now - t < TimeSpan.FromMinutes(30)).ToList();
            if (recent.Count >= 3) return;
            recent.Add(now);
            File.WriteAllLines(RestartsFile, recent.Select(t => t.Ticks.ToString()));
            // Флаг уже был (видеокарта ломалась и раньше) — хватает одного раза: лишний перезапуск оборвал бы музыку ещё раз
            if (recent.Count >= 2 || File.Exists(SoftwareFlag)) File.WriteAllText(SoftwareFlag, "");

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
