using System.IO;
using System.Text.Json;
using System.Windows;
using System.Windows.Threading;

namespace TuneDock;

// Все настройки программы. Числа — это номер варианта в окне настроек (0, 1, 2...)
public class AppSettings
{
    // Внешний вид
    public int Theme { get; set; } = 0;        // 0 как в Windows, 1 светлая, 2 тёмная
    public int Backdrop { get; set; } = 1;     // 0 Mica, 1 Acrylic (стекло), 2 Mica Alt, 3 без эффекта
    public int Tint { get; set; } = 20;        // затемнение фона, %
    public string Accent { get; set; } = "";   // "" — цвет Windows, "cover" — из обложки песни, иначе #RRGGBB
    public int Corners { get; set; } = 0;      // 0 скруглённые, 1 слегка, 2 прямые
    public int Size { get; set; } = 1;         // 0 компактный, 1 обычный, 2 крупный
    public int AnimSpeed { get; set; } = 2;    // 0 выкл, 1 быстро, 2 обычно, 3 медленно

    // Мини-плеер
    public bool ShowSeekbar { get; set; } = true;
    public bool ShowRepeatShuffle { get; set; } = true;
    public bool Equalizer { get; set; } = true;
    public bool Marquee { get; set; } = true;
    public bool ShowLyrics { get; set; }   // текст песни над плеером (текст ищется на lrclib.net — поэтому по умолчанию выключено)
    public int MiniBackground { get; set; } = 1;   // фон из обложки: 0 нет, 1-3 — стили как во FluentFlyout
    public int ButtonStyle { get; set; } = 0;      // кнопки: 0 акцент, 1 минимальный, 2 мягкий (в кружках), 3 контур

    // Виджет в панели задач
    public int TaskbarPosition { get; set; } = 2;     // 0 слева, 1 по центру, 2 у часов, 3 где отпустил
    public bool TaskbarControls { get; set; } = true; // кнопки назад/играть/вперёд
    public bool TaskbarBlur { get; set; } = true;     // размытая обложка как фон
    public int TaskbarEdges { get; set; } = 0;        // края: 0 мягкие (фон плавно сходит на нет), 1 чёткие
    public bool TaskbarProgress { get; set; } = true; // полоска внизу: сколько песни уже проиграло

    // Уведомление о смене трека
    public bool ToastEnabled { get; set; } = true;
    public int ToastPosition { get; set; } = 1;   // 0 снизу слева, 1 снизу по центру, 2 снизу справа, 3-5 то же сверху
    public int ToastSeconds { get; set; } = 3;

    // Поведение
    public bool HideInFullscreen { get; set; } = true;
    public bool Autostart { get; set; } = true;   // запускать вместе с Windows
    public string Language { get; set; } = "en";   // "en" английский (по умолчанию), "ru" русский
    // Окно у мыши (хоть в игре); "" — выключено. Alt+~ (клавиша Ё): Ctrl+Alt+буквы часто заняты (IntelliJ, утилиты видеокарт и звука)
    public string Hotkey { get; set; } = "Alt+OemTilde";
    public int MouseButton { get; set; } = 0;   // то же окно по боковой кнопке мыши: 0 нет, 1 «назад», 2 «вперёд»
    public bool CheckUpdates { get; set; } = true;   // раз в день спрашивать у GitHub, нет ли новой версии
    public string UpdateNotified { get; set; } = ""; // о какой версии уже было уведомление (каждая — один раз)

    // Какой сервис играет в программе и показан в «Моей музыке»: false — YouTube Music, true — Spotify (сайт open.spotify.com в WebView2,
    // неофициально, ~600 МБ памяти). Работает только один: второй закрывается, его вход сохраняется
    public bool SpotifyPlayer { get; set; }
}

static class Settings
{
    static readonly string File_ = Path.Combine(YouTube.Folder, "settings.json");

    public static AppSettings Current { get; private set; } = Load();

    // Что-то поменяли в окне настроек — все окна перерисовываются
    public static event Action? Changed;

    // Поменять одну настройку по имени (окно настроек так проще: имя лежит прямо в XAML)
    public static void Set(string name, object value)
    {
        var prop = typeof(AppSettings).GetProperty(name)!;
        prop.SetValue(Current, Convert.ChangeType(value, prop.PropertyType));
        Save();
        Changed?.Invoke();
    }

    public static object Get(string name) => typeof(AppSettings).GetProperty(name)!.GetValue(Current)!;

    static AppSettings Load()
    {
        try { return JsonSerializer.Deserialize<AppSettings>(File.ReadAllText(File_)) ?? new(); }
        catch (JsonException e) { App.Log(e); return new(); }   // файл испорчен (например, питание пропало сразу после записи) — сброс должен быть виден в error.log
        catch { return new(); }   // первый запуск — всё по умолчанию
    }

    // Ползунок оттенка зовёт Set на каждом шаге (до 80 раз за одно движение), а запись с доведением до диска на медленном
    // диске — десятки мс в UI-потоке: ползунок и анимации дёргались. Поэтому пишем, когда настройки 0,4 с не менялись,
    // а при выходе — сразу, если что-то ещё не записано
    static DispatcherTimer? saveLater;

    static void Save()
    {
        if (saveLater == null)
        {
            saveLater = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(400) };
            saveLater.Tick += (_, _) => SaveNow();
            Application.Current.Exit += (_, _) => { if (saveLater.IsEnabled) SaveNow(); };
        }
        saveLater.Stop();   // ещё двигают — откладываем
        saveLater.Start();
    }

    // Не смогли записать (файл занят, диск полон) — настройка всё равно действует до перезапуска
    static void SaveNow()
    {
        saveLater!.Stop();
        Cache.SafeWrite(File_, JsonSerializer.Serialize(Current));
    }
}
