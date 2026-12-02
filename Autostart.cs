using System.IO;
using Microsoft.Win32;

namespace TuneDock;

// Запуск вместе с Windows: запись в HKCU\...\Run (как у большинства программ; видна в Диспетчере задач → Автозагрузка)
static class Autostart
{
    const string RunKey = @"Software\Microsoft\Windows\CurrentVersion\Run";
    const string Name = "TuneDock";

    // Привести запись в порядок по настройке. Вызывается при запуске (программу могли перенести в другую папку)
    // и при каждой смене настроек
    public static void Apply()
    {
        try
        {
            var exe = Environment.ProcessPath;
            // Запустили прямо из архива (Windows распаковала во временную папку) — такой путь скоро пропадёт, не записываем
            if (exe == null || exe.StartsWith(Path.GetTempPath(), StringComparison.OrdinalIgnoreCase)) return;
            using var key = Registry.CurrentUser.CreateSubKey(RunKey);
            var command = $"\"{exe}\"";
            if (Settings.Current.Autostart)
            {
                if (key.GetValue(Name) as string != command) key.SetValue(Name, command);
            }
            else if (key.GetValue(Name) != null)
            {
                key.DeleteValue(Name, false);
                // Выключили у нас — убираем и запрет из «Автозагрузки» Windows, иначе после повторного включения она так и не запустит
                using var approved = Registry.CurrentUser.OpenSubKey(@"Software\Microsoft\Windows\CurrentVersion\Explorer\StartupApproved\Run", true);
                approved?.DeleteValue(Name, false);
            }
        }
        catch { }   // реестр недоступен (политика компьютера) — программа работает и без автозапуска
    }

    public static void Start()
    {
        Apply();
        Settings.Changed += Apply;
    }
}
