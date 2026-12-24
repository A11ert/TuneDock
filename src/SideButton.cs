using System.Runtime.InteropServices;
using System.Windows.Threading;

namespace TuneDock;

// Боковая кнопка мыши («назад» или «вперёд») открывает то же окно у мыши, что и горячая клавиша.
// Горячие клавиши Windows (RegisterHotKey) кнопок мыши не знают, поэтому ставим «крючок» на мышь всей системы (WH_MOUSE_LL):
// Windows показывает нам каждое событие мыши раньше, чем его получит программа под курсором.
// Нажатие выбранной кнопки «съедаем» — иначе браузер ушёл бы назад. Но игры, которые читают мышь напрямую (Raw Input),
// всё равно его видят: спрятать от них может только драйвер. Поэтому окно открываем на ОТПУСКАНИЕ — игра успевает
// получить и нажатие, и отпускание, и кнопка у неё не «залипает» нажатой. Кнопку лучше выбрать ту, что в игре не занята.
// Программ, запущенных от администратора, крючок обычной программы не видит — там работает только горячая клавиша.
// Крючок живёт в своём потоке: через него проходит КАЖДОЕ движение мыши (в игре — до 1000 в секунду), и если бы он ждал
// занятое окно программы (отрисовка, загрузка плейлистов), мышь во всей системе подтормаживала бы.
// В настройках выключено — крючка нет совсем
static class SideButton
{
    delegate IntPtr HookProc(int code, IntPtr msg, IntPtr data);
    [DllImport("user32.dll", SetLastError = true)] static extern IntPtr SetWindowsHookEx(int id, HookProc proc, IntPtr module, uint thread);
    [DllImport("user32.dll")] static extern bool UnhookWindowsHookEx(IntPtr hook);
    [DllImport("user32.dll")] static extern IntPtr CallNextHookEx(IntPtr hook, int code, IntPtr msg, IntPtr data);
    [DllImport("user32.dll")] static extern int GetMessage(out Msg m, IntPtr hwnd, uint min, uint max);
    [DllImport("user32.dll")] static extern bool PeekMessage(out Msg m, IntPtr hwnd, uint min, uint max, uint remove);
    [DllImport("user32.dll")] static extern bool PostThreadMessage(uint thread, uint msg, IntPtr w, IntPtr l);
    [DllImport("user32.dll")] static extern UIntPtr SetTimer(IntPtr hwnd, UIntPtr id, uint ms, IntPtr proc);
    [DllImport("kernel32.dll")] static extern uint GetCurrentThreadId();
    [DllImport("kernel32.dll", CharSet = CharSet.Unicode)] static extern IntPtr GetModuleHandle(string? name);

    struct Msg { public IntPtr Hwnd; public uint Message; public IntPtr W, L; public uint Time; public int X, Y; }

    const int MouseLL = 14;                            // WH_MOUSE_LL
    const uint XDown = 0x020B, XUp = 0x020C;           // WM_XBUTTONDOWN / WM_XBUTTONUP
    const uint TimerMsg = 0x0113, Sync = 0x8001;       // WM_TIMER; WM_APP+1 — «поставь или сними крючок по настройке»

    static readonly HookProc proc = OnMouse;   // держим ссылку: иначе сборщик мусора удалит делегат, а Windows вызовет пустоту
    static Dispatcher? ui;
    static Action? pressed;
    static volatile int button;      // 1 — «назад» (XButton1), 2 — «вперёд» (XButton2), 0 — выключено
    static volatile uint threadId;   // поток крючка (0 — ещё не запущен)
    static IntPtr hook;              // трогает только поток крючка

    public static void Start(Action onPress)
    {
        ui = Dispatcher.CurrentDispatcher;
        pressed = onPress;
        Apply();
        Settings.Changed += Apply;
    }

