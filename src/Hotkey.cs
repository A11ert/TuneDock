using System.Runtime.InteropServices;
using System.Windows.Input;
using System.Windows.Interop;
using System.Windows.Threading;

namespace TuneDock;

// Горячая клавиша на всю Windows (по умолчанию Alt+~): открывает окно с плейлистами и кнопками прямо у мыши —
// хоть поверх игры. Сочетание хранится текстом: «Ctrl+Alt+M», «Alt+OemTilde» (последняя часть — имя клавиши WPF), "" — выключено
static class Hotkey
{
    [DllImport("user32.dll")] static extern bool RegisterHotKey(IntPtr hwnd, int id, uint mods, uint vk);
    [DllImport("user32.dll")] static extern bool UnregisterHotKey(IntPtr hwnd, int id);
    const int Id = 1, WmHotkey = 0x0312;
    const uint Alt = 1, Ctrl = 2, Shift = 4, Win = 8, NoRepeat = 0x4000;   // NoRepeat: зажатая клавиша не открывает-закрывает окно без конца

    static HwndSource? window;       // невидимое окно, которому Windows присылает нажатие
    static Action? pressed;
    static string registered = "";   // какое сочетание сейчас за нами
    static bool paused;              // в настройках записывают новое сочетание — старое пока не ловим

    public static bool Taken { get; private set; }   // сочетание уже занято другой программой

    public static void Start(Action onPress)
    {
        pressed = onPress;
        // ParentWindow -3 (HWND_MESSAGE) — окно только для сообщений: его не видно, и в Alt+Tab его нет
        window = new HwndSource(new HwndSourceParameters("TuneDock hotkey") { ParentWindow = new IntPtr(-3), WindowStyle = 0 });
        window.AddHook(Hook);
        Apply();
        Settings.Changed += Apply;
        // После перезапуска старая копия программы ещё может держать сочетание — через 5 с пробуем ещё раз
        if (Taken) new DispatcherTimer(TimeSpan.FromSeconds(5), DispatcherPriority.Background,
            (s, _) => { ((DispatcherTimer)s!).Stop(); Apply(); }, Dispatcher.CurrentDispatcher);
    }

    static IntPtr Hook(IntPtr hwnd, int msg, IntPtr w, IntPtr l, ref bool handled)
    {
        if (msg == WmHotkey && (int)w == Id) { handled = true; pressed?.Invoke(); }
        return IntPtr.Zero;
    }

    public static void Pause(bool on) { paused = on; Apply(); }

    // Занимаем сочетание из настроек (зовётся на каждую смену настроек — если сочетание то же, ничего не делаем)
    static void Apply()
    {
        if (window == null) return;
        var want = paused ? "" : Settings.Current.Hotkey ?? "";   // null — файл настроек правили руками
        if (want == registered) { if (want == "") Taken = false; return; }   // выключили занятое сочетание — «занято» больше не пишем
        if (registered != "") UnregisterHotKey(window.Handle, Id);
        registered = "";
        Taken = false;
        if (Parse(want) is not var (mods, vk)) return;   // выключено (или в файле настроек что-то непонятное)
        if (RegisterHotKey(window.Handle, Id, mods | NoRepeat, vk)) registered = want;
        else Taken = true;   // занято другой программой (или самой Windows) — в настройках так и напишем
    }

    static (uint Mods, uint Vk)? Parse(string s)
    {
        if (s == "") return null;
        uint mods = 0;
        var key = Key.None;
        foreach (var part in s.Split('+'))
            switch (part)
            {
                case "Ctrl": mods |= Ctrl; break;
                case "Alt": mods |= Alt; break;
                case "Shift": mods |= Shift; break;
                case "Win": mods |= Win; break;
                default: if (!Enum.TryParse(part, out key)) return null; break;
            }
        var vk = KeyInterop.VirtualKeyFromKey(key);
        return vk == 0 ? null : (mods, (uint)vk);
    }

    // Клавиша без Ctrl/Alt/Win (Shift не в счёт: Shift+M — это заглавная M). Windows отдаёт её только нам, другим программам — нет
    public static bool Alone(string s) => Parse(s) is { } p && (p.Mods & (Alt | Ctrl | Win)) == 0;

    // Нажатое в настройках сочетание — в текст для файла настроек; null — такую клавишу Windows не зарегистрирует
    public static string? Text(ModifierKeys m, Key k)
    {
        if (KeyInterop.VirtualKeyFromKey(k) == 0) return null;
        var parts = new List<string>();
        if (m.HasFlag(ModifierKeys.Control)) parts.Add("Ctrl");
        if (m.HasFlag(ModifierKeys.Alt)) parts.Add("Alt");
        if (m.HasFlag(ModifierKeys.Shift)) parts.Add("Shift");
        if (m.HasFlag(ModifierKeys.Windows)) parts.Add("Win");
        parts.Add(k.ToString());
        return string.Join("+", parts);
    }

    // Для кнопки в настройках: «Ctrl + Alt + M»; цифры без «D» (в WPF клавиша 5 зовётся D5), знаки — самими знаками.
    // У одной клавиши в WPF бывает два имени (OemTilde = Oem3) — какое даст ToString, не угадать, поэтому оба
    static readonly Dictionary<string, string> Names = new()
    {
        ["OemTilde"] = "~", ["Oem3"] = "~", ["OemMinus"] = "-", ["OemPlus"] = "=",
        ["OemOpenBrackets"] = "[", ["Oem4"] = "[", ["OemCloseBrackets"] = "]", ["Oem6"] = "]",
        ["OemSemicolon"] = ";", ["Oem1"] = ";", ["OemQuotes"] = "'", ["Oem7"] = "'",
        ["OemComma"] = ",", ["OemPeriod"] = ".", ["OemQuestion"] = "/", ["Oem2"] = "/",
        ["OemPipe"] = "\\", ["Oem5"] = "\\", ["OemBackslash"] = "\\", ["Oem102"] = "\\",
        ["Return"] = "Enter", ["Next"] = "PageDown", ["Prior"] = "PageUp", ["Capital"] = "CapsLock", ["Scroll"] = "ScrollLock",
        ["Add"] = "Num +", ["Subtract"] = "Num -", ["Multiply"] = "Num *", ["Divide"] = "Num /", ["Decimal"] = "Num .",
    };

    public static string Show(string s) =>
        string.Join(" + ", s.Split('+').Select(p => Names.TryGetValue(p, out var n) ? n
            : p.Length == 2 && p[0] == 'D' && char.IsDigit(p[1]) ? p[1..] : p));
}
