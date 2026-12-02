using System.Drawing;
using System.Runtime.InteropServices;
using System.Windows.Forms;
using Microsoft.Win32;

namespace TuneDock;

// Значок у часов: клик — плейлисты, правый клик — меню
static class Tray
{
    static NotifyIcon? icon;
    static ContextMenuStrip? menu;
    static Action? onTheme;
    static bool lastLight;   // для какой темы панели задач нарисован значок
    [DllImport("user32.dll")] static extern bool DestroyIcon(IntPtr h);

    public static void Start(Action showLibrary, Action toggleMini, Action exit)
    {
        menu = new ContextMenuStrip();
        var playlists = menu.Items.Add("", null, (_, _) => showLibrary());
        var toggle = menu.Items.Add("", null, (_, _) => toggleMini());
        var settings = menu.Items.Add("", null, (_, _) => SettingsWindow.Open());
        var signOut = menu.Items.Add("", null, (_, _) => YouTube.SignOut());
        var quit = menu.Items.Add("", null, (_, _) => exit());

        // Тексты пунктов — на языке из настроек; обновляем каждый раз перед показом меню
        menu.Opening += (_, _) =>
        {
            playlists.Text = Loc.T("Playlists");
            toggle.Text = Loc.T("TrayToggle");
            settings.Text = Loc.T("Settings");
            signOut.Text = Loc.T("TraySignOut");
            signOut.Visible = YouTube.IsSignedIn || Cache.Playlists() != null;   // после запуска вход ещё не проверяли — смотрим память
            quit.Text = Loc.T("TrayExit");
        };

        icon = new NotifyIcon { Icon = MakeIcon(), Text = "TuneDock", ContextMenuStrip = menu, Visible = true };
        icon.MouseClick += (_, e) => { if (e.Button == MouseButtons.Left) showLibrary(); };

        // Тема панели задач сменилась — перерисовываем значок (только если цвет панели правда другой:
        // Theme.Changed приходит и на любую настройку, лишний раз новый значок не создаём)
        onTheme = () =>
        {
            if (icon == null || TaskbarLight() == lastLight) return;
            var old = icon.Icon;
            icon.Icon = MakeIcon();
            old?.Dispose();   // старый значок больше не нужен
        };
        Theme.Changed += onTheme;
    }

    // Подсказка при наведении — название трека (Windows разрешает не больше 63 символов)
    public static void SetText(string text)
    {
        if (icon != null) icon.Text = text.Length > 63 ? text[..60] + "..." : text;
    }

    public static void Stop()
    {
        if (onTheme != null) { Theme.Changed -= onTheme; onTheme = null; }
        if (icon != null)
        {
            icon.Visible = false;
            var ico = icon.Icon;
            icon.Dispose();
            ico?.Dispose();
            icon = null;
        }
        menu?.Dispose();
        menu = null;
    }

    // Рисуем значок-ноту из системного шрифта иконок, цвет — под панель задач
    static Icon MakeIcon()
    {
        var light = TaskbarLight();
        lastLight = light;
        using var bmp = new Bitmap(32, 32);
        using (var g = Graphics.FromImage(bmp))
        using (var fluent = new Font("Segoe Fluent Icons", 26, GraphicsUnit.Pixel))
        using (var mdl2 = new Font("Segoe MDL2 Assets", 26, GraphicsUnit.Pixel))
        {
            // на Windows 10 шрифта Fluent нет — System.Drawing молча подставляет обычный шрифт без значков; в MDL2 та же нота
            var font = fluent.Name == "Segoe Fluent Icons" ? fluent : mdl2;
            g.TextRenderingHint = System.Drawing.Text.TextRenderingHint.AntiAliasGridFit;
            var size = g.MeasureString("", font);
            g.DrawString("", font, light ? Brushes.Black : Brushes.White,
                         (32 - size.Width) / 2, (32 - size.Height) / 2);
        }
        var h = bmp.GetHicon();
        using var tmp = Icon.FromHandle(h);
        var result = (Icon)tmp.Clone();   // копия владеет своим handle
        DestroyIcon(h);                   // а этот освобождаем, иначе утечка GDI при каждой смене темы
        return result;
    }

    // Светлая ли панель задач (настройка Windows) — общая для значка и виджета в панели задач
    public static bool TaskbarLight() =>
        Registry.GetValue(@"HKEY_CURRENT_USER\Software\Microsoft\Windows\CurrentVersion\Themes\Personalize",
                          "SystemUsesLightTheme", 0) is int v && v == 1;
}