    // Зовётся на каждую смену настроек: кнопку поменяли — просим поток крючка поставить или снять его
    static void Apply()
    {
        var want = Settings.Current.MouseButton is 1 or 2 ? Settings.Current.MouseButton : 0;
        if (want == button) return;
        button = want;
        if (threadId != 0) PostThreadMessage(threadId, Sync, IntPtr.Zero, IntPtr.Zero);
        else if (want != 0)   // первый раз включили — запускаем поток (дальше он живёт до выхода, без крючка ничего не стоит)
            new Thread(Run) { IsBackground = true, Name = "TuneDock side button", Priority = ThreadPriority.Highest }.Start();
    }

    static void Run()
    {
        PeekMessage(out _, IntPtr.Zero, 0, 0, 0);   // создаём очередь сообщений потока — теперь ему можно писать
        threadId = GetCurrentThreadId();             // сначала номер, потом проверка настройки: смену после этого Apply пришлёт сообщением
        Hook();
        // Windows молча снимает крючок, если он хоть раз ответил слишком медленно (компьютер под нагрузкой в игре),
        // и узнать об этом нельзя. Поэтому раз в минуту ставим его заново
        // (и если поставить не дали — пробуем снова тут же, а не ждём, пока кнопку переключат в настройках)
        SetTimer(IntPtr.Zero, UIntPtr.Zero, 60_000, IntPtr.Zero);
        while (GetMessage(out var m, IntPtr.Zero, 0, 0) > 0)
        {
            if (m.Message == TimerMsg) Rehook();
            else if (m.Message == Sync) { if (button == 0) Unhook(); else Hook(); }
        }
    }

    static bool failed;   // прошлая попытка не удалась — в журнал пишем один раз, а не каждую минуту

    static void Hook()
    {
        if (button == 0 || hook != IntPtr.Zero) return;
        hook = SetWindowsHookEx(MouseLL, proc, GetModuleHandle(null), 0);
        var code = Marshal.GetLastWin32Error();
        if (hook != IntPtr.Zero) { failed = false; return; }
        if (failed) return;
        failed = true;   // не дали (так бывает с защитными программами) — запишем почему
        var error = new ApplicationException("Боковая кнопка мыши не работает: Windows не дала поставить крючок на мышь (SetWindowsHookEx WH_MOUSE_LL)",
            new System.ComponentModel.Win32Exception(code));
        ui?.BeginInvoke(() => App.Log(error));
    }

    // Новый крючок ставим раньше, чем снимаем старый, — без мгновения, когда нажатие проскочило бы мимо.
    // Новый не поставился — оставляем старый: если Windows его не сняла, он работает
    static void Rehook()
    {
        if (button == 0) return;
        var old = hook;
        hook = IntPtr.Zero;
        Hook();
        if (hook == IntPtr.Zero) hook = old;
        else if (old != IntPtr.Zero) UnhookWindowsHookEx(old);
    }

    static void Unhook()
    {
        if (hook == IntPtr.Zero) return;
        UnhookWindowsHookEx(hook);
        hook = IntPtr.Zero;
    }

    static int eaten;   // чьё нажатие съели (0 — ничьё): отпускание съедаем только после своего нажатия, иначе у программы кнопка «залипла» бы

    // Самое горячее место: зовётся на каждое событие мыши в системе. Ничего не создаём, отвечаем сразу.
    // (Сборка мусора в программе может задержать ответ на доли миллисекунды — для мыши это незаметно)
    static IntPtr OnMouse(int code, IntPtr msg, IntPtr data)
    {
        if (code >= 0 && (uint)msg is XDown or XUp)
        {
            var which = (int)((uint)Marshal.ReadInt32(data, 8) >> 16);   // mouseData (после точки x, y): в старшей половине — какая кнопка, 1 или 2
            if ((uint)msg == XDown && which == button) { eaten = which; return 1; }   // съели: браузер назад не уйдёт
            if ((uint)msg == XUp && which == eaten)
            {
                eaten = 0;
                if (which == button) ui?.BeginInvoke(pressed!);   // окно — на отпускание (см. начало файла)
                return 1;
            }
        }
        return CallNextHookEx(IntPtr.Zero, code, msg, data);
    }
}
