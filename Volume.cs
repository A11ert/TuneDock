using NAudio.CoreAudioApi;

namespace TuneDock;

// Общая громкость Windows (как ползунок у часов)
static class Volume
{
    static MMDeviceEnumerator? devices;   // один «перечислитель» устройств на всю программу

    // Устройство берём каждый раз заново (вдруг подключили наушники), но сразу освобождаем —
    // иначе каждое чтение громкости оставляло бы в памяти COM-объекты до сборки мусора.
    // Нет устройства вывода (всё отключено, RDP) — NAudio кидает COMException, тогда отдаём запасное значение
    static T Use<T>(Func<AudioEndpointVolume, T> f, T fallback)
    {
        try
        {
            devices ??= new MMDeviceEnumerator();
            using var d = devices.GetDefaultAudioEndpoint(DataFlow.Render, Role.Multimedia);
            return f(d.AudioEndpointVolume);
        }
        catch { return fallback; }
    }

    public static float Level   // 0..1
    {
        get => Use(e => e.MasterVolumeLevelScalar, 0f);   // нет устройства — считаем 0
        set => Use(e => e.MasterVolumeLevelScalar = Math.Clamp(value, 0f, 1f), 0f);
    }

    public static bool Muted
    {
        get => Use(e => e.Mute, true);
        set => Use(e => e.Mute = value, false);
    }

    // Громкость и «выключен ли звук» одним запросом к звуковой службе
    public static (float Level, bool Muted) Read() => Use(e => (e.MasterVolumeLevelScalar, e.Mute), (0f, true));

    // Поставить громкость и сразу включить звук — тоже одним запросом
    public static void SetLevel(float v) =>
        Use(e => { e.MasterVolumeLevelScalar = Math.Clamp(v, 0f, 1f); if (e.Mute) e.Mute = false; return 0; }, 0);

    // Переключить «без звука» одним запросом
    public static void ToggleMute() => Use(e => e.Mute = !e.Mute, false);
}
