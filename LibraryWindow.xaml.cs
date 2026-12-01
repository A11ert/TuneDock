using System.Collections.ObjectModel;
using System.Diagnostics;
using System.IO;
using System.Text.Json;
using System.Text.RegularExpressions;
using System.Windows;
using System.Windows.Input;

namespace TuneDock;

// Manual = добавлен по ссылке вручную (сохраняется в файл); false = пришёл из аккаунта Google
public record Playlist(string Name, string Url, bool Manual = true);

public partial class LibraryWindow : Window
{
    static readonly string SaveFile = Path.Combine(
        YouTube.Folder, "playlists.json");

    readonly ObservableCollection<Playlist> playlists = new(Load());
    bool closed, signingIn, closingAnimated, shown;
    bool warming;   // сейчас запускается встроенный плеер — потерю фокуса не считаем «кликом мимо»
    readonly Window anchor;   // мини-плеер или виджет в панели задач, рядом с которым стоим

    public LibraryWindow(Window mini)
    {
        InitializeComponent();
        PlaylistList.ItemsSource = playlists;

        // Рядом с плеером, по правому краю. Высота окна — по содержимому (без пустого места),
        // поэтому до первого показа прячем его за экран, а потом ставим над плеером
        anchor = mini;
        var a = SystemParameters.WorkArea;
        Left = Math.Clamp(mini.Left + mini.Width - Width, a.Left + 12, a.Right - Width - 12);
        Top = -10000;

        // Появление: окно чуть снизу въезжает на место, содержимое проявляется
        Body.Opacity = 0;
        ContentRendered += (_, _) =>
        {
            if (closingAnimated) return;   // окно уже закрывается — не перебиваем анимацию закрытия, иначе Close не вызовется
            var top = TargetTop();
            Top = top + 20;
            Anim.To(this, TopProperty, top, 220);
            Anim.To(Body, OpacityProperty, 1, 200);
            shown = true;
        };
        // Содержимое изменилось (открыли песни, вернулись назад) — окно выросло/уменьшилось, держим его у плеера
        SizeChanged += (_, _) =>
        {
            if (!shown || closingAnimated) return;
            BeginAnimation(TopProperty, null);
            Top = TargetTop();
        };

        SourceInitialized += (_, _) => Glass.Apply(this);
        // Пока смотрите плейлисты, в фоне запускаем встроенный плеер — к клику по песне он уже готов.
        // С низким приоритетом: сначала окно плавно откроется, потом уже плеер
        Loaded += (_, _) => Dispatcher.BeginInvoke(System.Windows.Threading.DispatcherPriority.ApplicationIdle, new Action(() =>
        {
            // Создание окна плеера на миг забирает фокус у этого окна — а без фокуса оно закрывается.
            // Поэтому на время запуска плеера не закрываемся и потом возвращаем себе фокус
            warming = true;
            PlayerWindow.Warm();
            Dispatcher.BeginInvoke(System.Windows.Threading.DispatcherPriority.ApplicationIdle, new Action(() =>
            {
                warming = false;
                if (closed) return;
                Activate();
                _ = LoadPlaylists();   // плейлисты берём из YouTube Music во встроенном плеере — он уже запущен
            }));
        }));
        KeyDown += (_, e) => { if (e.Key == Key.Escape) Close(); };

        // Клик в любое другое место — окно закрывается (кроме момента входа в Google)
        Closed += (_, _) => closed = true;
        Deactivated += (_, _) =>
        {
            if (!signingIn && !warming) Dispatcher.BeginInvoke(() => { if (!closed && !warming) Close(); });
        };
        // Вернулись в окно (например, после входа в YouTube Music) — авто-закрытие снова работает, плейлисты обновляем
        Activated += (_, _) =>
        {
            if (!signingIn) return;
            signingIn = false;
            Topmost = true;
            _ = LoadPlaylists();
        };
        ShowGoogleButton();

        // Громкость обновляем два раза в секунду (её могли поменять кнопками на клавиатуре)
        var timer = new System.Windows.Threading.DispatcherTimer { Interval = TimeSpan.FromMilliseconds(500) };
        timer.Tick += (_, _) => Tick();
        timer.Start();
        Closed += (_, _) => timer.Stop();

        // Сменилась песня — переносим подсветку в списке песен
        Action mark = () => Dispatcher.Invoke(MarkNow);
        Media.Changed += mark;
        Closed += (_, _) => Media.Changed -= mark;
        Tick();

        // Уже входили раньше: сразу показываем плейлисты из памяти, а свежие подтягиваем в фоне (после запуска плеера, см. выше)
        var cached = Cache.Playlists();
        if (cached != null)
            for (int i = 0; i < cached.Count; i++)
            {
                var p = cached[i];
                // «Понравившаяся музыка» в памяти могла остаться на старом языке — берём текущий
                if (!p.Manual && p.Url.EndsWith("list=LM")) p = p with { Name = Loc.T("LikedMusic") };
                playlists.Insert(i, p);
            }
    }

