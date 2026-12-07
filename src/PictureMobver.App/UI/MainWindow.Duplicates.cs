using Avalonia;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.Media;
using Avalonia.Media.Imaging;
using Avalonia.Platform;
using Avalonia.Platform.Storage;
using Avalonia.Threading;
using Avalonia.VisualTree;
using PictureMobver.App.Features.Duplicates;
using PictureMobver.App.Features.Retouch.Views;
using PictureMobver.Application.Catalog;
using PictureMobver.Application.Sources;
using PictureMobver.Core;
using PictureMobver.Core.Abstractions;
using PictureMobver.Core.Models;
using PictureMobver.Core.Duplicates;
using PictureMobver.Infrastructure.Caching;
using PictureMobver.Infrastructure.Downloads;
using PictureMobver.Infrastructure.Imaging;
using PictureMobver.Infrastructure.Sources;
using PictureMobver.Infrastructure.Duplicates;
using System.Collections.ObjectModel;
using System.Runtime.InteropServices;
using System.Threading.Channels;
using System.Text.Json;

namespace PictureMobver.App;

public sealed partial class MainWindow
{
    private void OpenDuplicateFinderWindow()
    {
        var window = new DuplicateFinderWindow();
        window.Closed += async (_, _) => await RefreshDuplicateHighlightsAsync();
        window.Show(this);
    }

    private async void ReviewDuplicateGroup_Click(object? sender, RoutedEventArgs e)
    {
        if (sender is not Control control || control.DataContext is not ImageFile image)
            return;
        try
        {
            var result = await _duplicateRepository.LoadLastCompletedScanAsync();
            var fullPath = Path.GetFullPath(image.FullPath);
            var group = result?.ExactGroups.Concat(result.VisualGroups).FirstOrDefault(candidate =>
                candidate.Files.Any(file => Path.GetFullPath(file.FullPath).Equals(fullPath, StringComparison.OrdinalIgnoreCase)));
            if (group is null)
            {
                StatusLabel.Text = "Duplicate group is no longer present in the last completed scan. Run Find duplicates again.";
                await RefreshDuplicateHighlightsAsync();
                return;
            }
            await new DuplicateReviewWindow(group, _duplicateRepository).ShowDialog(this);
            await RefreshDuplicateHighlightsAsync();
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or InvalidOperationException)
        {
            StatusLabel.Text = $"Could not open duplicate review: {ex.Message}";
        }
    }

    private async Task RefreshDuplicateHighlightsAsync()
    {
        try
        {
            var result = await _duplicateRepository.LoadLastCompletedScanAsync();
            var labels = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
            if (result is not null)
            {
                foreach (var file in result.Files)
                    labels[Path.GetFullPath(file.FullPath)] = "UNIQUE · scanned, no duplicate match";
                for (var index = 0; index < result.ExactGroups.Count; index++)
                {
                    var group = result.ExactGroups[index];
                    var label = $"EXACT DUPLICATE · group {index + 1} · {group.Files.Count} files · recoverable {FormatByteCount(group.WastedBytes)}";
                    foreach (var file in group.Files) labels[Path.GetFullPath(file.FullPath)] = label;
                }
                for (var index = 0; index < result.VisualGroups.Count; index++)
                {
                    var group = result.VisualGroups[index];
                    var label = $"VISUAL MATCH · group {index + 1} · {group.Files.Count} files · recoverable {FormatByteCount(group.WastedBytes)}";
                    foreach (var file in group.Files)
                        labels.TryAdd(Path.GetFullPath(file.FullPath), label);
                }
            }

            for (var index = 0; index < _images.Count; index++)
            {
                var image = _images[index];
                labels.TryGetValue(Path.GetFullPath(image.FullPath), out var label);
                if (!string.Equals(image.DuplicateLabel, label, StringComparison.Ordinal))
                    _images[index] = image with { DuplicateLabel = label };
            }
            if (labels.Count > 0)
                StatusLabel.Text = $"Duplicate highlights loaded · {labels.Count:N0} files · based on the last completed scan";
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or InvalidOperationException)
        {
            StatusLabel.Text = $"Could not load duplicate highlights: {ex.Message}";
        }
    }

    private sealed record GallerySourceOption(string Id, string Name)
    {
        public override string ToString() => Name;
    }
}
