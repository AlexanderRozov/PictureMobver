using Avalonia.Media;
using System.ComponentModel;
using System.Runtime.CompilerServices;

namespace PictureMobver.App.Lane;

/// <summary>One parallel "selector": the image it is working on, its progress bar and its colour.</summary>
public sealed class DownloadLane : INotifyPropertyChanged
{
    private static readonly string[] AccentColors = ["#4C9AFF", "#F5A623", "#B27AFF", "#2EC4B6"];
    private static readonly IBrush[] AccentBrushes = AccentColors.Select(c => (IBrush)new SolidColorBrush(Color.Parse(c))).ToArray();

    private string _title;
    private double _progress;
    private bool _isIndeterminate;

    public event PropertyChangedEventHandler? PropertyChanged;

    public DownloadLane(int number)
    {
        Number = number;
        _title = $"{number} · idle";
    }

    public int Number { get; }
    public IBrush Accent => BrushFor(Number);

    public static IBrush BrushFor(int laneNumber) =>
        AccentBrushes[(Math.Max(1, laneNumber) - 1) % AccentBrushes.Length];

    public string Title
    {
        get => _title;
        set { if (_title != value) { _title = value; OnPropertyChanged(); } }
    }

    public double Progress
    {
        get => _progress;
        set { if (Math.Abs(_progress - value) > 0.05) { _progress = value; OnPropertyChanged(); } }
    }

    public bool IsIndeterminate
    {
        get => _isIndeterminate;
        set { if (_isIndeterminate != value) { _isIndeterminate = value; OnPropertyChanged(); } }
    }

    public void Begin(string label)
    {
        Title = label;
        Progress = 0;
        IsIndeterminate = true;
    }

    public void SetIdle(string? reason = null)
    {
        Title = reason is null ? $"{Number} · idle" : $"{Number} · {reason}";
        Progress = 0;
        IsIndeterminate = false;
    }

    private void OnPropertyChanged([CallerMemberName] string? propertyName = null) =>
        PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(propertyName));
}
