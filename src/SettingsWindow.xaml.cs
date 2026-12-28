using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;

namespace TuneDock;

// Окно настроек. Какая настройка за что отвечает — написано в Tag у каждого элемента в XAML
public partial class SettingsWindow : Window
{
    static SettingsWindow? instance;

    // music — сразу на странице «Музыка» (подключить Spotify), system — «Система» (обновиться)
    public static void Open(bool music = false, bool system = false)
    {
        instance ??= new SettingsWindow();
        instance.Show();
        if (music) instance.NavMusic.IsChecked = true;
        if (system) instance.NavSystem.IsChecked = true;
        instance.Activate();
    }

    SettingsWindow()
    {
        InitializeComponent();
        // Мелкий экран или крупный масштаб: окно без рамки и не растягивается — не даём ему вылезти за экран (содержимое прокрутится)
        var a = SystemParameters.WorkArea;
        Height = Math.Min(Height, a.Height);
        Width = Math.Min(Width, a.Width);
        SourceInitialized += (_, _) => Glass.Apply(this);
        KeyDown += (_, e) => { if (e.Key == Key.Escape) Close(); };
        PreviewKeyDown += OnRecordKey;
        Deactivated += (_, _) => StopRecording();   // ушли в другое окно, не нажав сочетание — отмена
        Closed += (_, _) => { StopRecording(); instance = null; Settings.Changed -= Sync; Updates.Found -= ShowUpdate; Updater.Changed -= ShowUpdate; Spotify.Changed -= SpotifyChanged; connecting?.Cancel(); };
        Loaded += (_, _) =>
        {
            Connect(Root);
            Sync();
            Settings.Changed += Sync;   // настройку поменяли не здесь (например, перетащили виджет) — показываем новое
            Updates.Found += ShowUpdate;   // новая версия нашлась, пока окно открыто
            Updater.Changed += ShowUpdate; // сколько скачано
            SpotifyId.Text = Spotify.ClientId;
            Spotify.Changed += SpotifyChanged;
        };
    }

    readonly List<Action> syncers = new();
    bool syncing;   // пока сами расставляем значения — не сохраняем их обратно

    // Обходим все элементы окна: подписываемся на изменения и запоминаем, как показать текущее значение
    void Connect(DependencyObject parent)
    {
        foreach (var child in LogicalTreeHelper.GetChildren(parent).OfType<DependencyObject>())
        {
            switch (child)
            {
                case RadioButton r when r.Tag is string tag:   // "Имя:значение"
                    var (name, value) = Split(tag);
                    syncers.Add(() => r.IsChecked = Settings.Get(name).ToString() == value);
                    r.Checked += (_, _) => { if (!syncing) Settings.Set(name, value); };
                    break;

                case CheckBox c when c.Tag is string tag:      // "Имя" — вкл/выкл
                    syncers.Add(() => c.IsChecked = (bool)Settings.Get(tag));
                    c.Checked += (_, _) => { if (!syncing) Settings.Set(tag, true); };
                    c.Unchecked += (_, _) => { if (!syncing) Settings.Set(tag, false); };
                    break;

                case Slider sl when sl.Tag is string tag:      // "Имя" — число
                    syncers.Add(() =>
                    {
                        sl.Value = Convert.ToDouble(Settings.Get(tag));
                        TintValue.Text = $"{sl.Value:0}%";   // если значение то же (например 0), ValueChanged не сработает — подпись ставим сами
                    });
                    sl.ValueChanged += (_, e) =>
                    {
                        TintValue.Text = $"{e.NewValue:0}%";
                        var v = (int)Math.Round(e.NewValue);
                        // целое число не поменялось — не сохраняем и не перерисовываем все окна заново
                        if (!syncing && v != Convert.ToInt32(Settings.Get(tag))) Settings.Set(tag, v);
                    };
                    break;
            }
            Connect(child);
        }
    }

    void Sync()
    {
        syncing = true;
        foreach (var s in syncers) s();
        syncing = false;
        ShowHotkey();   // и на смену языка
        ShowUpdate();
        ShowSpotify();
    }

