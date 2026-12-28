using System.Diagnostics;
using System.IO;
using System.IO.Compression;
using System.Net.Http;
using System.Security.Cryptography;

namespace TuneDock;

// Кнопка «Обновить»: скачиваем архив с GitHub, сверяем контрольную сумму и достаём из него новую программу
// рядом со старой («TuneDock.new.exe»). Заменить файл работающей программы Windows не даёт, поэтому меняет его новая копия:
// ждёт, пока старая закроется, копирует себя на её место, запускает её оттуда и выходит.
// Что-то пошло не так — остаётся старая версия; можно нажать ещё раз или скачать самому
static class Updater
{
    public static int Percent { get; private set; } = -1;   // сколько скачано; -1 — сейчас не обновляемся
    public static bool Failed { get; private set; } = Environment.GetCommandLineArgs().Contains("--update-failed");
    public static event Action? Changed;                    // Percent или Failed поменялись (в UI-потоке)

    static string Exe => Environment.ProcessPath!;
    static string Fresh(string exe) => Path.ChangeExtension(exe, ".new.exe");   // новая программа
    static string Zip(string exe) => Path.ChangeExtension(exe, ".new.zip");     // скачанный архив
    static string Copy(string exe) => Path.ChangeExtension(exe, ".new.tmp");    // новая программа, пока копируется на место старой

    // Запустили прямо из архива (Windows распаковала во временную папку) — обновлять такую копию нет смысла
    public static bool Possible => !Exe.StartsWith(Path.GetTempPath(), StringComparison.OrdinalIgnoreCase);

    // exit — закрыть программу, когда новая копия уже запущена и ждёт
    public static async void Run(string url, string sha256, Version version, Action exit)
    {
        if (Percent >= 0) return;
        Failed = false;
        Show(0);
        var fresh = Fresh(Exe);
        try
        {
            var progress = new Progress<int>(p => { if (Percent >= 0) Show(p); });
            await Task.Run(() => Download(url, sha256, version, fresh, progress));
            Process.Start(new ProcessStartInfo(fresh) { ArgumentList = { "--update", Environment.ProcessId.ToString(), Exe } })!.Dispose();
        }
        catch (Exception e)   // нет интернета, не та сумма, в папку нельзя писать, антивирус не дал запустить
        {
            App.Log(e);
            Delete(fresh);
            Failed = true;
            Show(-1);
            return;
        }
        exit();
    }

    static void Show(int percent)
    {
        Percent = percent;
        Changed?.Invoke();
    }

    static async Task Download(string url, string sha256, Version version, string fresh, IProgress<int> progress)
    {
        // Архив удалится сам, как только закроем (даже если программа упадёт). Начинаем с него: если в папку нельзя писать, узнаем сразу
        using var zip = new FileStream(Zip(Exe), FileMode.Create, FileAccess.ReadWrite, FileShare.None, 1 << 16, FileOptions.DeleteOnClose);
        using var http = new HttpClient();
        http.DefaultRequestHeaders.UserAgent.ParseAdd($"TuneDock/{Updates.Current}");
        using var stalled = new CancellationTokenSource();   // 30 с ничего не приходит — связь пропала
        stalled.CancelAfter(TimeSpan.FromSeconds(30));
        using var response = await http.GetAsync(url, HttpCompletionOption.ResponseHeadersRead, stalled.Token);
        response.EnsureSuccessStatusCode();
        var total = response.Content.Headers.ContentLength ?? 0;
        using var body = await response.Content.ReadAsStreamAsync(stalled.Token);
        var buffer = new byte[1 << 16];
        for (int n, shown = 0; (n = await body.ReadAsync(buffer, stalled.Token)) > 0;)
        {
            stalled.CancelAfter(TimeSpan.FromSeconds(30));
            zip.Write(buffer, 0, n);
            var p = total > 0 ? (int)Math.Min(99, zip.Length * 100 / total) : 0;
            if (p != shown) progress.Report(shown = p);
        }

        zip.Position = 0;
        var sum = Convert.ToHexString(SHA256.HashData(zip));
        if (!sum.Equals(sha256, StringComparison.OrdinalIgnoreCase)) throw new InvalidDataException($"Архив скачался с ошибкой: {sum} вместо {sha256}");

        using var archive = new ZipArchive(zip, ZipArchiveMode.Read);
        var exe = archive.GetEntry("TuneDock.exe") ?? throw new InvalidDataException("В архиве нет TuneDock.exe");
        exe.ExtractToFile(fresh, overwrite: true);
        // В архив по ошибке положили не ту версию — не ставим: после перезапуска программа снова предлагала бы обновиться
        var got = FileVersionInfo.GetVersionInfo(fresh);
        if (new Version(got.FileMajorPart, got.FileMinorPart, got.FileBuildPart) != version) throw new InvalidDataException($"В архиве версия {got.FileVersion}, а не {version}");
    }

    // Новая копия, запущенная с «--update <номер старого процесса> <куда себя поставить>»
    public static void Replace(string pid, string target)
    {
        if (!Fresh(target).Equals(Exe, StringComparison.OrdinalIgnoreCase)) return;   // нас запустили не мы
        try
        {
            using var old = Process.GetProcessById(int.Parse(pid));
            if (!old.WaitForExit(30_000)) return;   // старая не закрылась — пусть работает дальше
        }
        catch (ArgumentException) { }   // уже закрылась

        // Сначала копия рядом, потом мгновенная подмена: выключат компьютер посередине — старая программа цела.
        // Антивирус может несколько секунд держать файл — пробуем до 10 с
        var (copy, done) = (Copy(target), false);
        for (var i = 1; i <= 20 && !done; i++)
        {
            try { File.Copy(Exe, copy, true); File.Move(copy, target, true); done = true; }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException)
            {
                if (i == 20) App.Log(e);
                Thread.Sleep(500);
            }
        }
        if (!done) Delete(copy);
        Process.Start(target, done ? "--restarted" : "--restarted --update-failed").Dispose();
    }

    // После обновления рядом остаётся «TuneDock.new.exe» — убираем (он закрывается через мгновение после нашего запуска).
    // Архив и недописанная копия остаются, только если компьютер выключился посередине
    public static async void Clean()
    {
        for (var i = 0; i < 10 && Percent < 0; i++)
        {
            var left = new[] { Fresh(Exe), Zip(Exe), Copy(Exe) }.Where(File.Exists).ToList();
            if (left.Count == 0) return;
            left.ForEach(Delete);
            await Task.Delay(1000);
        }
    }

    static void Delete(string file)
    {
        try { File.Delete(file); }
        catch { }   // ещё занят — удалим при следующем запуске
    }
}