    // Закрытие: сначала уезжаем вниз и гаснем, потом закрываемся по-настоящему
    protected override void OnClosing(System.ComponentModel.CancelEventArgs e)
    {
        if (closingAnimated || PlayerWindow.Quitting) return;
        e.Cancel = true;
        closingAnimated = true;
        Anim.To(Body, OpacityProperty, 0, 140);
        // Закрываем уже после OnClosing (при выключенных анимациях done вызывается сразу, а Close внутри OnClosing
        // роняет WPF) и только один раз (окно могли уже закрыть, пока шла анимация)
        Anim.To(this, TopProperty, Top + 16, 160, done: () => Dispatcher.BeginInvoke(() => { if (!closed) Close(); }));
    }

    // Строки плейлистов появляются по очереди, сверху вниз
    void OnRowLoaded(object s, RoutedEventArgs e)
    {
        var row = (FrameworkElement)s;
        var i = playlists.IndexOf((Playlist)row.DataContext);
        Anim.Appear(row, 6, 220, 80 + Math.Min(i, 12) * 35);
    }

    void ShowGoogleButton() =>
        GoogleButton.ToolTip = YouTube.IsSignedIn ? Loc.T("RefreshPlaylists") : Loc.T("SignInYTM");

    // Вошли — значок просто обновляет список. Не вошли — открываем YouTube Music, чтобы войти.
    // Выйти можно только через меню в трее
    async void OnGoogle(object s, RoutedEventArgs e)
    {
        if (YouTube.IsSignedIn) { await LoadPlaylists(); return; }
        try
        {
            await PlayerWindow.Ready();
            signingIn = true;    // пока входят, окно не закрывается; вернутся в него — обновим плейлисты
            Topmost = false;     // окно YouTube Music не должно прятаться под нами
            StatusText.Text = Loc.T("SignInHint");
            PlayerWindow.Open();
        }
        catch (Exception ex) { StatusText.Text = Loc.T("Failed") + ex.Message; }   // нет WebView2
    }

    bool loading;

    async Task LoadPlaylists()
    {
        if (loading) return;   // уже грузим — второй раз параллельно не надо
        loading = true;
        if (!playlists.Any(p => !p.Manual)) StatusText.Text = Loc.T("Loading");   // в памяти пусто — покажем, что грузим
        try
        {
            var mine = await YouTube.LoadMyPlaylists();
            // Список не поменялся — ничего не трогаем, чтобы строки не мигали
            if (!playlists.Where(p => !p.Manual).SequenceEqual(mine))
            {
                foreach (var p in playlists.Where(p => !p.Manual).ToList()) playlists.Remove(p);
                for (int i = 0; i < mine.Count; i++) playlists.Insert(i, mine[i]);
            }
            if (YouTube.IsSignedIn) Cache.SavePlaylists(mine);   // пока грузили, могли выйти из аккаунта — тогда не сохраняем
            StatusText.Text = "";
            _ = Prefetch(playlists.ToList());
        }
        catch (NotSignedInException)
        {
            // не вошли (или вышли) — плейлисты прошлого входа не показываем
            foreach (var p in playlists.Where(p => !p.Manual).ToList()) playlists.Remove(p);
            Cache.Clear();
            StatusText.Text = Loc.T("SignInYTMHint");
        }
        catch (Exception ex)
        {
            StatusText.Text = Loc.T("Failed") + ex.Message;
        }
        finally { loading = false; }
        ShowGoogleButton();
    }

