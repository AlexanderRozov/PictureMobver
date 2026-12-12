using PictureMobver.App.Resources;
using Avalonia.Controls;
using PictureMobver.Core.Retouch.Models;
using PictureMobver.Core.Retouch.Abstractions;

namespace PictureMobver.App.Features.Retouch.Views;

public sealed partial class RetouchWindow : Window
{
    private IInpaintingEngine? _engine;
    private string? _sourcePath;
    private string? _previewPath;

    // Avalonia's runtime XAML loader requires a public parameterless constructor.
    public RetouchWindow()
    {
        InitializeComponent();
        ConfigureControls();
    }

    public RetouchWindow(string imagePath, IInpaintingEngine engine)
        : this()
    {
        _engine = engine ?? throw new ArgumentNullException(nameof(engine));
        LoadImage(imagePath);
    }

    private void ConfigureControls()
    {
        ImageCanvas.MaskChanged += (_, _) => OnMaskChanged();

        BrushSizeSlider.PropertyChanged += (_, args) =>
        {
            if (args.Property == Slider.ValueProperty)
            {
                ImageCanvas.BrushSize = BrushSizeSlider.Value;
                BrushSizeLabel.Text = $"{BrushSizeSlider.Value:0} px";
            }
        };

        RadiusSlider.PropertyChanged += (_, args) =>
        {
            if (args.Property == Slider.ValueProperty)
            {
                RadiusLabel.Text = $"{RadiusSlider.Value:0} px";
                InvalidateResult();
            }
        };

        UndoButton.Click += (_, _) =>
        {
            ImageCanvas.UndoStroke();
            UpdateMaskStatus();
        };

        ClearMaskButton.Click += (_, _) =>
        {
            ImageCanvas.ClearMask();
            UpdateMaskStatus();
        };

        MethodComboBox.SelectionChanged += (_, _) => InvalidateResult();
        ProcessButton.Click += async (_, _) => await ProcessMaskAsync();
        ShowOriginalButton.Click += (_, _) => ImageCanvas.ShowOriginal();
        ShowResultButton.Click += (_, _) => ImageCanvas.ShowResult();
        SaveCopyButton.Click += (_, _) => SaveResultCopy();
        CloseButton.Click += (_, _) => Close();

        UpdateMaskStatus();
        SetImageActionsEnabled(false);
        ProcessingStatusLabel.Text = Strings.Status_RetouchNoImage;
    }

    private void LoadImage(string imagePath)
    {
        if (string.IsNullOrWhiteSpace(imagePath))
            throw new ArgumentException("An image path is required.", nameof(imagePath));

        if (!File.Exists(imagePath))
            throw new FileNotFoundException("The image selected for retouching no longer exists.", imagePath);

        _sourcePath = Path.GetFullPath(imagePath);
        ImageCanvas.LoadImage(_sourcePath);
        FileNameLabel.Text = Path.GetFileName(_sourcePath);
        ToolTip.SetTip(FileNameLabel, _sourcePath);
        ProcessingStatusLabel.Text = Strings.Status_RetouchReady;
        SetImageActionsEnabled(true);
    }

    private void SetImageActionsEnabled(bool enabled)
    {
        BrushSizeSlider.IsEnabled = enabled;
        UndoButton.IsEnabled = enabled;
        ClearMaskButton.IsEnabled = enabled;
        MethodComboBox.IsEnabled = enabled;
        RadiusSlider.IsEnabled = enabled;
        ProcessButton.IsEnabled = enabled;
    }

    private async Task ProcessMaskAsync()
    {
        if (string.IsNullOrWhiteSpace(_sourcePath))
        {
            ProcessingStatusLabel.Text = Strings.Status_RetouchNoImage;
            return;
        }

        var strokes = ImageCanvas.GetRetouchStrokes();
        if (strokes.Count == 0)
        {
            ProcessingStatusLabel.Text = Strings.Status_RetouchPaintArea;
            return;
        }

        InvalidateResult();
        ProcessButton.IsEnabled = false;
        SaveCopyButton.IsEnabled = false;
        ShowOriginalButton.IsEnabled = false;
        ShowResultButton.IsEnabled = false;
        ProcessingStatusLabel.Text = Strings.Status_RetouchPreparing;

        var outputDirectory = Path.Combine(Path.GetTempPath(), "PictureMobver", "Retouch");
        Directory.CreateDirectory(outputDirectory);
        var outputPath = Path.Combine(outputDirectory, $"retouch-{Guid.NewGuid():N}.png");

        try
        {
            var method = MethodComboBox.SelectedIndex == 1
                ? RetouchMethod.NavierStokes
                : RetouchMethod.Telea;

            var request = new RetouchRequest(
                _sourcePath,
                outputPath,
                strokes,
                RadiusSlider.Value,
                method);

            var progress = new Progress<string>(message => ProcessingStatusLabel.Text = message);
            var engine = _engine ?? throw new InvalidOperationException("The retouch engine has not been configured.");
            var result = await engine.ProcessAsync(request, progress);

            _previewPath = result.OutputPath;
            ImageCanvas.SetPreviewImage(_previewPath);
            ShowOriginalButton.IsEnabled = true;
            ShowResultButton.IsEnabled = true;
            SaveCopyButton.IsEnabled = true;
            ProcessingStatusLabel.Text = result.HasAlpha
                ? "Done. Alpha channel preserved. Review the result before saving."
                : "Done. Review the result before saving.";
        }
        catch (Exception exception)
        {
            ProcessingStatusLabel.Text = string.Format(Strings.Status_RetouchFailed, exception.Message);
            if (File.Exists(outputPath))
                File.Delete(outputPath);
        }
        finally
        {
            ProcessButton.IsEnabled = true;
        }
    }

    private void SaveResultCopy()
    {
        if (string.IsNullOrWhiteSpace(_sourcePath) ||
            string.IsNullOrWhiteSpace(_previewPath) ||
            !File.Exists(_previewPath))
        {
            ProcessingStatusLabel.Text = Strings.Status_RetouchNoResult;
            return;
        }

        var directory = Path.GetDirectoryName(_sourcePath)!;
        var baseName = Path.GetFileNameWithoutExtension(_sourcePath);
        var destination = GetUniquePath(directory, $"{baseName}_retouched", ".png");

        try
        {
            File.Copy(_previewPath, destination);
            ProcessingStatusLabel.Text = string.Format(Strings.Status_RetouchSavedCopy, destination);
        }
        catch (Exception exception)
        {
            ProcessingStatusLabel.Text = string.Format(Strings.Status_RetouchSaveFailed, exception.Message);
        }
    }

    private static string GetUniquePath(string directory, string fileName, string extension)
    {
        var path = Path.Combine(directory, fileName + extension);
        for (var index = 2; File.Exists(path); index++)
            path = Path.Combine(directory, $"{fileName}_{index}{extension}");
        return path;
    }

    private void OnMaskChanged()
    {
        UpdateMaskStatus();
        InvalidateResult();
        ProcessingStatusLabel.Text = Strings.Status_RetouchMaskChanged;
    }

    private void InvalidateResult()
    {
        _previewPath = null;
        ImageCanvas.ShowOriginal();
        ShowOriginalButton.IsEnabled = false;
        ShowResultButton.IsEnabled = false;
        SaveCopyButton.IsEnabled = false;
    }

    private void UpdateMaskStatus() =>
        MaskStatusLabel.Text = ImageCanvas.HasMask
            ? string.Format(Strings.Status_RetouchMaskStrokes, ImageCanvas.StrokeCount)
            : Strings.Status_RetouchMaskEmpty;
}
