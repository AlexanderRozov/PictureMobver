using System.Text.Json.Serialization;

namespace PictureMobver.Infrastructure.Diagnostics;

internal sealed record PictureMobverLogRecord(
    DateTimeOffset Timestamp,
    string Level,
    string Category,
    int EventId,
    string? EventName,
    string Message,
    IReadOnlyDictionary<string, string?> Properties,
    IReadOnlyList<string> Scopes,
    string? Exception,
    int ProcessId,
    int ThreadId);