    // Своя версия; есть новее — кнопка «Обновить» (кнопкой нельзя — «Скачать»: откроет страницу загрузки). Пока качаем, на ней проценты
    void ShowUpdate()
    {
        var v = Updates.Available;
        var loading = Updater.Percent >= 0;
        VersionNote.Text = loading ? Loc.T("UpdateLoading")
                         : string.Format(Loc.T("VersionNow"), Updates.Current)
                           + (v == null ? "" : " · " + (Updater.Failed ? Loc.T("UpdateFailed") : string.Format(Loc.T("UpdateAvailable"), v)));
        UpdatePill.Visibility = v == null && !loading ? Visibility.Collapsed : Visibility.Visible;
        UpdateButton.Content = loading ? $"{Updater.Percent}%" : string.Format(Loc.T(Updates.CanInstall ? "UpdateInstall" : "UpdateDownload"), v);
        UpdateButton.IsEnabled = !loading;
        WhatsNew.Text = Loc.T(Updater.Failed ? "UpdatePage" : "WhatsNew");   // не вышло — эта же ссылка, чтобы скачать самому
        WhatsNew.Visibility = v == null || loading ? Visibility.Collapsed : Visibility.Visible;
    }

    void OnUpdate(object s, RoutedEventArgs e) => Updates.Install();
    void OnWhatsNew(object s, MouseButtonEventArgs e) => Updates.OpenPage();

    // Выйти из встроенного Spotify. Кнопка гаснет — видно, что нажалось (снова доступна, когда настройки откроют заново).
    // Сама по себе выключенная кнопка с нашим шаблоном не тускнеет — гасим вручную
    void OnSpotifySignOut(object s, RoutedEventArgs e)
    {
        SpotifyWindow.SignOut();
        var b = (Button)s;
        b.IsEnabled = false;
        b.Opacity = 0.4;
    }

    // --- Плейлисты Spotify ---
    CancellationTokenSource? connecting;   // ждём вход в браузере
    string spotifyError = "";              // почему не подключились (пока не попробуют снова)

    void SpotifyChanged() => Dispatcher.BeginInvoke(ShowSpotify);

    void ShowSpotify()
    {
        SpotifyCards.Visibility = Settings.Current.SpotifyPlayer ? Visibility.Visible : Visibility.Collapsed;   // выбран YouTube Music — они ни к чему
        var on = Spotify.Connected;
        SpotifyConnectButton.Content = Loc.T(connecting != null ? "Cancel" : on ? "SpotifyDisconnect" : "SpotifyConnect");
        SpotifyNote.Text = connecting != null ? Loc.T("SpotifyWaiting") : spotifyError != "" ? spotifyError
                         : on ? string.Format(Loc.T("SpotifyConnected"), Spotify.Name) : Loc.T(Spotify.Expired ? "SpotifyExpired" : "SpotifyListsHint");
        SpotifyNote.SetResourceReference(ForegroundProperty, spotifyError != "" && connecting == null ? "Accent" : "Fg2");
        SpotifyId.Visibility = SpotifyHelp.Visibility = on ? Visibility.Collapsed : Visibility.Visible;
        SpotifyId.IsEnabled = connecting == null;
    }

    async void OnSpotifyConnect(object s, RoutedEventArgs e)
    {
        if (connecting != null) { connecting.Cancel(); return; }
        spotifyError = "";
        if (Spotify.Connected) { Spotify.Disconnect(); SpotifyId.Text = Spotify.ClientId; return; }
        if (SpotifyId.Text.Trim() == "") { Spotify.ForgetExpired(); SpotifyId.Focus(); ShowSpotify(); return; }
        var c = connecting = new();
        ShowSpotify();
        try
        {
            await Spotify.Connect(SpotifyId.Text, c.Token);
        }
        catch (OperationCanceledException) { spotifyError = c.IsCancellationRequested ? "" : Loc.T("SpotifyTimeout"); }
        catch (Exception ex) { spotifyError = ex is System.Net.Sockets.SocketException ? Loc.T("SpotifyPortBusy") : Spotify.Why(ex); }
        connecting = null;
        if (instance != this) return;   // настройки закрыли, пока ждали
        ShowSpotify();
        Activate();   // из браузера — обратно сюда
    }

