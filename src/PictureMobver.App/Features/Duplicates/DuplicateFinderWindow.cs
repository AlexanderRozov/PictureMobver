using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.Platform.Storage;
using PictureMobver.Core.Duplicates;
using PictureMobver.Infrastructure.Duplicates;
using System.Collections.ObjectModel;

namespace PictureMobver.App.Features.Duplicates;

/// <summary>Explicit on-demand duplicate-finder UI. No scan starts automatically.</summary>
public sealed class DuplicateFinderWindow : Window
{
    private readonly SqliteDuplicateIndexRepository _repository;
    private readonly IDuplicateScanner _scanner;
    private readonly ObservableCollection<string> _persistentRoots = [];
    private readonly ObservableCollection<string> _temporaryRoots = [];
    private readonly ObservableCollection<string> _results = [];
    private readonly Dictionary<int, DuplicateGroup> _resultRowGroups = [];
    private readonly List<Button> _rootManagementButtons = [];
    private readonly ListBox _persistentList;
    private readonly ListBox _temporaryList;
    private readonly ListBox _resultsList;
    private readonly Button _scanButton;
    private readonly Button _forceScanButton;
    private readonly Button _cancelButton;
    private readonly Button _reviewGroupButton;
    private readonly Slider _pHashThresholdSlider;
    private readonly Slider _dHashThresholdSlider;
    private readonly TextBlock _thresholdLabel;
    private readonly ProgressBar _progressBar;
    private readonly TextBlock _status;
    private CancellationTokenSource? _scanCancellation;

