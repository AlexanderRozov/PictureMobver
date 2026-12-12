using Avalonia;
using PictureMobver.App.Localization;
using PictureMobver.App.UI;

namespace PictureMobver.App;

internal static class Program
{
    [STAThread]
    public static void Main(string[] args)
    {
        LanguageSetup.Apply();
        BuildAvaloniaApp().StartWithClassicDesktopLifetime(args);
    }

    public static AppBuilder BuildAvaloniaApp() =>
        AppBuilder.Configure<UI.App>()
            .UsePlatformDetect()
            .With(new Win32PlatformOptions
            {
                RenderingMode = new[]
                {
                    Win32RenderingMode.Vulkan
                }
            })
            .WithInterFont()
            .LogToTrace();
}