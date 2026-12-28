using System.Windows;

namespace TuneDock;

// Языки программы. В XAML тексты берутся как {DynamicResource L.Ключ}, в коде — Loc.T("Ключ").
// Язык меняется в настройках и применяется сразу, без перезапуска
static class Loc
{
    public static bool English => Settings.Current.Language != "ru";

    static readonly Dictionary<string, (string En, string Ru)> texts = new()
    {
        // Общее
        ["Close"] = ("Close (Esc)", "Закрыть (Esc)"),
        ["MyMusic"] = ("My music", "Моя музыка"),
        ["OpenYTM"] = ("Open YouTube Music", "Открыть YouTube Music"),
        ["Settings"] = ("Settings", "Настройки"),
        ["Mute"] = ("Mute", "Выключить звук"),
        ["Unmute"] = ("Unmute", "Включить звук"),
        ["MusicVolume"] = ("Music volume", "Громкость музыки"),
        ["MusicVolumeNone"] = ("Music volume — nothing is playing", "Громкость музыки — сейчас ничего не играет"),
        ["SearchHint"] =("Search YouTube Music…", "Найти в YouTube Music…"),
        ["Playlists"] = ("Playlists", "Плейлисты"),
        ["Back"] = ("Back to playlists", "Назад к плейлистам"),
        ["PlayAll"] = ("Play all", "Играть всё"),
        ["Previous"] = ("Previous", "Предыдущий"),
        ["Next"] = ("Next", "Следующий"),
        ["Repeat"] = ("Repeat", "Повтор"),
        ["Shuffle"] = ("Shuffle", "Перемешать"),
        ["NotSupported"] = ("Not available in this player (browsers don't allow it)",
                            "Этот плеер так не умеет (браузеры не дают)"),
        ["Pause"] = ("Pause", "Пауза"),
        ["Play"] = ("Play", "Играть"),
        ["NowPlaying"] = ("Now playing", "Сейчас играет"),
        ["TaskbarWidget"] = ("TuneDock — taskbar", "TuneDock — панель задач"),
        ["NothingPlaying"] = ("Nothing playing", "Ничего не играет"),
        ["Untitled"] = ("Untitled", "Без названия"),
        ["LikedMusic"] = ("Liked music", "Понравившаяся музыка"),

        // Окно плейлистов
        ["RefreshPlaylists"] = ("Refresh playlists", "Обновить плейлисты"),
        ["SignInYTM"] = ("Sign in to YouTube Music", "Войти в YouTube Music"),
        ["SignInYTMHint"] = ("Sign in to YouTube Music (person icon) to see your playlists",
                             "Чтобы увидеть плейлисты, войдите в YouTube Music (значок человека)"),
        ["SignInHint"] = ("Sign in in the YouTube Music window, then close it",
                          "Войдите в окне YouTube Music и закройте его"),
        ["Loading"] = ("Loading…", "Загружаю…"),
        ["Failed"] = ("Failed: ", "Не получилось: "),
        ["SignInToSeeSongs"] = ("Sign in to YouTube Music (person icon) to see the songs. “Play all” works anyway.",
                                "Чтобы увидеть песни, войдите в YouTube Music (значок человека). «Играть всё» работает и так."),
        ["LoadingSongs"] = ("Loading songs…", "Загружаю песни…"),
        ["LoadFailed"] = ("Couldn't load: ", "Не получилось загрузить: "),
        ["NoConnection"] = ("YouTube Music isn't responding", "YouTube Music не отвечает"),
        ["EmptyPlaylist"] = ("Playlist is empty", "Плейлист пуст"),
        ["NotSignedYTM"] = ("Not signed in to YouTube Music — use ↗ (private playlists may not play)",
                            "Не вошли в YouTube Music — кнопка ↗ (личные плейлисты без входа могут не играть)"),

        // Меню в трее
        ["TrayToggle"] = ("Show / hide mini player", "Показать / скрыть мини-плеер"),
        ["TraySignOut"] = ("Sign out of YouTube Music", "Выйти из YouTube Music"),
        ["TrayExit"] = ("Exit", "Выход"),

        // Меню правой кнопкой по виджету или мини-плееру
        ["WhichPlayer"] = ("Player to control", "Каким плеером управлять"),
        ["PlayerAuto"] = ("Automatic", "Автоматически"),
        ["PlayerAutoHint"] = ("The one that is playing", "Тем, который играет"),
        ["PlayerClosed"] = ("Closed", "Закрыт"),

        // Настройки
        ["SettingsTitle"] = ("TuneDock settings", "Настройки TuneDock"),
        ["NavLook"] = ("Appearance", "Внешний вид"),
        ["NavMini"] = ("Mini player", "Мини-плеер"),
        ["NavBar"] = ("Taskbar", "Панель задач"),
        ["NavToast"] = ("Notifications", "Уведомления"),
        ["NavSystem"] = ("System", "Система"),
        ["LikeWindows"] = ("Use Windows", "Как в Windows"),
        ["Light"] = ("Light", "Светлая"),
        ["Dark"] = ("Dark", "Тёмная"),
        ["Theme"] = ("Theme", "Тема"),
        ["Glass"] = ("Acrylic", "Стекло"),
        ["Solid"] = ("Solid", "Сплошной"),
        ["Backdrop"] = ("Window background", "Фон окон"),
        ["Tint"] = ("Background dimming", "Затемнение фона"),
        ["Round"] = ("Round", "Круглые"),
        ["Slight"] = ("Slight", "Слегка"),
        ["Square"] = ("Square", "Прямые"),
        ["Corners"] = ("Window corners", "Углы окон"),
        ["Accent"] = ("Accent color", "Цвет акцента"),
        ["AccentCover"] = ("From the cover", "Из обложки"),
        ["Off"] = ("Off", "Выкл"),
        ["Fast"] = ("Fast", "Быстро"),
        ["Normal"] = ("Normal", "Обычно"),
        ["Slow"] = ("Slow", "Медленно"),
        ["Animations"] = ("Animations", "Анимации"),
        ["Compact"] = ("Compact", "Компактный"),
        ["Regular"] = ("Regular", "Обычный"),
        ["Large"] = ("Large", "Крупный"),
        ["Size"] = ("Size", "Размер"),
        ["Seekbar"] = ("Seek bar", "Перемотка"),
        ["RepeatShuffleButtons"] = ("Repeat and shuffle buttons", "Кнопки повтора и перемешивания"),
        ["Equalizer"] = ("Equalizer on the cover", "Эквалайзер на обложке"),
        ["Marquee"] = ("Scroll long titles", "Бегущая строка для длинных названий"),
        ["Lyrics"] = ("Song lyrics above the player", "Текст песни над плеером"),
        ["LyricsHint"] = ("A few lines of the song above the mini player or the taskbar widget; the line being sung is brighter. Lyrics come from lrclib.net: TuneDock sends it the title, artist (or channel) and length of whatever is playing, in any player, browser videos included.",
            "Несколько строчек песни над мини-плеером или виджетом на панели задач, ту, что поют, видно ярче. Текст берётся с lrclib.net: туда уходят название, исполнитель (или канал) и длина того, что играет, в любом плеере, видео в браузере тоже."),
        ["Background"] = ("Background from the cover", "Фон из обложки"),
        ["BgStyle1"] = ("Style 1", "Стиль 1"),
        ["BgStyle2"] = ("Style 2", "Стиль 2"),
        ["BgStyle3"] = ("Style 3", "Стиль 3"),
        ["ButtonStyle"] = ("Buttons", "Кнопки"),
        ["BtnAccent"] = ("Accent", "Акцент"),
        ["BtnMinimal"] = ("Minimal", "Минимал"),
        ["BtnSoft"] = ("Soft", "Мягкие"),
        ["BtnOutline"] = ("Outline", "Контур"),
        ["TaskbarHint"] = ("Drag the mini player down onto the taskbar to turn it into a widget. Drag it back up to get the regular player.",
                           "Перетащите мини-плеер вниз на панель задач — он станет виджетом в ней. Вытащите вверх — снова обычный."),
        ["Left"] = ("Left", "Слева"),
        ["Center"] = ("Center", "По центру"),
        ["ByClock"] = ("By the clock", "У часов"),
        ["WhereDropped"] = ("Where I drop it", "Где отпустил"),
        ["WidgetPos"] = ("Widget position", "Где стоит виджет"),
        ["WidgetButtons"] = ("Previous / play / next buttons", "Кнопки назад / играть / вперёд"),
        ["WidgetBlur"] = ("Blurred cover as background", "Размытая обложка как фон"),
        ["WidgetEdges"] = ("Widget edges", "Края виджета"),
        ["EdgesSoft"] = ("Soft", "Мягкие"),
        ["EdgesSharp"] = ("Sharp", "Чёткие"),
        ["WidgetProgress"] = ("Song progress line", "Полоска песни внизу"),
        ["ShowToast"] = ("Show a notification when the track changes", "Показывать уведомление о смене трека"),
        ["WhereShow"] = ("Position", "Где показывать"),
        ["TopLeft"] = ("Top left", "Сверху слева"),
        ["Top"] = ("Top", "Сверху"),
        ["TopRight"] = ("Top right", "Сверху справа"),
        ["BottomLeft"] = ("Bottom left", "Снизу слева"),
        ["Bottom"] = ("Bottom", "Снизу"),
        ["BottomRight"] = ("Bottom right", "Снизу справа"),
        ["Sec2"] = ("2 s", "2 с"),
        ["Sec3"] = ("3 s", "3 с"),
        ["Sec5"] = ("5 s", "5 с"),
        ["ToastTime"] = ("Duration", "Сколько висит"),
        ["HideFullscreen"] = ("Hide in games and fullscreen apps", "Прятать в играх и полноэкранных окнах"),
        ["Language"] = ("Language", "Язык"),
        ["Autostart"] = ("Start with Windows", "Запускать вместе с Windows"),
        ["Hotkey"] = ("Player at the mouse — hotkey", "Плеер у мыши — горячая клавиша"),
        ["HotkeyHint"] = ("Works in games too. Click outside or press it again to close.",
                          "Работает и в играх. Клик мимо или повторное нажатие — закрыть."),
        ["PressKeys"] = ("Press keys…", "Нажмите клавиши…"),
        ["HotkeyRecordTip"] = ("Any key or combination. Esc — cancel, Backspace — turn off", "Любая клавиша или сочетание. Esc — отмена, Backspace — выключить"),
        ["HotkeyAlone"] = ("This key no longer works in other programs. Need it there? Add Ctrl or Alt.",
                           "В других программах эта клавиша больше не работает. Нужна там — добавьте Ctrl или Alt."),
        ["HotkeyTaken"] = ("Used by another program — pick another", "Занято другой программой — выберите другое"),
        ["MouseButton"] = ("Player at the mouse — side mouse button", "Плеер у мыши — боковая кнопка мыши"),
        ["MouseButtonHint"] = ("In browsers and most apps it stops working as Back / Forward. Pick a button your game doesn't use.",
                               "В браузере и большинстве программ она перестанет работать как «назад» / «вперёд». Выберите кнопку, которая в игре ни на что не назначена."),
        ["MouseBack"] = ("Back", "Назад"),
        ["MouseForward"] = ("Forward", "Вперёд"),
        ["CheckUpdates"] = ("Check for updates", "Проверять обновления"),
        ["VersionNow"] = ("Version {0}", "Версия {0}"),
        ["UpdateAvailable"] = ("Version {0} is available", "Доступна версия {0}"),
        ["UpdateDownload"] = ("Download {0}", "Скачать {0}"),
        ["UpdateInstall"] = ("Update to {0}", "Обновить до {0}"),
        ["UpdateLoading"] = ("Downloading. TuneDock will restart by itself", "Скачивается. TuneDock перезапустится сам"),
        ["UpdateFailed"] = ("Couldn't update", "Не удалось обновить"),
        ["UpdateNotice"] = ("Click to open Settings", "Нажмите, чтобы открыть настройки"),
        ["WhatsNew"] = ("What's new", "Что нового"),
        ["UpdatePage"] = ("Open the download page", "Открыть страницу загрузки"),

        // ♥ у песни встроенного YouTube Music
        ["Like"] = ("Like", "Нравится"),
        ["Unlike"] = ("Remove from Liked music", "Убрать из понравившихся"),

        // Какой сервис играет в программе
        ["NavMusic"] = ("Music", "Музыка"),
        ["MusicService"] = ("Music service", "Музыкальный сервис"),
        ["MusicServiceHint"] = ("It plays inside TuneDock; My music shows its playlists and search. Switching closes the other one, its sign-in is kept.",
                                "Играет внутри TuneDock; в «Моей музыке» — его плейлисты и поиск. При переключении другой закрывается, вход в нём сохраняется."),
        ["ChooseSpotifyHint"] = ("Listen on Spotify? Choose it in Settings → Music.", "Слушаете Spotify? Выберите его: Настройки → Музыка."),

        // Встроенный Spotify
        ["SearchSpotify"] = ("Search Spotify…", "Найти в Spotify…"),
        ["SignInSpotifyHint"] = ("Open Spotify (↗) and sign in, then close its window", "Откройте Spotify (↗), войдите и закройте его окно"),
        ["SpotifyNotConnected"] = ("Connect your playlists in Settings", "Подключите свои плейлисты в настройках"),
        ["OpenSpotify"] = ("Open Spotify", "Открыть Spotify"),
        ["SignOutSpotify"] = ("Sign out of built-in Spotify", "Выйти из встроенного Spotify"),
        ["SignOut"] = ("Sign out", "Выйти"),

        // Плейлисты Spotify в «Моей музыке»
        ["LikedSongs"] = ("Liked Songs", "Любимые треки"),
        ["SpotifyLists"] = ("Spotify playlists in My music", "Плейлисты Spotify в «Моей музыке»"),
        ["SpotifyListsHint"] = ("Paste the Client ID of a Spotify developer app. Its owner needs Premium; the others can use a free account.",
                                "Вставьте Client ID приложения Spotify. Premium нужен его владельцу, остальным хватит бесплатного аккаунта."),
        ["SpotifyHowTo"] = ("How to get a Client ID", "Как получить Client ID"),
        ["SpotifyConnect"] = ("Connect", "Подключить"),
        ["SpotifyDisconnect"] = ("Disconnect", "Отключить"),
        ["Cancel"] = ("Cancel", "Отмена"),
        ["SpotifyWaiting"] = ("Finish signing in in your browser…", "Закончите вход в браузере…"),
        ["SpotifyConnected"] = ("Connected: {0}", "Подключено: {0}"),
        ["SpotifyDonePage"] = ("Done, go back to TuneDock.", "Готово, вернитесь в TuneDock."),
        ["SpotifyCancelled"] = ("Sign-in cancelled", "Вход отменён"),
        ["SpotifyTimeout"] = ("Sign-in took too long, try again", "Вход занял слишком много времени, попробуйте ещё раз"),
        ["SpotifyPortBusy"] = ("Port 43117 is in use by another program", "Порт 43117 занят другой программой"),
        ["SpotifyBadClient"] = ("Spotify doesn't know this Client ID", "Spotify не знает такой Client ID"),
        ["SpotifyExpired"] = ("Spotify sign-in expired, connect again in Settings", "Вход в Spotify истёк, подключитесь заново в настройках"),
        ["SpotifyForbidden"] = ("Spotify refused: the app owner needs Premium, and your Spotify email must be in the app's User Management",
                                "Spotify отказал: владельцу приложения нужен Premium, а ваша почта Spotify должна быть там в User Management"),
        ["SpotifyClosedList"] = ("Spotify doesn't share the songs of this playlist, but you can play it", "Spotify не отдаёт песни этого плейлиста, но его можно включить"),
        ["SpotifyBusy"] = ("Too many requests to Spotify, try again later", "Слишком много запросов к Spotify, попробуйте позже"),
        ["SpotifyNoAnswer"] = ("Spotify isn't responding", "Spotify не отвечает"),
    };