    // Заранее загружаем песни плейлистов, которых ещё нет в памяти — тогда и первый клик мгновенный
    static bool prefetching;
    static async Task Prefetch(List<Playlist> list)
    {
        if (prefetching) return;
        prefetching = true;
        try
        {
            foreach (var p in list)
            {
                if (!YouTube.IsSignedIn) break;   // вышли из аккаунта — фоновая загрузка не должна открывать вход Google
                var id = ListId(p);
                if (id == "" || Cache.Has(id)) continue;   // уже есть — сам файл не читаем, только проверяем
                try
                {
                    var tracks = await YouTube.LoadTracks(id);
                    if (YouTube.IsSignedIn) Cache.SaveTracks(id, tracks);   // пока грузили, могли выйти — чужие песни не сохраняем
                }
                catch { }   // не вышло — загрузим, когда откроют
            }
        }
        finally { prefetching = false; }   // что бы ни случилось, в следующий раз загрузка снова сработает
    }

    bool updatingVolume;

    void Tick()
    {
        // Читаем громкость одним запросом: каждое чтение — запрос к звуковой службе Windows
        var (level, muted) = Volume.Read();
        // Пока пользователь тянет ползунок, не дёргаем его
        if (!VolumeSlider.IsMouseCaptureWithin)
        {
            updatingVolume = true;
            VolumeSlider.Value = Math.Round(level * 100);
            updatingVolume = false;
        }
        MuteButton.ToolTip = Loc.T(muted ? "Unmute" : "Mute");   // подсказка говорит, что сделает клик
        TickMusic();
        MuteButton.Content = muted || level == 0 ? "" : "";
    }

    void OnMute(object s, RoutedEventArgs e) => Volume.ToggleMute();

    void OnVolume(object s, RoutedPropertyChangedEventArgs<double> e)
    {
        if (updatingVolume || !IsLoaded) return;
        Volume.SetLevel((float)(e.NewValue / 100));   // громкость и «включить звук» одним запросом
    }

    // Громкость только музыки (звук играющей программы, как в микшере громкости Windows)
    void TickMusic()
    {
        var music = Volume.ReadMusic();
        MusicRow.IsEnabled = music != null;
        MusicRow.Opacity = music != null ? 1 : 0.4;
        if (music is not var (level, muted)) { MusicMuteButton.ToolTip = Loc.T("MusicVolumeNone"); return; }
        if (!MusicSlider.IsMouseCaptureWithin)
        {
            updatingVolume = true;
            MusicSlider.Value = Math.Round(level * 100);
            updatingVolume = false;
        }
        MusicMuteButton.Content = muted || level == 0 ? "" : "";   // перечёркнутый динамик / нота
        MusicMuteButton.ToolTip = Loc.T("MusicVolume") + " — " + Loc.T(muted ? "Unmute" : "Mute");
    }

    void OnMusicMute(object s, RoutedEventArgs e) { Volume.ToggleMusicMute(); TickMusic(); }

    void OnMusicVolume(object s, RoutedPropertyChangedEventArgs<double> e)
    {
        if (updatingVolume || !IsLoaded) return;
        Volume.SetMusic((float)(e.NewValue / 100));
    }

    void OnClose(object s, RoutedEventArgs e) => Close();
    void OnDrag(object s, MouseButtonEventArgs e) => DragMove();