    public DuplicateFinderWindow(SqliteDuplicateIndexRepository repository, IDuplicateScanner scanner)
    {
        _repository = repository ?? throw new ArgumentNullException(nameof(repository));
        _scanner = scanner ?? throw new ArgumentNullException(nameof(scanner));
        Title = "PictureMobver · Duplicate Finder";
        Width = 1120;
        Height = 780;
        MinWidth = 900;
        MinHeight = 650;
        Background = Avalonia.Media.Brushes.Black;
        WindowStartupLocation = WindowStartupLocation.CenterOwner;

        _persistentList = CreateList(_persistentRoots);
        _temporaryList = CreateList(_temporaryRoots);
        _resultsList = CreateList(_results);

        var root = new StackPanel { Margin = new Thickness(18), Spacing = 12 };
        root.Children.Add(new TextBlock
        {
            Text = "DUPLICATE FINDER",
            FontSize = 20,
            FontWeight = Avalonia.Media.FontWeight.Bold
        });
        root.Children.Add(new TextBlock
        {
            Text = "Find duplicates inside the selected folders (including subfolders). The scan checks exact SHA-256 matches and visual pHash/dHash candidates; animated GIF/WebP files use SHA-256 only.",
            TextWrapping = Avalonia.Media.TextWrapping.Wrap,
            Foreground = Avalonia.Media.Brushes.LightGray
        });

        var rootsPanel = new Grid { ColumnDefinitions = new ColumnDefinitions("*,12,*"), Height = 230 };
        rootsPanel.Children.Add(BuildRootPanel(
            "PERMANENT FOLDERS", _persistentList,
            ("Add folder", AddPersistentRootAsync),
            ("Remove selected", RemovePersistentRootAsync)));
        var temporaryPanel = BuildRootPanel(
            "SEARCH FOLDERS · THIS SESSION", _temporaryList,
            ("Add temporary folder", AddTemporaryRootAsync),
            ("Clear temporary", ClearTemporaryRoots));
        Grid.SetColumn(temporaryPanel, 2);
        rootsPanel.Children.Add(temporaryPanel);
        root.Children.Add(rootsPanel);

        var actions = new StackPanel { Orientation = Avalonia.Layout.Orientation.Horizontal, Spacing = 8 };
        _scanButton = new Button { Content = "Find duplicates", MinWidth = 160 };
        _forceScanButton = new Button { Content = "Find duplicates (force rescan)", MinWidth = 140 };
        _cancelButton = new Button { Content = "Cancel", MinWidth = 90, IsEnabled = false };
        _scanButton.Click += async (_, _) => await StartScanAsync(force: false);
        _forceScanButton.Click += async (_, _) => await StartScanAsync(force: true);
        _cancelButton.Click += (_, _) => _scanCancellation?.Cancel();
        actions.Children.Add(_scanButton);
        actions.Children.Add(_forceScanButton);
        actions.Children.Add(_cancelButton);
        root.Children.Add(actions);

        _pHashThresholdSlider = new Slider { Minimum = 0, Maximum = 24, Value = 8, Width = 180, TickFrequency = 1, IsSnapToTickEnabled = true };
        _dHashThresholdSlider = new Slider { Minimum = 0, Maximum = 24, Value = 10, Width = 180, TickFrequency = 1, IsSnapToTickEnabled = true };
        _thresholdLabel = new TextBlock
        {
            Text = "Visual thresholds · pHash ≤ 8 · dHash ≤ 10",
            Foreground = Avalonia.Media.Brushes.LightGray
        };
        _pHashThresholdSlider.PropertyChanged += (_, e) =>
        {
            if (e.Property == RangeBase.ValueProperty) UpdateThresholdLabel();
        };
        _dHashThresholdSlider.PropertyChanged += (_, e) =>
        {
            if (e.Property == RangeBase.ValueProperty) UpdateThresholdLabel();
        };
        var thresholdPanel = new StackPanel { Orientation = Avalonia.Layout.Orientation.Horizontal, Spacing = 12 };
        thresholdPanel.Children.Add(new TextBlock { Text = "pHash", VerticalAlignment = Avalonia.Layout.VerticalAlignment.Center });
        thresholdPanel.Children.Add(_pHashThresholdSlider);
        thresholdPanel.Children.Add(new TextBlock { Text = "dHash", VerticalAlignment = Avalonia.Layout.VerticalAlignment.Center });
        thresholdPanel.Children.Add(_dHashThresholdSlider);
        thresholdPanel.Children.Add(_thresholdLabel);
        root.Children.Add(thresholdPanel);

        _progressBar = new ProgressBar { Minimum = 0, Maximum = 100, Height = 8 };
        root.Children.Add(_progressBar);
        _status = new TextBlock
        {
            Text = "Ready. No scan is running.",
            Foreground = Avalonia.Media.Brushes.LightGray,
            TextWrapping = Avalonia.Media.TextWrapping.Wrap
        };
        root.Children.Add(_status);
        root.Children.Add(new TextBlock
        {
            Text = "RESULTS · EXACT DUPLICATES FIRST, VISUAL MATCHES SECOND",
            FontWeight = Avalonia.Media.FontWeight.Bold,
            Margin = new Thickness(0, 6, 0, 0)
        });
        _resultsList.Height = 280;
        root.Children.Add(_resultsList);
        _reviewGroupButton = new Button
        {
            Content = "Review selected group (images and safe actions)",
            MinWidth = 320,
            IsEnabled = false
        };
        _reviewGroupButton.Click += async (_, _) =>
        {
            if (_resultRowGroups.TryGetValue(_resultsList.SelectedIndex, out var group))
            {
                await new DuplicateReviewWindow(group, _repository).ShowDialog(this);
                _status.Text = "Review closed. Run a new scan to refresh the duplicate results after any file operation.";
            }
        };
        _resultsList.SelectionChanged += (_, _) =>
            _reviewGroupButton.IsEnabled = _resultRowGroups.ContainsKey(_resultsList.SelectedIndex);
        root.Children.Add(_reviewGroupButton);

        Content = new ScrollViewer { Content = root };
        Closed += (_, _) => _scanCancellation?.Cancel();
        _ = LoadPersistentRootsAsync();
    }

    private static ListBox CreateList(ObservableCollection<string> items) =>
        new() { ItemsSource = items, SelectionMode = SelectionMode.Single, MinHeight = 100 };

    private Border BuildRootPanel(
        string title,
        ListBox list,
        params (string Label, Func<Task> Action)[] actions)
    {
        var panel = new StackPanel { Spacing = 7 };
        panel.Children.Add(new TextBlock
        {
            Text = title,
            FontWeight = Avalonia.Media.FontWeight.Bold,
            Foreground = Avalonia.Media.Brushes.LightGray
        });
        panel.Children.Add(list);
        var buttons = new StackPanel { Orientation = Avalonia.Layout.Orientation.Horizontal, Spacing = 6 };
        foreach (var (label, action) in actions)
        {
            var button = new Button { Content = label, MinHeight = 30 };
            button.Click += async (_, _) => await action();
            _rootManagementButtons.Add(button);
            buttons.Children.Add(button);
        }
        panel.Children.Add(buttons);
        return new Border
        {
            Padding = new Thickness(10),
            Background = new Avalonia.Media.SolidColorBrush(Avalonia.Media.Color.Parse("#202329")),
            CornerRadius = new CornerRadius(6),
            Child = panel
        };
    }