    public static string T(string key) =>
        texts.TryGetValue(key, out var t) ? (English ? t.En : t.Ru) : key;

    // 1 song / 5 songs;  1 песня, 3 песни, 5 песен, 21 песня
    public static string Songs(int n)
    {
        if (English) return n == 1 ? "1 song" : $"{n} songs";
        var word = (n % 10 == 1 && n % 100 != 11) ? "песня"
                 : (n % 10 is >= 2 and <= 4 && n % 100 is < 12 or > 14) ? "песни"
                 : "песен";
        return $"{n} {word}";
    }

    // Кладём все тексты в ресурсы приложения — окна берут их через DynamicResource и обновляются сами
    static bool? applied;                 // язык, тексты которого уже лежат в ресурсах (null — ещё ни разу)
    static ResourceDictionary? shown;     // словарь с этими текстами в Application.Resources.MergedDictionaries

    public static void Apply()
    {
        // Settings.Changed приходит на любую настройку (например, ползунок оттенка) —
        // если язык не менялся, ничего не трогаем, иначе окна зря перерисовываются
        if (applied == English) return;
        applied = English;
        // Одним словарём: каждая запись прямо в Application.Resources — отдельный обход всех окон, замена словаря — один
        var d = new ResourceDictionary();
        foreach (var (key, t) in texts) d["L." + key] = English ? t.En : t.Ru;
        var merged = Application.Current.Resources.MergedDictionaries;
        if (shown == null) merged.Add(d); else merged[merged.IndexOf(shown)] = d;
        shown = d;
    }

    public static void Start()
    {
        Apply();
        Settings.Changed += Apply;
    }
}
