using Avalonia;
using Avalonia.Controls;
using Avalonia.Media;

namespace PictureMobver.App.Features.Gallery;

/// <summary>Summary shown before a download list is written to the persistent queue.</summary>
internal sealed record GalleryQueueManifest(
    int UniqueCount,
    int AlreadyQueued,
    int AlreadyLocal,
    int NewCandidates,
    IReadOnlyList<string> SourceBreakdown,
    int StartPage,
    int MaxPagesPerSource,
    bool UserSelectedPageLimit,
    bool ScanComplete,
    IReadOnlyList<string> ScanWarnings);

/// <summary>Confirmation dialog for the download-list manifest; no queue mutation happens here.</summary>
internal static class GalleryQueueConfirmationDialog
{
    public static async Task<bool> ShowAsync(Window owner, GalleryQueueManifest manifest)
    {
        var dialog = new Window
        {
            Title = "Review download list",
            Width = 560,
            Height = 470,
            MinWidth = 480,
            MinHeight = 400,
            CanResize = false,
            WindowStartupLocation = WindowStartupLocation.CenterOwner,
            Background = new SolidColorBrush(Color.Parse("#1C1F25")),
            Foreground = new SolidColorBrush(Color.Parse("#E8EAF0"))
        };

        var content = new StackPanel { Margin = new Thickness(20), Spacing = 12 };
        content.Children.Add(new TextBlock
        {
            Text = manifest.ScanComplete
                ? "Download list is ready"
                : manifest.UserSelectedPageLimit ? "Limited download list is ready" : "Partial download list is ready",
            FontSize = 18,
            FontWeight = FontWeight.Bold
        });
        content.Children.Add(new TextBlock
        {
            Text =
                $"Start page: {manifest.StartPage:N0}\nPage depth per source: {(manifest.UserSelectedPageLimit ? manifest.MaxPagesPerSource.ToString("N0") : "until end / safety cap")}\nUnique posts collected: {manifest.UniqueCount:N0}\nAlready present in queue: {manifest.AlreadyQueued:N0}\nAlready available locally: {manifest.AlreadyLocal:N0}\nNew queue candidates: {manifest.NewCandidates:N0}",
            FontSize = 13,
            TextWrapping = TextWrapping.Wrap
        });
        content.Children.Add(new TextBlock
        {
            Text = "By source",
            FontWeight = FontWeight.SemiBold,
            Foreground = new SolidColorBrush(Color.Parse("#AAB0BC"))
        });
        var sourceList = new StackPanel { Spacing = 5 };
        foreach (var source in manifest.SourceBreakdown)
            sourceList.Children.Add(new TextBlock { Text = source, FontSize = 12 });
        content.Children.Add(sourceList);
        content.Children.Add(new TextBlock
        {
            Text =
                "SHA-256 content duplicates are checked when the file is downloaded. Posts already in the queue are counted above. No downloads will start automatically.",
            FontSize = 11,
            Foreground = new SolidColorBrush(Color.Parse("#9299A6")),
            TextWrapping = TextWrapping.Wrap
        });
        if (!manifest.ScanComplete)
        {
            content.Children.Add(new TextBlock
            {
                Text = manifest.ScanWarnings.Count > 0
                    ? "One or more source pages could not be read after retries. Complete pages collected before the error are preserved; later pages for the affected source were not skipped."
                    : manifest.UserSelectedPageLimit
                        ? "The requested page limit was reached for at least one source. Results beyond this depth were not scanned."
                        : "Warning: at least one source reached the safety limit. This list may be incomplete.",
                FontSize = 11,
                Foreground = new SolidColorBrush(Color.Parse("#F0C080")),
                TextWrapping = TextWrapping.Wrap
            });

            foreach (var warning in manifest.ScanWarnings.Take(5))
                content.Children.Add(new TextBlock
                {
                    Text = warning,
                    FontSize = 10,
                    Foreground = new SolidColorBrush(Color.Parse("#D0A8A8")),
                    TextWrapping = TextWrapping.Wrap
                });
        }

        var buttons = new StackPanel
        {
            Orientation = Avalonia.Layout.Orientation.Horizontal,
            HorizontalAlignment = Avalonia.Layout.HorizontalAlignment.Right,
            Spacing = 8,
            Margin = new Thickness(0, 12, 0, 0)
        };
        var cancel = new Button { Content = "Cancel", MinWidth = 100 };
        cancel.Click += (_, _) => dialog.Close(false);
        var confirm = new Button { Content = "Add to queue", MinWidth = 120, IsDefault = true };
        confirm.Click += (_, _) => dialog.Close(true);
        buttons.Children.Add(cancel);
        buttons.Children.Add(confirm);
        content.Children.Add(buttons);
        dialog.Content = new ScrollViewer { Content = content };
        return await dialog.ShowDialog<bool>(owner);
    }
}