    private async Task LoadPersistentRootsAsync()
    {
        try
        {
            var roots = await _repository.GetPersistentRootsAsync();
            _persistentRoots.Clear();
            foreach (var root in roots) _persistentRoots.Add(root.Path);

            var previousScan = await _repository.LoadLastCompletedScanAsync();
            if (previousScan is not null)
            {
                _pHashThresholdSlider.Value = previousScan.PHashDistanceThreshold ?? 8;
                _dHashThresholdSlider.Value = previousScan.DHashDistanceThreshold ?? 10;
                UpdateThresholdLabel();
                RenderResults(previousScan);
                _status.Text = $"Showing last completed scan from {previousScan.CompletedAtUtc.LocalDateTime:g}. Start a new scan when ready.";
            }
        }
        catch (Exception exception)
        {
            _status.Text = $"Could not load saved folders: {exception.Message}";
        }
    }

    private async Task AddPersistentRootAsync()
    {
        var path = await PickFolderAsync("Add permanent folder");
        if (path is null || _persistentRoots.Contains(path, StringComparer.OrdinalIgnoreCase)) return;
        await _repository.AddPersistentRootAsync(path);
        _persistentRoots.Add(path);
        _status.Text = "Permanent folder added. Scanning has not started.";
    }

    private async Task RemovePersistentRootAsync()
    {
        if (_persistentList.SelectedItem is not string path) return;
        await _repository.RemovePersistentRootAsync(path);
        _persistentRoots.Remove(path);
        _status.Text = "Folder removed from the permanent list. Existing files were not changed.";
    }

    private async Task AddTemporaryRootAsync()
    {
        var path = await PickFolderAsync("Add one-time folder");
        if (path is null || _temporaryRoots.Contains(path, StringComparer.OrdinalIgnoreCase)) return;
        _temporaryRoots.Add(path);
        _status.Text = "Temporary folder added. It will not be saved between runs.";
    }

    private Task ClearTemporaryRoots()
    {
        _temporaryRoots.Clear();
        return Task.CompletedTask;
    }

    private async Task<string?> PickFolderAsync(string title)
    {
        var folders = await StorageProvider.OpenFolderPickerAsync(
            new FolderPickerOpenOptions { Title = title, AllowMultiple = false });
        var path = folders.FirstOrDefault()?.Path.LocalPath;
        return string.IsNullOrWhiteSpace(path) ? null : Path.GetFullPath(path);
    }

