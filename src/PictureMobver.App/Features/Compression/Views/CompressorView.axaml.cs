using Avalonia.Controls;
using Avalonia.Platform.Storage;
using PictureMobver.Infrastructure.Compression;
using System.Collections.ObjectModel;
using System.Globalization;

namespace PictureMobver.App.Features.Compression.Views;

public sealed partial class CompressorView : UserControl
{
    private readonly SkiaImageCompressor _compressor = new();
    private readonly ObservableCollection<CompressionRow> _rows = [];
    private string? _sourceDirectory;
    private string? _outputDirectory;
    private bool _outputDirectoryChosenByUser;
    private CancellationTokenSource? _runCancellation;
    private TaskCompletionSource<bool> _resumeSignal = CompletedSignal();
    private bool _isPaused;
    private bool _isRunning;

    public CompressorView()
    {
        InitializeComponent();
        ResultsList.ItemsSource = _rows;

        ChooseSourceButton.Click += async (_, _) => await ChooseFolderAsync(isSource: true);
        ChooseOutputButton.Click += async (_, _) => await ChooseFolderAsync(isSource: false);
        ScanButton.Click += (_, _) => Scan();
        StartButton.Click += async (_, _) => await StartAsync();
        PauseButton.Click += (_, _) => TogglePause();
        CancelButton.Click += (_, _) => _runCancellation?.Cancel();
        QualitySlider.ValueChanged += (_, e) => QualityLabel.Text = $"{(int)e.NewValue}%";
    }

    private async Task ChooseFolderAsync(bool isSource)
    {
        var topLevel = TopLevel.GetTopLevel(this);
        if (topLevel is null)
            return;

        var folders = await topLevel.StorageProvider.OpenFolderPickerAsync(new FolderPickerOpenOptions
        {
            Title = isSource ? "Select image source folder" : "Select compressed output folder",
            AllowMultiple = false
        });

        var path = folders.FirstOrDefault()?.TryGetLocalPath();
        if (string.IsNullOrWhiteSpace(path))
            return;

        if (isSource)
        {
            _sourceDirectory = Path.GetFullPath(path);
            SourcePathLabel.Text = _sourceDirectory;
            if (!_outputDirectoryChosenByUser)
            {
                _outputDirectory = GetDefaultOutputDirectory(_sourceDirectory);
                OutputPathLabel.Text = _outputDirectory;
            }
            Scan();
        }
        else
        {
            _outputDirectory = Path.GetFullPath(path);
            _outputDirectoryChosenByUser = true;
            OutputPathLabel.Text = _outputDirectory;
        }
    }

    private static string GetDefaultOutputDirectory(string sourceDirectory)
    {
        var fullPath = Path.TrimEndingDirectorySeparator(Path.GetFullPath(sourceDirectory));
        var parent = Directory.GetParent(fullPath)?.FullName;
        var name = Path.GetFileName(fullPath);
        return Path.Combine(parent ?? fullPath, name + "_compressed");
    }

    private void Scan()
    {
        if (_isRunning)
            return;

        if (string.IsNullOrWhiteSpace(_sourceDirectory) || !Directory.Exists(_sourceDirectory))
        {
            ScanSummaryLabel.Text = "Select an existing source folder first.";
            return;
        }

        try
        {
            _rows.Clear();
            StartButton.IsEnabled = false;
            var threshold = GetThresholdBytes();
            var outputRoot = _outputDirectory is null ? null : Path.GetFullPath(_outputDirectory);
            if (outputRoot is not null &&
                (PathsEqual(_sourceDirectory, outputRoot) ||
                 IsPathInside(_sourceDirectory, outputRoot)))
            {
                ScanSummaryLabel.Text = "Output folder must not be the source folder or one of its parent folders.";
                return;
            }

            var files = Directory.EnumerateFiles(_sourceDirectory, "*", SearchOption.AllDirectories)
                .Where(path => outputRoot is null || !IsPathInside(path, outputRoot))
                .OrderBy(path => path, StringComparer.OrdinalIgnoreCase);

            var found = 0;
            var eligible = 0;
            foreach (var file in files)
            {
                var extension = Path.GetExtension(file);
                if (!IsImageExtension(extension))
                    continue;

                var info = new FileInfo(file);
                if (!info.Exists)
                    continue;

                found++;
                var supported = _compressor.IsSupported(file);
                var isEligible = info.Length > threshold && supported;
                if (isEligible)
                    eligible++;

                var status = !supported ? "Unsupported" :
                    info.Length <= threshold ? "Below threshold" : "Ready";
                _rows.Add(new CompressionRow(
                    Path.GetFileName(file),
                    FormatBytes(info.Length),
                    "—",
                    "—",
                    status,
                    file));
            }

            ScanSummaryLabel.Text = $"{found:N0} images found · {eligible:N0} eligible for compression · originals will be kept";
            ProgressLabel.Text = "Scan complete";
            StartButton.IsEnabled = eligible > 0;
            CompressionProgressBar.Value = 0;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            ScanSummaryLabel.Text = $"Scan failed: {ex.Message}";
        }
    }

