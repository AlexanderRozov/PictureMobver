namespace PictureMobver.App.Features.LocalLibrary;

/// <summary>
/// Normalizes user-entered local tag text into the namespace and name stored by the tag repository.
/// </summary>
internal static class LocalLibraryTagName
{
    public static (string Namespace, string Name) Parse(string? rawTag)
    {
        if (string.IsNullOrWhiteSpace(rawTag))
            return (string.Empty, string.Empty);

        var value = rawTag.Trim();
        var separator = value.IndexOf(':');
        if (separator > 0 && separator < value.Length - 1)
        {
            return (
                value[..separator].Trim(),
                value[(separator + 1)..].Trim().Replace(' ', '_'));
        }

        return (string.Empty, value.Replace(' ', '_'));
    }
}