    async void OnSearch(object s, KeyEventArgs e)
    {
        if (e.Key != Key.Enter || SearchBox.Text.Trim() == "") return;
        var url = "https://music.youtube.com/search?q=" + Uri.EscapeDataString(SearchBox.Text.Trim());
        SearchBox.Text = "";
        try
        {
            await PlayerWindow.Play(url);
            PlayerWindow.Open();   // результаты поиска надо увидеть, поэтому показываем YouTube Music
        }
        catch (Exception ex) { StatusText.Text = Loc.T("Failed") + ex.Message; }   // нет WebView2 — пишем ошибку, а не показываем пустое окно
    }

    // Над плеером, а если сверху нет места — под ним; не вылезая за экран
    double TargetTop()
    {
        var a = SystemParameters.WorkArea;
        var h = ActualHeight;
        var top = anchor.Top - h - 12;
        if (top < a.Top + 12) top = anchor.Top + anchor.ActualHeight + 12;
        return Math.Max(a.Top + 12, Math.Min(top, a.Bottom - h - 12));   // если окно выше экрана — прижимаем к верху (Clamp тут упал бы)
    }

    void OnDelete(object s, RoutedEventArgs e)
    {
        playlists.Remove((Playlist)((FrameworkElement)s).DataContext);
        Save();
        e.Handled = true;   // чтобы не сработал клик по строке
    }

    Playlist? opened;            // плейлист, чьи песни сейчас на экране
    string openedId = "";

    static string ListId(Playlist p) => Regex.Match(p.Url ?? "", @"[?&]list=([\w-]+)").Groups[1].Value;

    // Клик по плейлисту — открываем список его песен (экран 2)
    async void OnPlaylistClick(object s, MouseButtonEventArgs e)
    {
        var p = (Playlist)((FrameworkElement)s).DataContext;
        opened = p;
        openedId = ListId(p);
        TracksTitle.Text = p.Name;
        TrackList.ItemsSource = null;

        // Есть в памяти — показываем сразу, без ожидания
        var cached = openedId == "" ? null : Cache.Tracks(openedId);
        if (cached != null) ShowTracks(cached);
        ShowScreen(tracks: true);

        if (openedId == "") return;
        if (cached == null) TracksStatus.Text = Loc.T("LoadingSongs");

        // В фоне сверяемся с YouTube: если в плейлисте что-то поменялось — тихо обновляем список
        try
        {
            var fresh = await YouTube.LoadTracks(openedId);
            if (YouTube.IsSignedIn) Cache.SaveTracks(ListId(p), fresh);   // пока грузили, могли выйти из аккаунта — тогда не сохраняем
            if (opened != p) return;   // пока грузили, вернулись назад или открыли другой
            if (cached == null || !Cache.Same(cached, fresh)) ShowTracks(fresh);
        }
        catch (NotSignedInException)
        {
            ShowGoogleButton();
            if (opened == p && cached == null) TracksStatus.Text = Loc.T("SignInToSeeSongs");
        }
        catch (Exception ex)
        {
            // пока грузили, могли открыть другой плейлист — его статус не трогаем
            if (opened == p && cached == null) TracksStatus.Text = Loc.T("LoadFailed") + ex.Message;
        }
    }

    bool animateRows;   // анимируем появление строк только при первом показе списка

    void ShowTracks(List<Track> tracks)
    {
        animateRows = true;
        TrackList.ItemsSource = tracks;
        TracksStatus.Text = tracks.Count == 0 ? Loc.T("EmptyPlaylist") : Loc.Songs(tracks.Count);
        MarkNow();
    }