    private async Task StartAsync()
    {
        if (_isRunning || string.IsNullOrWhiteSpace(_sourceDirectory))
            return;

        var candidates = _rows.Where(row => row.Status == "Ready").ToArray();
        if (candidates.Length == 0)
        {
            ProgressLabel.Text = "No eligible images to process";
            return;
        }

        if (_outputDirectory is null)
        {
            _outputDirectory = GetDefaultOutputDirectory(_sourceDirectory);
            OutputPathLabel.Text = _outputDirectory;
        }

        var quality = (int)QualitySlider.Value;
        var options = new CompressionOptions(GetThresholdBytes(), quality, quality);
        _runCancellation = new CancellationTokenSource();
        _isRunning = true;
        _isPaused = false;
        _resumeSignal = CompletedSignal();
        SetRunningUi(true);
        var completed = 0;
        long totalSaved = 0;
        var token = _runCancellation.Token;

        try
        {
            foreach (var row in candidates)
            {
                token.ThrowIfCancellationRequested();
                await _resumeSignal.Task.WaitAsync(token);

                var relativePath = Path.GetRelativePath(_sourceDirectory, row.FullPath);
                var relativeDirectory = Path.GetDirectoryName(relativePath);
                var destinationDirectory = string.IsNullOrEmpty(relativeDirectory)
                    ? _outputDirectory
                    : Path.Combine(_outputDirectory, relativeDirectory);

                ProgressLabel.Text = $"Processing {completed + 1:N0} / {candidates.Length:N0}: {row.FileName}";
                var result = await _compressor.CompressAsync(
                    row.FullPath, destinationDirectory, options, token);

                completed++;
                totalSaved += result.SavedBytes;
                var index = _rows.IndexOf(row);
                if (index >= 0)
                    _rows[index] = CompressionRow.FromResult(row.FullPath, result);

                CompressionProgressBar.Value = completed * 100d / candidates.Length;
                TotalsLabel.Text = $"Saved: {FormatBytes(totalSaved)}";
                ScanSummaryLabel.Text = $"{completed:N0} / {candidates.Length:N0} processed";
            }

            ProgressLabel.Text = "Compression completed";
        }
        catch (OperationCanceledException)
        {
            ProgressLabel.Text = $"Cancelled · {completed:N0} / {candidates.Length:N0} processed";
        }
        catch (Exception ex)
        {
            ProgressLabel.Text = $"Compression failed: {ex.Message}";
        }
        finally
        {
            _runCancellation?.Dispose();
            _runCancellation = null;
            _isRunning = false;
            _isPaused = false;
            SetRunningUi(false);
        }
    }

    private void TogglePause()
    {
        if (!_isRunning)
            return;

        if (!_isPaused)
        {
            _isPaused = true;
            _resumeSignal = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
            PauseButton.Content = "Resume";
            ProgressLabel.Text = "Paused";
        }
        else
        {
            _isPaused = false;
            _resumeSignal.TrySetResult(true);
            PauseButton.Content = "Pause";
        }
    }

