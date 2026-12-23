using System.IO;
using NAudio.CoreAudioApi;

namespace TuneDock;

// Громкость: общая громкость Windows (как ползунок у часов) и громкость только музыки (как в микшере громкости)
static class Volume
{
    static MMDeviceEnumerator? devices;   // один «перечислитель» устройств на всю программу

    // Устройство берём каждый раз заново (вдруг подключили наушники), но сразу освобождаем —
    // иначе каждое чтение громкости оставляло бы в памяти COM-объекты до сборки мусора.
    // Нет устройства вывода (всё отключено, RDP) — NAudio кидает COMException, тогда отдаём запасное значение
    static T Use<T>(Func<MMDevice, T> f, T fallback)
    {
        try
        {
            devices ??= new MMDeviceEnumerator();
            using var d = devices.GetDefaultAudioEndpoint(DataFlow.Render, Role.Multimedia);
            return f(d);
        }
        catch { return fallback; }
    }

    // Громкость и «выключен ли звук» одним запросом к звуковой службе
    public static (float Level, bool Muted) Read() =>
        Use(d => (d.AudioEndpointVolume.MasterVolumeLevelScalar, d.AudioEndpointVolume.Mute), (0f, true));

    // Поставить громкость и сразу включить звук — тоже одним запросом
    public static void SetLevel(float v) => Use(d =>
    {
        var e = d.AudioEndpointVolume;
        e.MasterVolumeLevelScalar = Math.Clamp(v, 0f, 1f);
        if (e.Mute) e.Mute = false;
        return 0;
    }, 0);

    // Переключить «без звука» одним запросом
    public static void ToggleMute() => Use(d => d.AudioEndpointVolume.Mute = !d.AudioEndpointVolume.Mute, false);

    // --- Громкость только музыки ---
    // Это звук программы, которая сейчас играет (браузер, приложение Spotify, встроенные YouTube Music или Spotify), — тот же ползунок,
    // что в «Микшере громкости» Windows. Игры, Discord и остальное не трогаем.
    // Вызывать только из UI-потока: процессы встроенных плееров спрашиваем у WebView2

    // Громкость музыки и «выключена ли»; null — не нашли звук играющей программы (ничего не играет или плеер незнакомый)
    public static (float Level, bool Muted)? ReadMusic() => Use(d =>
    {
        (float, bool)? result = null;
        ForMusic(d, v => result ??= (v.Volume, v.Mute), all: false);
        return result;
    }, null);

    // Поставить громкость музыки (и включить её звук, если был выключен)
    public static void SetMusic(float v) => Use(d =>
    {
        ForMusic(d, s => { s.Volume = Math.Clamp(v, 0f, 1f); if (s.Mute) s.Mute = false; });
        return 0;
    }, 0);

    public static void ToggleMusicMute() => Use(d =>
    {
        bool? mute = null;   // у всех сессий программы ставим одно и то же — по первой
        ForMusic(d, s => { mute ??= !s.Mute; s.Mute = mute.Value; });
        return 0;
    }, 0);

    // --- Колесо мыши ---
    // Щелчок колеса — 2%, как у ползунка громкости Windows. Меняем громкость музыки (игра и Discord не тише),
    // а если звук играющей программы не нашли — общую. Возвращает, что поменяли и сколько стало, в %
    static int wheelRest;                           // тачпад шлёт много мелких шагов вместо щелчков по 120 — копим их
    static (bool Music, int Percent)? wheeled;      // пока крутят, громкость помним сами: не спрашиваем Windows на каждый шаг
    static DateTime wheelAt;

    public static (bool Music, int Percent)? Wheel(int delta)
    {
        wheelRest += delta;
        var steps = wheelRest / 60;   // 1% на каждые 60 — 2% на щелчок
        wheelRest -= steps * 60;
        if (steps == 0) return null;
        // Секунду не крутили — громкость могли поменять чем-то другим: читаем заново
        if (wheeled == null || Clock.Now - wheelAt > TimeSpan.FromSeconds(1))
            wheeled = ReadMusic() is var (music, _) ? (true, (int)Math.Round(music * 100)) : (false, (int)Math.Round(Read().Level * 100));
        wheelAt = Clock.Now;
        var (isMusic, was) = wheeled.Value;
        var now = Math.Clamp(was + steps, 0, 100);
        if (isMusic) SetMusic(now / 100f); else SetLevel(now / 100f);   // заодно включают звук, если был выключен (как ползунки)
        return wheeled = (isMusic, now);
    }