    void OnSpotifyHelp(object s, MouseButtonEventArgs e)
    {
        try { System.Diagnostics.Process.Start(new System.Diagnostics.ProcessStartInfo("https://github.com/A11ert/TuneDock#spotify-playlists-in-my-music") { UseShellExecute = true }); }
        catch { }
    }

    // --- Горячая клавиша ---
    bool recording;   // ждём, какое сочетание нажмут

    void ShowHotkey()
    {
        var h = Settings.Current.Hotkey ?? "";
        HotkeyButton.Content = recording ? Loc.T("PressKeys") : h == "" ? Loc.T("Off") : Hotkey.Show(h);
        HotkeyButton.SetResourceReference(ForegroundProperty, recording || Hotkey.Taken ? "Accent" : "Fg");
        HotkeyNote.Text = recording ? Loc.T("HotkeyRecordTip") : Hotkey.Taken ? Loc.T("HotkeyTaken") : Hotkey.Alone(h) ? Loc.T("HotkeyAlone") : Loc.T("HotkeyHint");
    }

    void OnHotkey(object s, RoutedEventArgs e)
    {
        if (recording) { StopRecording(); return; }   // второй клик по кнопке — отмена
        recording = true;
        Hotkey.Pause(true);   // своё сочетание пока не ловим — иначе его нельзя было бы нажать здесь ещё раз
        ShowHotkey();
    }

    void StopRecording()
    {
        if (!recording) return;
        recording = false;
        Hotkey.Pause(false);
        ShowHotkey();
    }

    void OnRecordKey(object s, KeyEventArgs e)
    {
        if (!recording) return;
        e.Handled = true;   // Esc не закрывает окно настроек
        // с Alt WPF прячет клавишу в SystemKey, у мёртвых клавиш (´ ` на некоторых раскладках) — в DeadCharProcessedKey
        var key = e.Key switch { Key.System => e.SystemKey, Key.ImeProcessed => e.ImeProcessedKey, Key.DeadCharProcessed => e.DeadCharProcessedKey, _ => e.Key };
        if (key is Key.LeftCtrl or Key.RightCtrl or Key.LeftAlt or Key.RightAlt or Key.LeftShift or Key.RightShift
            or Key.LWin or Key.RWin or Key.None) return;   // пока зажаты только Ctrl/Alt/Shift — ждём основную клавишу
        var mods = Keyboard.Modifiers;
        if (mods == ModifierKeys.None && key == Key.Escape) { StopRecording(); return; }
        if (mods == ModifierKeys.None && key is Key.Back or Key.Delete) { Settings.Set("Hotkey", ""); StopRecording(); return; }
        // Можно и одну клавишу, без Ctrl/Alt/Win: в других программах она перестанет работать — об этом скажет ShowHotkey.
        // Системные сочетания (Alt+F4, Alt+Tab, Alt+Esc, Alt+Space) не берём: они перестали бы работать везде
        if (key is Key.Tab or Key.Escape || (mods.HasFlag(ModifierKeys.Alt) && key is Key.F4 or Key.Space)) return;
        if (Hotkey.Text(mods, key) is not { } text) return;   // клавиша, которую Windows не зарегистрирует, — ждём другую
        Settings.Set("Hotkey", text);
        StopRecording();   // снова ловим сочетание — уже новое
    }

    static (string, string) Split(string tag)
    {
        var i = tag.IndexOf(':');
        return (tag[..i], tag[(i + 1)..]);
    }

    // Выбрали раздел слева — показываем его страницу (плавно выезжает снизу)
    void OnNav(object s, RoutedEventArgs e)
    {
        if (PageLook == null) return;   // ещё строится окно
        var page = s == NavMini ? PageMini : s == NavBar ? PageBar : s == NavToast ? PageToast
                 : s == NavMusic ? PageMusic : s == NavSystem ? PageSystem : PageLook;
        foreach (var p in new[] { PageLook, PageMini, PageBar, PageToast, PageMusic, PageSystem })
            p.Visibility = p == page ? Visibility.Visible : Visibility.Collapsed;
        Anim.Appear(page, 12, 240);
    }

    void OnDrag(object s, MouseButtonEventArgs e) => DragMove();
    void OnClose(object s, RoutedEventArgs e) => Close();
}
