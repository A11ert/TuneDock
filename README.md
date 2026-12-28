<p align="center">
  <img src="docs/hero.webp" alt="TuneDock above the Windows taskbar">
</p>

<p align="center">
  <a href="https://github.com/A11ert/TuneDock/releases/latest"><img src="https://img.shields.io/github/v/release/A11ert/TuneDock?label=version&color=8b5cf6" alt="Version"></a>
  <a href="https://github.com/A11ert/TuneDock/releases"><img src="https://img.shields.io/github/downloads/A11ert/TuneDock/total?label=downloads&color=2f6df6" alt="Downloads"></a>
  <a href="LICENSE"><img src="https://img.shields.io/badge/license-MIT-444" alt="MIT License"></a>
</p>

<p align="center"><b>English</b> · <a href="docs/README.ru.md">Русский</a></p>

**TuneDock is a small music player that always stays at hand.** It shows what's playing in any app, lives on your desktop
or right in the taskbar, and plays YouTube Music or Spotify without a browser tab. Free and open source.

## Install

<a href="https://github.com/A11ert/TuneDock/releases/latest/download/TuneDock.zip"><img src="https://img.shields.io/badge/Download-TuneDock.zip-8b5cf6?style=for-the-badge" alt="Download TuneDock.zip"></a>

1. Download **[TuneDock.zip](https://github.com/A11ert/TuneDock/releases/latest/download/TuneDock.zip)** and unzip it anywhere.
2. Run **TuneDock.exe**. The mini player appears on your screen.
3. If Windows shows *"Windows protected your PC"*, click **More info → Run anyway**. It appears because the app is not code-signed;
   the file's SHA-256 is in the [release notes](https://github.com/A11ert/TuneDock/releases/latest).

On Windows 11 there is nothing else to install. TuneDock starts with Windows; you can turn that off in **Settings → System**.
When a new version comes out, TuneDock tells you: click **Update** in **Settings → System**. Your settings are kept.
Versions up to 1.2.1 have no such button: exit TuneDock and replace `TuneDock.exe` with the new one.

## What it can do

- **Works with any player:** Spotify, YouTube Music, browsers and more
- **Sits in the taskbar** as a small widget, or **hides behind the screen edge** until you need it
- **Plays YouTube Music or Spotify itself**, with your playlists and search
- **Opens at your mouse** with Alt + ~, even in games
- **Separate volume for music**, so your game and calls stay as they are
- **Lyrics in sync** above the player (off by default)
- **Your colors:** light and dark themes, Mica and Acrylic, accent colors, sizes
- **Stays out of the way:** hides in games and fullscreen video

## In your taskbar

Drag the player onto the taskbar and it becomes a widget. Scroll over it to change the music volume, drag it up to get the player back.

<p align="center">
  <img src="docs/widget.webp" width="800" alt="TuneDock widget in the Windows taskbar">
</p>

## Your music, without a browser tab

- **YouTube Music:** click the player, then the **person icon**, and sign in.
- **Spotify:** right-click the ♪ icon near the clock → **Settings → Music → Spotify**. A free account works.

<table align="center">
  <tr>
    <td align="center"><img src="docs/my-music.webp" width="400" alt="Songs of a playlist in My music"><br>Click the player: volume, search and playlists</td>
    <td align="center"><img src="docs/at-mouse.webp" width="400" alt="The player opened at the mouse"><br>Press <b>Alt + ~</b>: the same window at your mouse</td>
  </tr>
</table>

### Spotify playlists in My music

They need a one-time setup with a Client ID: [4 steps](docs/GUIDE.md#spotify-playlists-in-my-music).
Without it, Spotify still plays and search works.

## Make it yours

<table align="center">
  <tr>
    <td align="center"><img src="docs/dark.webp" width="400" alt="Dark theme with a purple accent"><br>Dark</td>
    <td align="center"><img src="docs/light.webp" width="400" alt="Light theme with a green accent"><br>Light</td>
  </tr>
</table>

## More

- [All features and settings](docs/GUIDE.md#features)
- [Requirements, Windows 10](docs/GUIDE.md#requirements)
- [Privacy, sign out, uninstall](docs/GUIDE.md#privacy)
- [Build from source](docs/GUIDE.md#build-from-source)

Found a bug or have an idea? [Open an issue](https://github.com/A11ert/TuneDock/issues).

Unofficial. Not affiliated with Google, YouTube, Spotify or Microsoft ([details](docs/GUIDE.md#disclaimer)).
Look inspired by [FluentFlyout](https://github.com/unchihugo/FluentFlyout). [MIT License](LICENSE).
