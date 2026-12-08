namespace PictureMobver.Infrastructure.Diagnostics;

internal sealed record ScopeNode(object? State, ScopeNode? Parent);
