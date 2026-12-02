using System.Collections.ObjectModel;
using System.Text.RegularExpressions;
using System.Windows;
using System.Windows.Input;

namespace TuneDock;

// Плейлист из аккаунта YouTube Music
public record Playlist(string Name, string Url);

public partial class LibraryWindow : Window
{
    readonly ObservableCollection<Playlist> playlists = new();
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
            Anim.SlideWindow(this, TopProperty, top, 220);   // покадрово: анимация WPF двигала окно рывками
            Anim.To(Body, OpacityProperty, 1, 200);
            shown = true;
        };
        // Содержимое изменилось (открыли песни, вернулись назад) — окно выросло/уменьшилось, держим его у плеера
        SizeChanged += (_, _) =>
        {
            if (!shown || closingAnimated) return;
            Anim.StopSlide(this, TopProperty);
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

        // Клик в любое другое место — окно закрывается (кроме момента входа в YouTube Music)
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
        ShowAccountButton();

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
        // «Понравившаяся музыка» в памяти могла остаться на старом языке — берём текущий
        if (cached != null) foreach (var p in cached) playlists.Add(p.Url.EndsWith("list=LM") ? p with { Name = Loc.T("LikedMusic") } : p);
    }

    // Закрытие: содержимое гаснет, а окно «сворачивается» к плееру (стекло окна прозрачным не делается — раньше
    // пустая плитка доезжала вниз и пропадала рывком), потом закрываемся по-настоящему
    bool collapsed;   // сворачивание закончилось — теперь закрываемся по-настоящему

    protected override void OnClosing(System.ComponentModel.CancelEventArgs e)
    {
        if (collapsed || PlayerWindow.Quitting) return;
        e.Cancel = true;   // и второе закрытие (Esc, клик мимо) посреди сворачивания ждёт его конца, а не обрывает
        if (closingAnimated) return;
        closingAnimated = true;
        Anim.StopSlide(this, TopProperty);   // ещё въезжали — останавливаемся там, где окно видно
        Anim.To(Body, OpacityProperty, 0, 120);
        // Закрываем уже после OnClosing (при выключенных анимациях done вызывается сразу, а Close внутри OnClosing
        // роняет WPF) и только один раз (окно могли уже закрыть, пока шла анимация).
        // Окно над плеером — сворачиваемся вниз, к нему; под плеером — вверх
        Anim.CollapseWindow(this, Body, keepBottom: Top < anchor.Top, 200,
            done: () => Dispatcher.BeginInvoke(() => { collapsed = true; if (!closed) Close(); }));
    }

    bool quietRows;   // список уже был на экране — при обновлении строки не появляются заново

    // Строки плейлистов появляются по очереди, сверху вниз
    void OnRowLoaded(object s, RoutedEventArgs e)
    {
        if (quietRows) return;
        var row = (FrameworkElement)s;
        var i = playlists.IndexOf((Playlist)row.DataContext);
        Anim.Appear(row, 6, 220, 80 + Math.Min(i, 12) * 35);
    }

    void ShowAccountButton() =>
        AccountButton.ToolTip = YouTube.IsSignedIn ? Loc.T("RefreshPlaylists") : Loc.T("SignInYTM");

    // Вошли — значок просто обновляет список. Не вошли — открываем YouTube Music, чтобы войти.
    // Выйти можно только через меню в трее
    async void OnAccount(object s, RoutedEventArgs e)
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
        if (playlists.Count == 0) StatusText.Text = Loc.T("Loading");   // в памяти пусто — покажем, что грузим
        try
        {
            var mine = await YouTube.LoadMyPlaylists();
            // Список не поменялся — ничего не трогаем, чтобы строки не мигали
            if (!playlists.SequenceEqual(mine))
            {
                quietRows = playlists.Count > 0;   // строки уже показаны (из памяти) — меняем их без анимации
                playlists.Clear();
                foreach (var p in mine) playlists.Add(p);
            }
            if (YouTube.IsSignedIn) Cache.SavePlaylists(mine);   // пока грузили, могли выйти из аккаунта — тогда не сохраняем
            StatusText.Text = "";
            _ = Prefetch(playlists.ToList());
        }
        catch (NotSignedInException)
        {
            // не вошли (или вышли) — плейлисты прошлого входа не показываем
            playlists.Clear();
            Cache.Clear();
            StatusText.Text = Loc.T("SignInYTMHint");
        }
        catch (Exception ex)
        {
            StatusText.Text = Loc.T("Failed") + YouTube.Why(ex);
        }
        finally { loading = false; }
        ShowAccountButton();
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
                if (!YouTube.IsSignedIn) break;   // вышли из аккаунта — дальше в фоне не грузим
                var id = ListId(p);
                if (Cache.Has(id)) continue;   // уже есть — сам файл не читаем, только проверяем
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
        var cached = Cache.Tracks(openedId);
        if (cached != null) ShowTracks(cached);
        ShowScreen(tracks: true);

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
            ShowAccountButton();
            if (opened == p && cached == null) TracksStatus.Text = Loc.T("SignInToSeeSongs");
        }
        catch (Exception ex)
        {
            // пока грузили, могли открыть другой плейлист — его статус не трогаем
            if (opened == p && cached == null) TracksStatus.Text = Loc.T("LoadFailed") + YouTube.Why(ex);
        }
    }

    bool animateRows;   // анимируем появление строк только при первом показе списка

    void ShowTracks(List<Track> tracks)
    {
        animateRows = TrackList.ItemsSource == null;   // первый показ — строки появляются по очереди; тихое обновление из сети — без анимации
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
            await PlayerWindow.Play("https://music.youtube.com/watch?list=" + openedId);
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
        // читаем один раз (Media меняет данные из фонового потока); «Ничего не играет»/«Без названия» — не песня, не подсвечиваем
        var title = Media.HasPlayer && Media.Title != Loc.T("Untitled") ? Media.Title : "";
        var artist = title != "" ? Media.Artist : "";
        if (title == "")
        {
            foreach (var t in tracks) t.IsNow = false;
            return;
        }

        static bool Eq(string a, string b) => string.Equals(a, b, StringComparison.OrdinalIgnoreCase);
        bool HasArtist(Track t) => !string.IsNullOrEmpty(artist) && (Eq(t.Artist, artist)
            || (artist.Length > 2 && t.Artist.Contains(artist, StringComparison.OrdinalIgnoreCase))
            || (t.Artist.Length > 2 && artist.Contains(t.Artist, StringComparison.OrdinalIgnoreCase)));

        // Сначала точное совпадение по названию + исполнителю, затем только по названию, и лишь потом «содержит»
        Func<Track, bool>? match = null;
        if (!string.IsNullOrEmpty(artist))
        {
            if (tracks.Any(t => Eq(t.Title, title) && Eq(t.Artist, artist)))
                match = t => Eq(t.Title, title) && Eq(t.Artist, artist);
            else if (tracks.Any(t => Eq(t.Title, title) && HasArtist(t)))
                match = t => Eq(t.Title, title) && HasArtist(t);
        }
        match ??= tracks.Any(t => Eq(t.Title, title))
            ? t => Eq(t.Title, title)
            : title.Length > 3
                ? (!string.IsNullOrEmpty(artist) && tracks.Any(t => t.Title.Contains(title, StringComparison.OrdinalIgnoreCase) && HasArtist(t))
                    ? t => t.Title.Contains(title, StringComparison.OrdinalIgnoreCase) && HasArtist(t)
                    : t => t.Title.Contains(title, StringComparison.OrdinalIgnoreCase))
                : null;

        foreach (var t in tracks) t.IsNow = match != null && match(t);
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
}
