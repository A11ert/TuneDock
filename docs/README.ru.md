<p align="center">
  <img src="hero.webp" alt="TuneDock над панелью задач Windows">
</p>

<p align="center">
  <a href="https://github.com/A11ert/TuneDock/releases/latest"><img src="https://img.shields.io/github/v/release/A11ert/TuneDock?label=version&color=8b5cf6" alt="Version"></a>
  <a href="https://github.com/A11ert/TuneDock/releases"><img src="https://img.shields.io/github/downloads/A11ert/TuneDock/total?label=downloads&color=2f6df6" alt="Downloads"></a>
  <a href="../LICENSE"><img src="https://img.shields.io/badge/license-MIT-444" alt="MIT License"></a>
</p>

<p align="center"><a href="../README.md">English</a> · <b>Русский</b></p>

**TuneDock — маленький музыкальный плеер, который всегда под рукой.** Показывает, что играет в любой программе, стоит на рабочем столе
или прямо в панели задач и включает YouTube Music или Spotify без вкладки браузера. Бесплатный, с открытым кодом.

## Установка

<a href="https://github.com/A11ert/TuneDock/releases/latest/download/TuneDock.zip"><img src="https://img.shields.io/badge/%D0%A1%D0%BA%D0%B0%D1%87%D0%B0%D1%82%D1%8C-TuneDock.zip-8b5cf6?style=for-the-badge" alt="Скачать TuneDock.zip"></a>

1. Скачайте **[TuneDock.zip](https://github.com/A11ert/TuneDock/releases/latest/download/TuneDock.zip)** и распакуйте в любую папку.
2. Запустите **TuneDock.exe**. На экране появится мини-плеер.
3. Если Windows покажет «Система Windows защитила ваш компьютер», нажмите **Подробнее → Выполнить в любом случае**. Окно появляется,
   потому что у программы нет цифровой подписи; SHA-256 файла есть в [описании релиза](https://github.com/A11ert/TuneDock/releases/latest).

**Русский язык:** правой кнопкой по значку ♪ у часов → **Settings → System → Language → Русский**.

На Windows 11 больше ничего ставить не нужно. TuneDock запускается вместе с Windows; выключить можно в **Настройки → Система**.
Когда выйдет новая версия, TuneDock сообщит: нажмите **Обновить** в **Настройки → Система**. Настройки сохранятся.
В версиях до 1.2.1 включительно такой кнопки нет: закройте TuneDock и замените `TuneDock.exe` новым.

## Что умеет

- **Работает с любым плеером:** Spotify, YouTube Music, браузеры и другие
- **Встаёт на панель задач** маленьким виджетом или **прячется за край экрана**, пока не понадобится
- **Сам играет YouTube Music или Spotify**, с вашими плейлистами и поиском
- **Открывается у мыши** по Alt + Ё, даже в играх
- **Отдельная громкость музыки:** игра и звонки остаются как были
- **Текст песни** над плеером, строчка в строчку (по умолчанию выключен)
- **Ваши цвета:** светлая и тёмная темы, Mica и стекло, цвет акцента, размеры
- **Не мешает:** прячется в играх и полноэкранном видео

## На панели задач

Перетащите плеер на панель задач, и он станет виджетом. Колесо мыши над ним меняет громкость музыки; потяните вверх, и вернётся обычный плеер.

<p align="center">
  <img src="widget.webp" width="800" alt="Виджет TuneDock на панели задач Windows">
</p>

## Ваша музыка без вкладки браузера

- **YouTube Music:** нажмите на плеер, потом на **значок человека**, и войдите.
- **Spotify:** правой кнопкой по значку ♪ у часов → **Настройки → Музыка → Spotify**. Хватит бесплатного аккаунта.

<table align="center">
  <tr>
    <td align="center"><img src="my-music.webp" width="400" alt="Песни плейлиста в «Моей музыке»"><br>Клик по плееру: громкость, поиск и плейлисты</td>
    <td align="center"><img src="at-mouse.webp" width="400" alt="Плеер, открытый у мыши"><br><b>Alt + Ё</b>: то же окно прямо у мыши</td>
  </tr>
</table>

### Плейлисты Spotify в «Моей музыке»

Их нужно один раз настроить, понадобится Client ID: [4 шага](GUIDE.ru.md#плейлисты-spotify-в-моей-музыке).
Без этого Spotify всё равно играет, и поиск работает.

## Настройте под себя

<table align="center">
  <tr>
    <td align="center"><img src="dark.webp" width="400" alt="Тёмная тема с фиолетовым акцентом"><br>Тёмная</td>
    <td align="center"><img src="light.webp" width="400" alt="Светлая тема с зелёным акцентом"><br>Светлая</td>
  </tr>
</table>

## Подробнее

- [Все возможности и настройки](GUIDE.ru.md#возможности)
- [Требования, Windows 10](GUIDE.ru.md#что-нужно)
- [Приватность, выход из аккаунта, удаление](GUIDE.ru.md#приватность)
- [Сборка из исходников](GUIDE.ru.md#сборка-из-исходников)

Нашли ошибку или есть идея? [Напишите здесь](https://github.com/A11ert/TuneDock/issues).

Неофициально. Не связано с Google, YouTube, Spotify и Microsoft ([подробнее](GUIDE.ru.md#отказ-от-ответственности)).
Внешний вид вдохновлён [FluentFlyout](https://github.com/unchihugo/FluentFlyout). [Лицензия MIT](../LICENSE).
