using System.IO;
using System.Windows;

namespace TuneDock;

public partial class App : Application
{
    static Mutex? single;

    protected override void OnStartup(StartupEventArgs e)
    {
        // Программа уже запущена — вторую копию не открываем
        single = new Mutex(true, "TuneDock.SingleInstance", out var first);
        if (!first) { Environment.Exit(0); return; }   // вторая копия: сразу выходим, окна даже не создаются

        // Ошибка в любом окне не должна закрывать программу: записываем её в файл и работаем дальше
        DispatcherUnhandledException += (_, ex) =>
        {
            try
            {
                Directory.CreateDirectory(YouTube.Folder);   // на новом компьютере папки ещё нет — без неё ошибка не запишется
                var log = Path.Combine(YouTube.Folder, "error.log");
                // файл не больше ~1 МБ, чтобы повторяющаяся ошибка (например, в таймере) не забила диск
                if (!File.Exists(log) || new FileInfo(log).Length < 1_000_000)
                    File.AppendAllText(log, DateTime.Now + " " + ex.Exception + Environment.NewLine + Environment.NewLine);
            }
            catch { }   // не вышло записать — не страшно
            ex.Handled = true;
        };

        Theme.Start();   // цвета должны быть готовы до того, как откроется первое окно
        Loc.Start();     // тексты на выбранном языке — тоже до первого окна
        Autostart.Start();
        base.OnStartup(e);
    }
}
