<p align="center">
  <img src="docs/promo.png" alt="TuneDock — change how it looks, know what's playing, songs from your playlists, detailed configuration">
</p>

<p align="center">
  A mini music player for Windows 11. It shows what's playing in any app, sits on your desktop or in the taskbar,
  and plays YouTube Music or Spotify without a browser tab.
</p>

<p align="center">
  <a href="https://github.com/A11ert/TuneDock/releases/latest/download/TuneDock.zip"><img src="https://img.shields.io/badge/Download-TuneDock.zip-8b5cf6?style=for-the-badge" alt="Download TuneDock.zip"></a>
</p>

<p align="center">
  <a href="https://github.com/A11ert/TuneDock/releases"><img src="https://img.shields.io/github/downloads/A11ert/TuneDock/total?label=downloads" alt="Downloads"></a>
</p>

<p align="center"><b>English</b> · <a href="docs/README.ru.md">Русский</a></p>

## Install

1. **[Download TuneDock.zip](https://github.com/A11ert/TuneDock/releases/latest/download/TuneDock.zip)** and unzip it anywhere.
2. Run **TuneDock.exe**. The mini player appears on your screen.
3. If Windows shows *"Windows protected your PC"*, click **More info → Run anyway**. It appears because the app is not code-signed;
   the file's SHA-256 is in the [release notes](https://github.com/A11ert/TuneDock/releases/latest).

That's all: on Windows 11 there is nothing else to install.
TuneDock starts with Windows; you can turn that off in **Settings → System**.
To update, exit TuneDock and replace `TuneDock.exe` with the new one; your settings are kept.

## First steps

- **Play music in any app** and it shows up in the player.
- **Click the player** to open *My music*. Click the **person icon** and sign in to see your YouTube Music playlists.
- **Prefer Spotify?** Right-click the ♪ icon near the clock → **Settings → Music → Spotify**. A free account works.
- **Drag the player** to the screen edge to hide it, or onto the taskbar to turn it into a widget.
- **Press Alt + ~** to open the player at your mouse, even in games.

<p align="center">
  <img src="docs/taskbar.png" width="423" alt="Taskbar widget">
</p>

### Spotify playlists in My music

They need a one-time setup with a Client ID: [4 steps](docs/GUIDE.md#spotify-playlists-in-my-music).
Without it, Spotify still plays and search works.

## More

- [All features and settings](docs/GUIDE.md#features)
- [Requirements, Windows 10](docs/GUIDE.md#requirements)
- [Privacy, sign out, uninstall](docs/GUIDE.md#privacy)
- [Build from source](docs/GUIDE.md#build-from-source)

Unofficial. Not affiliated with Google, YouTube, Spotify or Microsoft ([details](docs/GUIDE.md#disclaimer)).
Look inspired by [FluentFlyout](https://github.com/unchihugo/FluentFlyout). [MIT License](LICENSE).