    // Переключение экранов: плейлисты <-> песни (новый экран плавно выезжает)
    void ShowScreen(bool tracks)
    {
        PlaylistsView.Visibility = tracks ? Visibility.Collapsed : Visibility.Visible;
        TracksView.Visibility = tracks ? Visibility.Visible : Visibility.Collapsed;
        var shown = tracks ? (FrameworkElement)TracksView : PlaylistsView;
        shown.Opacity = 0;
        Anim.Shift(shown).X = tracks ? 24 : -24;
        Anim.To(shown, OpacityProperty, 1, 200);
        Anim.To(Anim.Shift(shown), System.Windows.Media.TranslateTransform.XProperty, 0, 220);
    }

    void OnBack(object s, RoutedEventArgs e)
    {
        opened = null;
        ShowScreen(tracks: false);
    }

    // «Играть всё» — весь плейлист с начала
    async void OnPlayAll(object s, RoutedEventArgs e)
    {
        if (opened == null) return;
        try
        {
            await PlayerWindow.Play(openedId != "" ? "https://music.youtube.com/watch?list=" + openedId : opened.Url);
            await HintIfNotSignedIn();
        }
        catch (Exception ex) { TracksStatus.Text = Loc.T("Failed") + ex.Message; }   // нет WebView2 или он не запустился — не роняем программу
    }

    // Клик по песне — играем её, а дальше идёт остальной плейлист
    async void OnTrackClick(object s, MouseButtonEventArgs e)
    {
        var t = (Track)((FrameworkElement)s).DataContext;
        try
        {
            await PlayerWindow.Play($"https://music.youtube.com/watch?v={t.VideoId}&list={openedId}");
            await HintIfNotSignedIn();
        }
        catch (Exception ex) { TracksStatus.Text = Loc.T("Failed") + ex.Message; }   // нет WebView2 или он не запустился — не роняем программу
    }

    // Окно YouTube Music не открываем — музыка играет в фоне. Не вошли там в аккаунт — только подсказка
    async Task HintIfNotSignedIn()
    {
        if (!await PlayerWindow.IsSignedIn())
            TracksStatus.Text = Loc.T("NotSignedYTM");
    }

    // Подсвечиваем песню, которая играет сейчас
    void MarkNow()
    {
        if (TrackList.ItemsSource is not List<Track> tracks) return;
        foreach (var t in tracks)
            t.IsNow = string.Equals(t.Title, Media.Title, StringComparison.OrdinalIgnoreCase)
                      || Media.Title.Length > 3 && t.Title.Contains(Media.Title, StringComparison.OrdinalIgnoreCase);
    }

    void OnTrackLoaded(object s, RoutedEventArgs e)
    {
        var row = (FrameworkElement)s;
        var i = (TrackList.ItemsSource as List<Track>)?.IndexOf((Track)row.DataContext) ?? 0;
        // Список виртуальный: при прокрутке строки создаются заново — их не анимируем, иначе верхние строки мигают
        if (i >= 12) animateRows = false;
        if (animateRows && i < 12) Anim.Appear(row, 6, 200, i * 30);   // первые строки появляются по очереди
    }

    async void OnShowPlayer(object s, RoutedEventArgs e)
    {
        try
        {
            await PlayerWindow.Ready();
            PlayerWindow.Open();
        }
        catch (Exception ex)   // нет WebView2 — пишем ошибку, а не показываем пустое окно
        {
            StatusText.Text = Loc.T("Failed") + ex.Message;
            if (TracksView.IsVisible) TracksStatus.Text = StatusText.Text;   // открыт список песен — там ошибку тоже видно
        }
    }
    void OnSettings(object s, RoutedEventArgs e) => SettingsWindow.Open();

    static List<Playlist> Load()
    {
        // записи без ссылки (файл правили руками) отбрасываем
        try { return JsonSerializer.Deserialize<List<Playlist>>(File.ReadAllText(SaveFile))?.Where(p => p?.Url != null).ToList() ?? new(); }
        catch { return new(); }   // файла нет или он битый — начинаем с пустого списка
    }

    // Через временный файл и без падений (см. Cache.SafeWrite)
    void Save() => Cache.SafeWrite(SaveFile, JsonSerializer.Serialize(playlists.Where(p => p.Manual)));
}
