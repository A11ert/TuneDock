# TuneDock

Мини-плеер поверх всех окон для Windows 11. Показывает, что сейчас играет, и даёт переключать треки. Клик по пустому месту открывает большое окно с плейлистами YouTube Music.

## Запуск

```powershell
dotnet run
```

## Вход через Google (плейлисты из аккаунта)

Программе нужен свой ключ Google. Его делают один раз, примерно за 5 минут.

1. Откройте https://console.cloud.google.com и создайте проект, например `TuneDock`.
2. **APIs & Services → Library**: найдите **YouTube Data API v3** и нажмите **Enable**.
3. **Google Auth Platform** (OAuth consent screen) → **Get started**:
   - App name: `TuneDock`, support email: ваша почта;
   - Audience: **External**;
   - Contact email: ваша почта → **Create**.
4. **Audience → Test users → Add users**: добавьте свою почту Google.
5. **Clients → Create client**:
   - Application type: **Desktop app** → **Create**;
   - нажмите **Download JSON**.
6. Переименуйте скачанный файл в `client_secret.json` и положите в папку
   `%AppData%\TuneDock\`
   (её откроет сама программа, если нажать значок человека, пока ключа нет).
7. В большом окне нажмите значок человека. Откроется браузер: выберите аккаунт.
   Появится «Google hasn't verified this app»: нажмите **Continue** и разрешите доступ.

После входа в списке появятся «Понравившаяся музыка» и все ваши плейлисты.

Пока приложение в Google в режиме **Testing**, вход действует 7 дней, потом нажмите значок человека ещё раз.

## Файлы

| Файл | Что делает |
|---|---|
| `MiniWindow.xaml(.cs)` | мини-окно: обложка, название, кнопки |
| `LibraryWindow.xaml(.cs)` | большое окно: поиск, плейлисты |
| `Media.cs` | что сейчас играет в Windows (любой плеер) |
| `YouTube.cs` | вход через Google и список плейлистов |
| `Glass.cs` | стеклянный фон Windows 11 |