    // Все звуковые сессии играющей программы (у браузера их бывает несколько).
    // Сначала устройство по умолчанию, потом остальные: в Windows звук программы можно отправить на другое устройство
    // (Параметры → Звук → Микшер громкости). Порядок важен — громкость и «выключена ли» читаем по первой сессии,
    // и старая сессия программы на другом устройстве не должна перебить настоящую
    static void ForMusic(MMDevice def, Action<SimpleAudioVolume> act, bool all = true)
    {
        var source = Media.Source;
        if (string.IsNullOrEmpty(source)) return;
        // у WebView2 спрашиваем один раз, а не на каждое устройство. У встроенных плееров свои процессы — двигаем только того, что играет
        var embedded = Media.IsSpotify ? SpotifyWindow.ProcessIds() : Media.IsEmbedded ? PlayerWindow.ProcessIds() : null;

        // true — нашли на устройстве хоть одну сессию музыки
        bool On(MMDevice d)
        {
            var found = false;
            var sessions = d.AudioSessionManager.Sessions;   // устройство (и его менеджер сессий) каждый раз новое — свежий список сессий менеджер собирает сам при создании
            for (int i = 0; i < sessions.Count; i++)
            {
                using var s = sessions[i];
                if (s.IsSystemSoundsSession) continue;
                var pid = (int)s.GetProcessID;
                if (embedded != null ? embedded.Contains(pid) : IsMusicApp(pid, source))
                {
                    act(s.SimpleAudioVolume);
                    found = true;
                }
            }
            return found;
        }

        if (On(def) && !all) return;   // читаем громкость: на устройстве по умолчанию нашли — остальные не обходим (таймер 2 раза в секунду)
        foreach (var d in devices!.EnumerateAudioEndPoints(DataFlow.Render, DeviceState.Active))
            using (d) if (d.ID != def.ID)   // каждое устройство сразу освобождаем, как в Use
                try { On(d); } catch { }    // сбой чужого устройства (наушники только что отключили) не отменяет то, что уже нашли на основном
    }

    // Принадлежит ли процесс программе, которую Windows назвала источником музыки (SourceAppUserModelId):
    //  "Spotify.exe" → spotify.exe; "MSEdge" → msedge.exe; "Chrome" и "Chrome._crx_…" → chrome.exe;
    //  16 шестнадцатеричных знаков → Firefox и браузеры на его основе; "Пакет_издатель!App" → программа из Microsoft Store
    static bool IsMusicApp(int pid, string source)
    {
        var path = ExePath(pid);
        if (path == "") return false;   // процесс уже закрылся или нет доступа к нему
        var name = Path.GetFileNameWithoutExtension(path);
        var src = source.EndsWith(".exe", StringComparison.OrdinalIgnoreCase) ? source[..^4] : source;
        if (string.Equals(name, src, StringComparison.OrdinalIgnoreCase)) return true;
        if (string.Equals(name, src.Split('.')[0], StringComparison.OrdinalIgnoreCase)) return true;   // Chrome._crx_… — приложение-сайт из Chrome/Edge (или другой профиль)
        if (src.Length == 16 && src.All(Uri.IsHexDigit))   // браузеры на движке Firefox тоже называются хэшем папки установки
            return name.ToLowerInvariant() is "firefox" or "zen" or "librewolf" or "floorp" or "waterfox" or "mullvadbrowser";

        var bang = src.IndexOf('!');
        var family = bang > 0 ? src[..bang] : "";
        var us = family.LastIndexOf('_');
        // программа из Store лежит в папке WindowsApps\Пакет_версия_..._издатель
        return us > 0
            && path.Contains(family[..us], StringComparison.OrdinalIgnoreCase)
            && path.Contains(family[(us + 1)..], StringComparison.OrdinalIgnoreCase);
    }

    // Путь к exe процесса. Ползунок обновляется 2 раза в секунду, поэтому пути запоминаем
    // (Process.ProcessName каждый раз перебирает все процессы системы — это дорого); раз в минуту забываем,
    // чтобы номер закрытого процесса, доставшийся новому, не путал программы.
    // Только из UI-потока: память путей — обычный Dictionary (Fullscreen.IsActive из MiniWindow.Tick и громкость
    // из LibraryWindow оба работают в UI-потоке)
    static readonly Dictionary<int, string> paths = new();
    static DateTime pathsSince = Clock.Now;

    internal static string ExePath(int pid)
    {
        if (Clock.Now - pathsSince > TimeSpan.FromMinutes(1)) { paths.Clear(); pathsSince = Clock.Now; }
        if (paths.TryGetValue(pid, out var known)) return known;
        var path = "";
        var h = OpenProcess(0x1000, false, pid);   // PROCESS_QUERY_LIMITED_INFORMATION — хватает даже для чужих процессов
        if (h != IntPtr.Zero)
        {
            var buf = new System.Text.StringBuilder(1024);
            int size = buf.Capacity;
            if (QueryFullProcessImageName(h, 0, buf, ref size)) path = buf.ToString();
            CloseHandle(h);
        }
        if (path != "") paths[pid] = path;   // не получилось — не запоминаем, попробуем в следующий раз
        return path;
    }

    [System.Runtime.InteropServices.DllImport("kernel32.dll")] static extern IntPtr OpenProcess(int access, bool inherit, int pid);
    [System.Runtime.InteropServices.DllImport("kernel32.dll")] static extern bool CloseHandle(IntPtr h);
    [System.Runtime.InteropServices.DllImport("kernel32.dll", CharSet = System.Runtime.InteropServices.CharSet.Unicode)]
    static extern bool QueryFullProcessImageName(IntPtr h, int flags, System.Text.StringBuilder name, ref int size);
}
