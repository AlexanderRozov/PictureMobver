namespace PictureMobver.Core.Media;

/// <summary>
/// Tag-based media query. RequiredTags are ANDed, ExcludedTags are negated,
/// and each AnyOfGroups entry is an AND group; groups are ORed together.
/// If AnyOfGroups is empty it imposes no additional restriction.
/// </summary>
public sealed record MediaSearchQuery(
    IReadOnlyCollection<Guid>? RequiredTags = null,
    IReadOnlyCollection<Guid>? ExcludedTags = null,
    IReadOnlyCollection<IReadOnlyCollection<Guid>>? AnyOfGroups = null,
    bool IncludeDescendants = false,
    bool IncludeUnavailable = false,
    int Limit = 100,
    int Offset = 0)
{
    public void Validate()
    {
        if (Limit is < 1 or > 1000)
            throw new ArgumentOutOfRangeException(nameof(Limit), "Limit must be between 1 and 1000.");
        if (Offset < 0)
            throw new ArgumentOutOfRangeException(nameof(Offset));
        if ((RequiredTags?.Count ?? 0) > 100 ||
            (ExcludedTags?.Count ?? 0) > 100 ||
            (AnyOfGroups?.Count ?? 0) > 50 ||
            (AnyOfGroups?.Any(group => group.Count > 100) ?? false))
            throw new ArgumentException("A media query contains too many tag conditions.");
        if ((RequiredTags?.Any(id => id == Guid.Empty) ?? false) ||
            (ExcludedTags?.Any(id => id == Guid.Empty) ?? false) ||
            (AnyOfGroups?.Any(group => group.Any(id => id == Guid.Empty)) ?? false))
            throw new ArgumentException("Tag IDs cannot be empty.");
    }
}