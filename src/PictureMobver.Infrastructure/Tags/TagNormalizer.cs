using System.Text;

namespace PictureMobver.Infrastructure.Tags;

public static class TagNormalizer
{
    public static string Normalize(string value)
    {
        if (string.IsNullOrWhiteSpace(value))
            throw new ArgumentException("Tag text cannot be empty.", nameof(value));

        return value.Trim()
            .Normalize(NormalizationForm.FormKC)
            .ToLowerInvariant();
    }

    public static (string Namespace, string Name) Split(string value)
    {
        if (string.IsNullOrWhiteSpace(value))
            throw new ArgumentException("Tag text cannot be empty.", nameof(value));

        var trimmed = value.Trim();
        var separator = trimmed.IndexOf(':');
        return separator <= 0 || separator == trimmed.Length - 1
            ? (string.Empty, trimmed)
            : (trimmed[..separator].Trim(), trimmed[(separator + 1)..].Trim());
    }
}
