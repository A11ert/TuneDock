<p align="center">
  <img src="docs/promo.png" alt="TuneDock — change how it looks, know what's playing, songs from your playlists, detailed configuration">
</p>

<p align="center">
  An always-on-top mini player for Windows 11 that shows what's playing in any app, docks to the screen edge or taskbar,
  and plays YouTube Music without a browser tab.
</p>

<p align="center">
  <a href="https://github.com/A11ert/TuneDock/releases"><img src="https://img.shields.io/github/downloads/A11ert/TuneDock/total?label=downloads" alt="Downloads"></a>
</p>

<p align="center"><a href="#на-русском">Русский</a></p>

<p align="center">
  <img src="docs/taskbar.png" width="423" alt="Taskbar widget">
</p>

## Features

- **Works with any player** — Spotify, YouTube Music, browsers, and anything else that shows up in the Windows media controls.
  Shows the cover, title and artist (long titles scroll), previous / play / next, a seek bar, and repeat / shuffle where the player supports them.
- **Edge docking** — drag the player to the left or right edge of the main screen and it slides out of view, leaving a thin strip.
  Hover over the strip to bring it back.
- **Taskbar widget** — drag the player onto the taskbar and it turns into a compact widget inside it. It keeps clear of the taskbar icons
  and can sit on the left, in the center, by the clock, or where you drop it. Drag it up to get the regular player back.
  Needs a taskbar at the bottom of the main screen that is not set to auto-hide.
- **YouTube Music built in** — sign in once inside the app; your playlists and Liked Music appear in the library window
  and play in the background. Search results open in the built-in YouTube Music window.
  The **♥** next to the song title (in the mini player and in the player at the mouse) adds the playing song to Liked Music
  or removes it; it appears only while the built-in YouTube Music plays and you are signed in.
- **Spotify built in** (optional, off by default) — the regular Spotify website (open.spotify.com) in a window inside TuneDock:
  no Spotify app needed, and a free Spotify account works. Turn it on in Settings → Spotify, then open it with the headphones button
  in the library window, sign in, start some music and close the window — the music keeps playing in the background and shows up
  in the mini player like any other player. The built-in Spotify and the built-in YouTube Music never play at the same time: start
  one and the other pauses (other apps are left alone). While it runs it takes about 600 MB
  more memory; turning the option off closes it. Unofficial.
