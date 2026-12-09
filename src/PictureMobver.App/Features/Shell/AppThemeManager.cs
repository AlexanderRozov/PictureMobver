using Avalonia;
using Avalonia.Media;
using Avalonia.Styling;
using PictureMobver.App.Configuration;

namespace PictureMobver.App.Features.Shell;

/// <summary>Applies the application palette through dynamic Avalonia resources.</summary>
internal static class AppThemeManager
{
    public static void Apply(AppThemeSettings settings)
    {
        ArgumentNullException.ThrowIfNull(settings);
        var application = global::Avalonia.Application.Current;
        if (application is null)
            return;

        var light = settings.Theme.Equals("Light", StringComparison.OrdinalIgnoreCase);
        application.RequestedThemeVariant = light ? ThemeVariant.Light : ThemeVariant.Dark;
        var palette = light ? LightPalette : DarkPalette;
        foreach (var entry in palette)
            application.Resources[entry.Key] = new SolidColorBrush(Color.Parse(entry.Value));

        application.Resources["AccentBrush"] =
            new SolidColorBrush(Color.Parse(GetAccent(settings.Accent, light)));
    }

    public static IBrush GetBrush(string key, string fallback) =>
        Avalonia.global::Avalonia.Application.Current?.Resources[key] as IBrush ??
        new SolidColorBrush(Color.Parse(fallback));

    private static string GetAccent(string accent, bool light) =>
        (accent.ToLowerInvariant(), light) switch
        {
            ("violet", true) => "#7048C8",
            ("violet", false) => "#A78BFA",
            ("teal", true) => "#087F75",
            ("teal", false) => "#35C4B3",
            (_, true) => "#245FDB",
            _ => "#6D9EFF"
        };

    private static readonly IReadOnlyDictionary<string, string> DarkPalette =
        new Dictionary<string, string>
        {
            ["AppBackgroundBrush"] = "#15171B",
            ["SurfaceBrush"] = "#1C1F25",
            ["ElevatedSurfaceBrush"] = "#202329",
            ["PreviewSurfaceBrush"] = "#0D0F12",
            ["PrimaryTextBrush"] = "#E8EAF0",
            ["SecondaryTextBrush"] = "#AAB0BC",
            ["MutedTextBrush"] = "#9299A6",
            ["SubtleTextBrush"] = "#727B8A",
            ["BorderBrush"] = "#303640",
            ["ErrorBrush"] = "#E05252",
            ["WarningBrush"] = "#F0A35A",
            ["SuccessBrush"] = "#55B879",
            ["ErrorTextBrush"] = "#F0A0A0",
            ["SuccessSurfaceBrush"] = "#244A38",
            ["SuccessTextBrush"] = "#A7E3BC",
            ["CheckboxOverlayBrush"] = "#D91C1F25"
        };

    private static readonly IReadOnlyDictionary<string, string> LightPalette =
        new Dictionary<string, string>
        {
            ["AppBackgroundBrush"] = "#F2F4F8",
            ["SurfaceBrush"] = "#FFFFFF",
            ["ElevatedSurfaceBrush"] = "#E9EDF3",
            ["PreviewSurfaceBrush"] = "#DDE3EC",
            ["PrimaryTextBrush"] = "#202632",
            ["SecondaryTextBrush"] = "#4C5665",
            ["MutedTextBrush"] = "#657184",
            ["SubtleTextBrush"] = "#7D8795",
            ["BorderBrush"] = "#D1D9E4",
            ["ErrorBrush"] = "#C9363E",
            ["WarningBrush"] = "#A96514",
            ["SuccessBrush"] = "#24854B",
            ["ErrorTextBrush"] = "#A12B33",
            ["SuccessSurfaceBrush"] = "#DDF3E4",
            ["SuccessTextBrush"] = "#176B3A",
            ["CheckboxOverlayBrush"] = "#D9FFFFFF"
        };
}
