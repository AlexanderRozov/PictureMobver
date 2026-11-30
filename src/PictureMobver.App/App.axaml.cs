using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.ApplicationLifetimes;
using Avalonia.Markup.Xaml;
using Avalonia.Platform;

namespace PictureMobver.App;

public sealed partial class App : Avalonia.Application
{
    private TrayIcon? _trayIcon;
    private Stream? _windowIconStream;
    private Stream? _trayIconStream;

    public override void Initialize() => AvaloniaXamlLoader.Load(this);

    public override void OnFrameworkInitializationCompleted()
    {
        if (ApplicationLifetime is IClassicDesktopStyleApplicationLifetime desktop)
        {
            var iconUri = new Uri("avares://PictureMobver/Assets/picturemobver.ico");
            _windowIconStream = AssetLoader.Open(iconUri);
            var window = new MainWindow
            {
                Icon = new WindowIcon(_windowIconStream)
            };

            desktop.ShutdownMode = ShutdownMode.OnExplicitShutdown;
            desktop.MainWindow = window;

            // Keep the asset streams alive for the lifetime of the native icons.
            _trayIconStream = AssetLoader.Open(iconUri);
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