    private void SetRunningUi(bool running)
    {
        ChooseSourceButton.IsEnabled = !running;
        ChooseOutputButton.IsEnabled = !running;
        ScanButton.IsEnabled = !running;
        StartButton.IsEnabled = !running;
        PauseButton.IsEnabled = running;
        CancelButton.IsEnabled = running;
        PauseButton.Content = "Pause";
    }

    private long GetThresholdBytes()
    {
        if (!double.TryParse(ThresholdTextBox.Text, NumberStyles.Float, CultureInfo.InvariantCulture, out var megabytes) ||
            !double.IsFinite(megabytes) || megabytes <= 0 || megabytes > 1024)
            megabytes = 10;

        return (long)(megabytes * 1024 * 1024);
    }

    private static bool IsImageExtension(string extension) =>
        extension.Equals(".jpg", StringComparison.OrdinalIgnoreCase) ||
        extension.Equals(".jpeg", StringComparison.OrdinalIgnoreCase) ||
        extension.Equals(".png", StringComparison.OrdinalIgnoreCase) ||
        extension.Equals(".webp", StringComparison.OrdinalIgnoreCase) ||
        extension.Equals(".bmp", StringComparison.OrdinalIgnoreCase) ||
        extension.Equals(".gif", StringComparison.OrdinalIgnoreCase) ||
        extension.Equals(".tif", StringComparison.OrdinalIgnoreCase) ||
        extension.Equals(".tiff", StringComparison.OrdinalIgnoreCase);

    private static bool PathsEqual(string first, string second) =>
        string.Equals(
            Path.TrimEndingDirectorySeparator(Path.GetFullPath(first)),
            Path.TrimEndingDirectorySeparator(Path.GetFullPath(second)),
            OperatingSystem.IsWindows() ? StringComparison.OrdinalIgnoreCase : StringComparison.Ordinal);

    private static bool IsPathInside(string path, string directory)
    {
        var relative = Path.GetRelativePath(Path.GetFullPath(directory), Path.GetFullPath(path));
        return relative != "." &&
               !relative.Equals("..", OperatingSystem.IsWindows() ? StringComparison.OrdinalIgnoreCase : StringComparison.Ordinal) &&
               !relative.StartsWith(".." + Path.DirectorySeparatorChar, OperatingSystem.IsWindows()
                   ? StringComparison.OrdinalIgnoreCase
                   : StringComparison.Ordinal) &&
               !Path.IsPathRooted(relative);
    }

    private static string FormatBytes(long bytes)
    {
        string[] units = ["B", "KB", "MB", "GB", "TB"];
        double value = bytes;
        var unit = 0;
        while (value >= 1024 && unit < units.Length - 1)
        {
            value /= 1024;
            unit++;
        }
        return $"{value:0.##} {units[unit]}";
    }

    private static TaskCompletionSource<bool> CompletedSignal()
    {
        var signal = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
        signal.SetResult(true);
        return signal;
    }

    private sealed record CompressionRow(
        string FileName,
        string OriginalSize,
        string CompressedSize,
        string Savings,
        string Status,
        string FullPath)
    {
        public string Detail => FullPath;

        public static CompressionRow FromResult(string sourcePath, CompressionItemResult result)
        {
            var status = result.Status switch
            {
                CompressionStatus.Compressed => "Compressed",
                CompressionStatus.SkippedNoSavings => "No savings",
                CompressionStatus.SkippedExisting => "Already exists",
                CompressionStatus.SkippedAnimated => "Animated · skipped",
                CompressionStatus.SkippedBelowThreshold => "Below threshold",
                CompressionStatus.SkippedUnsupported => "Skipped",
                _ => "Failed"
            };
            return new CompressionRow(
                Path.GetFileName(sourcePath),
                FormatBytes(result.OriginalSizeBytes),
                result.CompressedSizeBytes > 0 ? FormatBytes(result.CompressedSizeBytes) : "—",
                result.SavedBytes > 0 ? $"{result.SavedPercent:0.##}%" : "—",
                status + (string.IsNullOrWhiteSpace(result.Message) ? "" : $" · {result.Message}"),
                sourcePath);
        }
    }
}
