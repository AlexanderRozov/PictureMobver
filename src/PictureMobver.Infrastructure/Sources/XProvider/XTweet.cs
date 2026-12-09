namespace PictureMobver.Infrastructure.Sources.XProvider;

internal sealed record XTweet
{
    public string Id { get; init; } = string.Empty;
    public string Author { get; init; } = string.Empty;
    public string Text { get; init; } = string.Empty;
    public string Date { get; init; } = string.Empty;
    public string PostUrl { get; init; } = string.Empty;
    public List<string> Images { get; init; } = [];
}