- **Spotify playlists in the library** (optional) — your Spotify playlists and Liked Songs under the YouTube Music ones. Click a song and it
  plays in the built-in Spotify, on a free account too. Needs a Client ID, see [below](#spotify-playlists-in-my-music).
- **Two volume sliders** in the library window: the Windows volume, and the volume of the app that plays the music
  (the same slider as in the Windows volume mixer) — turn the music down without touching your game or call.
  If the music plays in a browser, this slider changes the whole browser, all tabs included.
- **Mouse wheel volume** — scroll over the mini player or the taskbar widget to change the music volume (2% per notch;
  the Windows volume if the music app's own volume is not found).
- **Player at the mouse, even in games** — press **Alt + ~** (the key left of 1; Ё on a Russian layout) and a small window opens
  right at the mouse: what's playing with previous / play / next, volume, search and playlists. In the window, Space plays / pauses,
  ← → switch songs, ↑ ↓ change the music volume, and the mouse wheel over the volume sliders works too — so in a game
  Alt + ~, →, Alt + ~ skips a song without aiming the mouse. Press the keys again or Esc to close it and the game gets
  the focus back; a click outside closes it too. Change or turn off the shortcut in Settings → System.
  There you can also make a **side mouse button** (Back or Forward) open it. In browsers and most apps that button then stops
  working as Back / Forward; games that read the mouse directly may still see the press, so pick a button your game doesn't use.
  The side button does not work in games and apps running as administrator — use Alt + ~ there.
  Works over windowed and borderless games. A game in exclusive fullscreen may minimize while the window is open; it comes back
  when you close the window (keys, side button, Esc or a click on the desktop). To keep it on screen, switch the game to borderless
  or turn off its "minimize on focus loss" option (osu!: Settings → Graphics → Layout → *Minimise osu! when switching to another app*).
- **Song lyrics** (off by default): a panel above the mini player or the taskbar widget, with the same background as the player (blurred cover), shows four lines of the song —
  the one being sung is bright, and the text scrolls up as the song goes on. Clicks pass through the panel; it fades out on pause,
  during games and while My music is open. Lyrics come from [LRCLIB](https://lrclib.net); for songs it doesn't have, there is no panel.
  Turn it on in Settings → Mini player.
- **Track change notification** at the top or bottom of the screen (left, center or right), for 2, 3 or 5 seconds; can be turned off.
- **Hides during games and fullscreen video** and reappears when you exit them.
- The mini player, taskbar widget and notification live on the main screen; on a multi-monitor setup they stay there.
- **Looks like Windows 11** — Mica, Acrylic, Mica Alt or solid background, light and dark themes, accent color, corner style,
  three sizes, a background from the album cover, four button styles, animation speed.
- English and Russian interface, tray icon, starts with Windows (on by default, can be turned off).
- **Tells you about new versions** — after it starts and then once a day TuneDock checks this repository's Releases. When there is a newer version,
  you get one Windows notification, and the tray menu and Settings → System show it with a link to the download page.
  Nothing is downloaded or installed by itself. Turn it off in Settings → System → *Check for updates*.

## Requirements

- Windows 11, 64-bit. Windows 10 version 2004 or later also works, with a solid background instead of Mica / Acrylic
  (those need Windows 11 22H2 or later); on Windows 10 the taskbar widget does not avoid taskbar icons.
- YouTube Music and built-in Spotify playback use the [Microsoft Edge WebView2 Runtime](https://developer.microsoft.com/microsoft-edge/webview2/).
  It is preinstalled on Windows 11; on Windows 10, install it if it is missing.

## Install

1. Download `TuneDock.zip` from the [latest release](https://github.com/A11ert/TuneDock/releases/latest) and unzip it anywhere.
2. Run `TuneDock.exe`. The .NET runtime is bundled in the exe.
3. The exe is not code-signed, so Windows may show *"Windows protected your PC"*. Download TuneDock only from this repository's
   Releases page and check that the SHA-256 in the release notes matches `Get-FileHash TuneDock.zip`. Then click **More info → Run anyway**.

## Usage

- **Click the mini player** (or left-click the ♪ tray icon) to open the library: volume, search and playlists.
  **Alt + ~** opens the same window at the mouse, with playback buttons — handy in games.
- **Right-click the tray icon** for *Show / hide mini player*, *Settings* and *Exit*. The gear in the library also opens Settings.
- **YouTube Music:** in the library, click the **person icon**, sign in, and close the sign-in window. Your playlists appear in the library.
- **Spotify:** turn on Settings → Spotify → *Built-in Spotify*, then click the **headphones icon** in the library. Sign in, pick music
  and close the window; the music keeps playing.

### Spotify playlists in My music

Spotify gives playlists only to apps registered on its developer site, and the owner of such an app needs **Spotify Premium**. One app works for
its owner and up to 5 more people; they can have free accounts.

1. The Premium owner opens [developer.spotify.com/dashboard](https://developer.spotify.com/dashboard) → **Create app**, any name and description.
2. **Redirect URI:** `http://127.0.0.1:43117/callback`. If asked which API you plan to use: **Web API**. Save.
3. For other people: **User Management** → add each one with the exact email of their Spotify account.
4. Copy the **Client ID** (not the client secret) into TuneDock: Settings → Spotify → *Spotify playlists in My music* → **Connect**, and sign in
   with your own Spotify account in the browser. Do not post the Client ID publicly.

What to expect: a click on a song starts it in the built-in Spotify in about 5 seconds; after it Spotify plays similar songs. **Play all** plays
the playlist itself. Playlists made by Spotify show no songs in TuneDock, but *Play all* works. The sign-in lasts about 6 months, then connect again.
The built-in Spotify has its own sign-in: the first time it opens so that you can sign in there.

<p align="center"><img src="docs/settings.png" width="640" alt="Settings window with Acrylic background"></p>

<p align="center"><img src="docs/mini-white.png" width="472" alt="Mini player with a white accent color"></p>

## Privacy

- TuneDock has no server of its own and no telemetry.
- Its data stays on your computer, in `%AppData%\TuneDock`: settings, window position, an error log, cached playlist and song lists,
  song lyrics (`lyrics`, if you turn them on), the built-in player's browser profile (`webview`) with your YouTube Music sign-in cookies
  and, if you use the built-in Spotify, its own browser profile (`spotify-webview`) with your Spotify sign-in cookies. Do not share or copy that folder.
  The only other thing it writes is its *Start with Windows* entry in `HKCU\Software\Microsoft\Windows\CurrentVersion\Run`.
- The side mouse button option (off by default) uses a system-wide mouse hook only to catch that one button; nothing is recorded
  or sent. With the option off there is no hook.
- To show your playlists, TuneDock sends requests to `music.youtube.com` with the sign-in of the built-in player
  and loads song covers from Google's image servers. The built-in player is the YouTube Music website running in WebView2:
  like any browser tab, it connects to Google's servers, and Google sees what you play, the same as on the website.
- To check for a new version, TuneDock asks `api.github.com` for the number of the latest TuneDock release about a minute after it starts and then once a day (if GitHub can't be reached, it tries again an hour later).
  The request carries only the TuneDock version; like any website, GitHub sees your IP address.
  Settings → System → *Check for updates* turns this off.
- With *Song lyrics above the player* on (off by default), TuneDock asks `lrclib.net` for the lyrics of whatever is playing
  in Windows' media controls — any player, videos in your browser included — once it has played for a moment:
  the request carries its title, artist (or channel), length and the TuneDock version; like any website, LRCLIB sees your IP address.
  Lyrics it finds are kept in `%AppData%\TuneDock\lyrics` and that song isn't asked for again; one it didn't find is asked again
  after a week, and a request that failed is repeated (at most twice, then the next time the song plays).
  The folder stays when you turn the option off; delete it to clear it.
- So that YouTube Music doesn't stop with "Are you still listening?" while you are at the PC, TuneDock tells the built-in player
  when you last used the mouse or keyboard (anywhere in Windows). YouTube Music sends this to Google while music plays
  (when a song starts and in its regular playback reports), as it does for activity on its own page.
  When there has been no mouse or keyboard input for about 40 minutes (counting the length of the next song), it asks as usual.
- The built-in Spotify (off by default) is the regular `open.spotify.com` website running in WebView2, with its own profile
  `%AppData%\TuneDock\spotify-webview` that holds your Spotify sign-in cookies (and, if you sign in with Google, Apple or Facebook,
  that account's cookies too). Like any browser tab, it connects to Spotify's servers, and Spotify sees what you play, the same as
  on the website. TuneDock does not run scripts on that page, read its content or click anything in it: it opens the site, reads
  the page title (song • artist) to tell which player is playing, and sends play / pause / next / previous / seek through
  Windows media controls, like the keyboard media keys; the music volume slider changes its volume in the Windows volume mixer.
  "Leave site?" prompts are answered automatically, and the site's other pop-up dialogs are not shown.
  Turning the option off closes the Spotify window and keeps the profile; delete the `spotify-webview` folder to remove it.
- Spotify playlists in the library (only if you connect them): you sign in on `accounts.spotify.com` in your default browser; TuneDock never sees
  your password and waits for the answer on `127.0.0.1` (this computer only). Then it asks `api.spotify.com` for your name, playlists, Liked Songs
  and their songs when you open the library or a playlist (read-only), and loads covers from Spotify's image servers. The sign-in and the Client ID
  are kept in `%AppData%\TuneDock\spotify.dat`, encrypted by Windows for your account; playlists and songs are kept in memory only.
  A click on a song or *Play all* opens its page in the built-in Spotify (or in your default browser if the built-in Spotify is off).
- **Sign out:** right-click the tray icon → *Sign out of YouTube Music* (the item appears only while you are signed in).
  This removes the sign-in cookies and cached playlists from TuneDock; to also end the session on Google's side,
  remove it in your Google Account → Security → Your devices.
  For Spotify: Settings → Spotify → *Sign out of built-in Spotify* closes the built-in Spotify (the music stops) and deletes its `spotify-webview`
  profile; to also end the session on Spotify's side, use *Sign out everywhere* in your Spotify account settings.
  *Disconnect* there removes the sign-in used for the playlists; to revoke it on Spotify's side too, remove the app at
  [spotify.com/account/apps](https://www.spotify.com/account/apps/).
- **Uninstall:** turn off *Start with Windows* (Settings → System), right-click the tray icon → *Exit*,
  then delete `TuneDock.exe`, the `%AppData%\TuneDock` folder and `%TEMP%\.net\TuneDock`.

## Build from source

You need the [.NET 8 SDK](https://dotnet.microsoft.com/download/dotnet/8.0) on Windows.

```powershell
dotnet run
```

Single-file release build (the Releases contain this `TuneDock.exe`, zipped as `TuneDock.zip`):

```powershell
dotnet publish -c Release -r win-x64 --self-contained true -p:PublishSingleFile=true -p:IncludeNativeLibrariesForSelfExtract=true -p:DebugType=none -o publish
```

| File | What it does |
|---|---|
| `MiniWindow.xaml(.cs)` | the mini player: cover, title, buttons, edge docking, taskbar mode |
| `BarWindow.xaml(.cs)` | the taskbar widget |
| `LibraryWindow.xaml(.cs)` | volume sliders, search, playlists and songs |
| `PlayerWindow.xaml(.cs)` | the hidden built-in YouTube Music (WebView2) |
| `SpotifyWindow.xaml(.cs)` | the optional built-in Spotify: the Spotify website in WebView2, kept off-screen like the YouTube Music one |
| `Media.cs` | what is playing in Windows (any player) |
| `YouTube.cs` | playlists and songs from YouTube Music |
| `Spotify.cs` | playlists and songs from Spotify (Web API): sign-in, requests |
| `Volume.cs`, `VolumeHint.cs` | Windows volume and music-only volume, mouse wheel volume |
| `Hotkey.cs`, `SideButton.cs` | the system-wide shortcut and the side mouse button that open the player at the mouse |
| `TrackToast.xaml(.cs)` | the track change notification |
| `SettingsWindow.xaml(.cs)`, `Settings.cs`, `Theme.cs`, `Glass.cs` | settings, colors, Mica / Acrylic |
| `Anim.cs` | animations |
| `Fullscreen.cs` | detects games and fullscreen video |
| `Tray.cs`, `Autostart.cs` | tray icon and its menu, *Start with Windows* |
| `Updates.cs` | checks GitHub for a new version |
| `Lyrics.cs`, `LyricsWindow.xaml(.cs)` | song lyrics from LRCLIB and the panel above the player |
| `Cache.cs` | playlists and songs saved on disk |
| `App.xaml(.cs)` | shared styles, single instance, error log |
| `Loc.cs` | English and Russian texts |

Code comments are in Russian.

## Credits

- Look and layout inspired by [FluentFlyout](https://github.com/unchihugo/FluentFlyout). TuneDock is a separate app and does not contain FluentFlyout code.
- [NAudio](https://github.com/naudio/NAudio) for volume control, [Microsoft WebView2](https://developer.microsoft.com/microsoft-edge/webview2/) for the built-in players.

## Disclaimer

TuneDock is an independent project. It is not affiliated with, endorsed by or sponsored by Google, YouTube, Spotify, Microsoft
or the FluentFlyout project. YouTube and YouTube Music are trademarks of Google LLC, Spotify is a trademark of Spotify AB,
Windows and Microsoft Edge are trademarks of Microsoft Corporation; other names belong to their owners and are used only to describe compatibility.

The built-in player is the regular YouTube Music website running inside the app with your own account. To list your playlists and songs,
TuneDock uses the same internal, undocumented YouTube Music interface as the website, with that sign-in. This is unofficial:
it can stop working at any time, and you use it at your own risk and subject to YouTube's Terms of Service.

The built-in Spotify is the regular Spotify website running inside the app with your own account. TuneDock does not script that page.
This is unofficial too: the feature can stop working at any time, and you use it at your own risk and subject to Spotify's Terms of Use.
Spotify playlists use the Spotify Web API under the Client ID you enter; its owner is bound by the
[Spotify Developer Terms](https://developer.spotify.com/terms).

## License

TuneDock is released under the [MIT License](LICENSE), © 2026 A11ert. The release build includes the Microsoft WebView2 SDK, NAudio
and the .NET runtime; their licenses are in [THIRD-PARTY-NOTICES.txt](THIRD-PARTY-NOTICES.txt).

## На русском

TuneDock — мини-плеер для Windows 11 поверх всех окон. Показывает, что играет в любом плеере (Spotify, YouTube Music, браузер),
прячется за край экрана или встраивается в панель задач и воспроизводит плейлисты YouTube Music без вкладки браузера.

**Установка:** скачайте `TuneDock.zip` со страницы [последнего релиза](https://github.com/A11ert/TuneDock/releases/latest),
распакуйте и запустите `TuneDock.exe`. Если появится окно «Система Windows защитила ваш компьютер», нажмите «Подробнее» →
«Выполнить в любом случае».

**Плеер у мыши, хоть в игре:** Alt + Ё открывает прямо у мыши окно с текущей песней, кнопками, громкостью и плейлистами.
В нём пробел — пауза, ← → — песни, ↑ ↓ — громкость; ещё раз Alt + Ё или Esc — закрыть, и фокус вернётся игре.
Сочетание меняется или выключается в Settings → System; там же можно назначить боковую кнопку мыши.
Колесо мыши над мини-плеером или виджетом меняет громкость музыки.

**♥ у названия песни** (в мини-плеере и в окне у мыши) добавляет играющую песню в «Понравившуюся музыку» или убирает её.
Сердечко видно, только когда играет встроенный YouTube Music и вы вошли в аккаунт.

**Встроенный Spotify** (по умолчанию выключен): обычный сайт Spotify (open.spotify.com) в окне внутри TuneDock — приложение Spotify
не нужно, подходит и бесплатный аккаунт. Включите Settings → Spotify → *Built-in Spotify*, откройте его кнопкой с наушниками в окне плейлистов,
войдите, включите музыку и закройте окно — музыка играет дальше и видна в мини-плеере, как музыка из любого другого плеера.
Встроенные Spotify и YouTube Music не играют одновременно: включили один — второй встаёт на паузу (другие программы не трогаются).
Пока он запущен, программе нужно ещё ~600 МБ памяти; выключили — окно Spotify
закрывается, а профиль остаётся (удалите папку `spotify-webview`, чтобы убрать вход). Вход хранится в отдельном профиле
`%AppData%\TuneDock\spotify-webview` (если входили через Google, Apple или Facebook — там и их cookie); Spotify видит, что вы слушаете,
как на сайте. TuneDock не запускает скриптов на этой странице, не читает её содержимое и ничего на ней не нажимает: открывает сайт,
читает заголовок страницы (песня • исполнитель), чтобы понять, какой плеер играет, и управляет музыкой через медиа-кнопки Windows
(пауза, песни, перемотка — как медиа-клавиши клавиатуры); ползунок громкости музыки меняет громкость окна в микшере Windows.
Выйти: Settings → Spotify → *Sign out of built-in Spotify* — закрывает встроенный Spotify (музыка останавливается) и стирает его профиль; чтобы завершить вход
и на стороне Spotify — «Выйти везде» в настройках аккаунта Spotify. Это неофициально: Spotify — товарный знак Spotify AB, встроенный Spotify может перестать работать в любой момент.

**Плейлисты Spotify в «Моей музыке»** (по желанию): под плейлистами YouTube Music появляются ваши плейлисты и «Любимые треки» Spotify. Нажмите на песню —
через ~5 секунд она играет во встроенном Spotify, в том числе на бесплатном аккаунте; после неё Spotify ставит похожие. Кнопка «Играть всё» включает сам плейлист.
Нужен Client ID: владелец **Premium** создаёт приложение на [developer.spotify.com/dashboard](https://developer.spotify.com/dashboard)
(Redirect URI — `http://127.0.0.1:43117/callback`, API — Web API), в **User Management** добавляет почту Spotify каждого, кто будет пользоваться (до 5 человек,
им хватит бесплатного аккаунта), и копирует **Client ID** (не Client Secret). Вставьте его в Settings → Spotify → **Connect** и войдите в браузере в свой аккаунт.
Вход хранится в `%AppData%\TuneDock\spotify.dat`, зашифрован Windows; пароль TuneDock не видит, плейлисты и песни на диск не пишет. Раз в полгода Spotify просит войти заново.
Отключить: Settings → Spotify → **Disconnect**.

**Текст песни** (по умолчанию выключен, включается в Settings → Mini player): панель над мини-плеером
или виджетом с таким же фоном, как у плеера (размытая обложка), в ней четыре строчки песни — та, что поют, яркая, и текст едет вверх по ходу песни. Клики проходят сквозь панель;
на паузе, в играх и пока открыты плейлисты она гаснет. Текст берётся с [LRCLIB](https://lrclib.net): туда уходят название, исполнитель (или канал)
и длина того, что играет, — в любом плеере, видео в браузере тоже, и версия TuneDock (сайт видит ваш IP-адрес). Ищет, только пока играет,
а не стоит на паузе. Найденное хранится в `%AppData%\TuneDock\lyrics`, и эту песню больше не спрашивает; ненайденную спросит снова
через неделю. При выключении папка остаётся — удалите её, чтобы очистить. У песен без текста панели нет.

**«Вы ещё слушаете?»:** чтобы YouTube Music не вставал на паузу, пока вы за компьютером, TuneDock сообщает встроенному плееру,
когда вы последний раз трогали мышь или клавиатуру (в любой программе); YouTube Music передаёт это Google, пока играет музыка
(в начале песни и в регулярных отчётах о воспроизведении). Если мышь и клавиатуру не трогали около 40 минут (с учётом длины
следующей песни), он спросит, как обычно.

**Новые версии:** через минуту после запуска и потом раз в день (если GitHub не ответил — через час) TuneDock спрашивает у `api.github.com` номер последнего релиза (в запросе — только версия TuneDock).
Вышла новая — одно уведомление Windows, пункт в меню значка и ссылка в Settings → System. Сама программа ничего не скачивает
и не устанавливает. Выключить: Settings → System → *Check for updates*.

**Язык:** по умолчанию интерфейс английский. Щёлкните правой кнопкой по значку ноты в трее → Settings → System → Language → «Русский».