    private async Task StartScanAsync(bool force)
    {
        if (_scanCancellation is not null) return;
        var directories = _persistentRoots.Concat(_temporaryRoots)
            .Distinct(StringComparer.OrdinalIgnoreCase).ToArray();
        if (directories.Length == 0)
        {
            _status.Text = "Add at least one permanent or one-time folder first.";
            return;
        }

        _scanCancellation = new CancellationTokenSource();
        SetScanningState(true);
        _progressBar.Value = 0;
        var progress = new Progress<DuplicateScanProgress>(value =>
        {
            _progressBar.Value = value.DiscoveredFiles == 0
                ? 0
                : value.ProcessedFiles * 100d / value.DiscoveredFiles;
            _status.Text = $"Scanning {value.ProcessedFiles:N0}/{value.DiscoveredFiles:N0} · " +
                           $"failed {value.FailedFiles:N0}" +
                           (string.IsNullOrWhiteSpace(value.CurrentPath)
                               ? string.Empty
                               : $" · {Path.GetFileName(value.CurrentPath)}");
        });

        try
        {
            var result = await _scanner.ScanAsync(
                new DuplicateScanOptions(
                    directories,
                    Recursive: true,
                    IncludeVisualDuplicates: true,
                    ForceRescan: force,
                    MaxConcurrency: 4,
                    PHashDistanceThreshold: (int)Math.Round(_pHashThresholdSlider.Value),
                    DHashDistanceThreshold: (int)Math.Round(_dHashThresholdSlider.Value),
                    PersistentDirectories: _persistentRoots.ToArray()),
                progress,
                _scanCancellation.Token);

            var selectedRoots = directories.Select(Path.GetFullPath)
                .ToHashSet(StringComparer.OrdinalIgnoreCase);
            var unavailableRoot = result.Errors.Any(error => selectedRoots.Contains(Path.GetFullPath(error.Path)));
            if (unavailableRoot)
            {
                _status.Text = "Scan incomplete: at least one selected folder was unavailable. " +
                               "The last completed results were retained; accessible file hashes were cached.";
                foreach (var error in result.Errors.Take(20))
                    _results.Add($"[SCAN ERROR] {error.Path} — {error.Message}");
            }
            else
            {
                if (_temporaryRoots.Count == 0)
                    await _repository.SaveLastCompletedScanAsync(result);

                RenderResults(result);
                _status.Text = (_temporaryRoots.Count == 0
                               ? "Completed"
                               : "One-time scan completed (results are session-only)") +
                               $" · {result.Files.Count:N0} files · " +
                               $"{result.ExactGroups.Count:N0} exact groups · " +
                               $"{result.VisualGroups.Count:N0} visual groups " +
                               $"(pHash ≤ {result.PHashDistanceThreshold}, dHash ≤ {result.DHashDistanceThreshold}) · " +
                               $"{result.Errors.Count:N0} file errors · " +
                               $"recoverable {FormatBytes(result.ExactGroups.Concat(result.VisualGroups).Sum(group => group.WastedBytes))}";
            }
        }
        catch (OperationCanceledException)
        {
            _status.Text = "Scan cancelled. Completed hashes were cached; previous displayed results were kept.";
        }
        catch (Exception exception)
        {
            _status.Text = $"Scan failed: {exception.Message}";
        }
        finally
        {
            _scanCancellation.Dispose();
            _scanCancellation = null;
            SetScanningState(false);
        }
    }

    private void UpdateThresholdLabel() =>
        _thresholdLabel.Text = $"Visual thresholds · pHash ≤ {(int)Math.Round(_pHashThresholdSlider.Value)} · dHash ≤ {(int)Math.Round(_dHashThresholdSlider.Value)}";

    private void RenderResults(DuplicateScanResult result)
    {
        _results.Clear();
        _resultRowGroups.Clear();
        _reviewGroupButton.IsEnabled = false;
        foreach (var group in result.ExactGroups) AddResultGroup("EXACT", group);
        foreach (var group in result.VisualGroups) AddResultGroup("VISUAL", group);
        foreach (var error in result.Errors.Take(20))
            _results.Add($"[SCAN ERROR] {error.Path} — {error.Message}");
        if (result.Errors.Count > 20)
            _results.Add($"… and {result.Errors.Count - 20:N0} more scan errors.");
    }

    private void AddResultGroup(string kind, DuplicateGroup group)
    {
        var headerIndex = _results.Count;
        _results.Add($"[{kind}] {group.Files.Count} files · recoverable {FormatBytes(group.WastedBytes)}" +
                     (group.MaximumPHashDistance.HasValue
                         ? $" · pHash Δ{group.MaximumPHashDistance} / dHash Δ{group.MaximumDHashDistance}"
                         : string.Empty));
        _resultRowGroups[headerIndex] = group;

        foreach (var file in group.Files)
        {
            var fileIndex = _results.Count;
            _results.Add($"    {file.FullPath}  ({FormatBytes(file.SizeBytes)}, {file.Width}×{file.Height}, {file.Format})");
            _resultRowGroups[fileIndex] = group;
        }
        _results.Add(string.Empty);
    }

    private void SetScanningState(bool scanning)
    {
        _scanButton.IsEnabled = !scanning;
        _forceScanButton.IsEnabled = !scanning;
        _cancelButton.IsEnabled = scanning;
        _pHashThresholdSlider.IsEnabled = !scanning;
        _dHashThresholdSlider.IsEnabled = !scanning;
        _persistentList.IsEnabled = !scanning;
        _temporaryList.IsEnabled = !scanning;
        foreach (var button in _rootManagementButtons) button.IsEnabled = !scanning;
    }

    private static string FormatBytes(long bytes)
    {
        string[] units = ["B", "KB", "MB", "GB", "TB"];
        double size = bytes;
        var unit = 0;
        while (size >= 1024 && unit < units.Length - 1)
        {
            size /= 1024;
            unit++;
        }
        return $"{size:N1} {units[unit]}";
    }
}
