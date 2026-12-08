namespace PictureMobver.Core.Tags;

public sealed record Tag(
    Guid Id,
    string Namespace,
    string Name,
    string NormalizedName,
    string? Description,
    DateTimeOffset CreatedAtUtc)
{
    public string FullName => string.IsNullOrEmpty(Namespace) ? Name : $"{Namespace}:{Name}";
}
