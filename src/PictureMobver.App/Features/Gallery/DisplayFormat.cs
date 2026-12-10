using System.Globalization;

namespace PictureMobver.App.Features.Gallery;

/// <summary>Human-readable byte and transfer-rate formatting shared by presenters.</summary>
internal static class DisplayFormat
{
    public static string Bytes(long bytes)
    {
        string[] units = ["B", "KB", "MB", "GB"];
        double value = Math.Max(0, bytes);
        var unit = 0;
        while (value >= 1024 && unit < units.Length - 1)
        {
            value /= 1024;
            unit++;
        }

        return $"{value.ToString("0.0", CultureInfo.InvariantCulture)} {units[unit]}";
    }

    public static string Rate(double bytesPerSecond) =>
        $"{Bytes((long)Math.Max(0, bytesPerSecond))}/s";
}
