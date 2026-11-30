using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.ApplicationLifetimes;
using Avalonia.Markup.Xaml;
using Avalonia.Platform;

namespace PictureMobver.App;

public sealed partial class App : Avalonia.Application
{
    private TrayIcon? _trayIcon;
    private MemoryStream? _trayIconStream;

    public override void Initialize() => AvaloniaXamlLoader.Load(this);

    public override void OnFrameworkInitializationCompleted()
    {
        if (ApplicationLifetime is IClassicDesktopStyleApplicationLifetime desktop)
        {
            var window = new MainWindow();
            desktop.ShutdownMode = ShutdownMode.OnExplicitShutdown;
            desktop.MainWindow = window;

            // A tiny embedded ICO keeps the tray feature independent from external asset files.
            byte[] iconBytes =
            [
                0, 0, 1, 0, 1, 0, 1, 1, 0, 0, 1, 0, 32, 0, 48, 0, 0, 0, 22, 0, 0, 0,
                40, 0, 0, 0, 1, 0, 0, 0, 2, 0, 0, 0, 1, 0, 32, 0, 0, 0, 0, 0, 4, 0, 0, 0,
                0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 255, 96, 190, 255, 0, 0, 0, 0
            ];
            _trayIconStream = new MemoryStream(iconBytes, writable: false);
            _trayIcon = new TrayIcon
            {
                Icon = new WindowIcon(_trayIconStream),
                ToolTipText = "PictureMobver · background downloads",
                IsVisible = true
            };
            _trayIcon.Clicked += (_, _) => RestoreWindow(window);

            var menu = new NativeMenu();
            var openItem = new NativeMenuItem("Open PictureMobver");
            openItem.Click += (_, _) => RestoreWindow(window);
            var exitItem = new NativeMenuItem("Exit");
            exitItem.Click += (_, _) =>
            {
                window.CloseApplication();
                desktop.Shutdown();
            };
            menu.Items.Add(openItem);
            menu.Items.Add(new NativeMenuItemSeparator());
            menu.Items.Add(exitItem);
            _trayIcon.Menu = menu;
            TrayIcon.SetIcons(this, new TrayIcons { _trayIcon });
        }

        base.OnFrameworkInitializationCompleted();
    }

    private static void RestoreWindow(MainWindow window)
    {
        window.Show();
        window.WindowState = WindowState.Normal;
        window.Activate();
    }
}
