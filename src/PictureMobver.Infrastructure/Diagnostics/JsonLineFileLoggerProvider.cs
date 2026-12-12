using Microsoft.Extensions.Logging;
using PictureMobver.Infrastructure.Serialization;
using System.Globalization;
using System.Text.Json;
using System.Text.RegularExpressions;

namespace PictureMobver.Infrastructure.Diagnostics;

internal sealed class JsonLineFileLoggerProvider : ILoggerProvider
{
    private readonly object _sync = new();
    private readonly AsyncLocal<ScopeNode?> _currentScope = new();
    private readonly string _directory = Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData),
        "PictureMobver", "logs");

    public ILogger CreateLogger(string categoryName) => new FileLogger(this, categoryName);

    internal IDisposable BeginScope(object? state)
    {
        var node = new ScopeNode(state, _currentScope.Value);
        _currentScope.Value = node;
        return new ScopeLease(this, node);
    }

    internal void EndScope(ScopeNode node)
    {
        if (ReferenceEquals(_currentScope.Value, node))
            _currentScope.Value = node.Parent;
    }

    internal void Write(
            string category, LogLevel level, EventId eventId, string message,
            Exception? exception, IReadOnlyDictionary<string, string?> properties)
    {
        try
        {
            var record = new PictureMobverLogRecord(
                DateTimeOffset.UtcNow,
                level.ToString(),
                category,
                eventId.Id,
                eventId.Name,
                Sanitize(message),
                properties,
                GetScopes(),
                exception is null ? null : Sanitize(exception.ToString()),
                Environment.ProcessId,
                Environment.CurrentManagedThreadId);
            var line = JsonSerializer.Serialize(record, InfrastructureJsonContext.CamelCase.PictureMobverLogRecord)
                + Environment.NewLine;
            var path = Path.Combine(_directory, $"picturemobver-{DateTimeOffset.UtcNow:yyyyMMdd}.jsonl");
            lock (_sync)
            {
                Directory.CreateDirectory(_directory);
                File.AppendAllText(path, line);
            }
        }
        catch
        {
            // Logging must never interrupt application work.
        }
    }

    private IReadOnlyList<string> GetScopes()
    {
        var scopes = new List<string>();
        for (var node = _currentScope.Value; node is not null; node = node.Parent)
        {
            if (node.State is IEnumerable<KeyValuePair<string, object?>> values)
            {
                foreach (var pair in values)
                    scopes.Add($"{pair.Key}={Sanitize(ToInvariantString(pair.Value))}");
            }
            else if (node.State is not null)
            {
                scopes.Add(Sanitize(ToInvariantString(node.State)));
            }
        }
        scopes.Reverse();
        return scopes;
    }

    internal static IReadOnlyDictionary<string, string?> GetProperties<TState>(TState state)
    {
        var properties = new Dictionary<string, string?>(StringComparer.Ordinal);
        if (state is IEnumerable<KeyValuePair<string, object?>> values)
        {
            foreach (var pair in values)
            {
                if (!string.Equals(pair.Key, "{OriginalFormat}", StringComparison.Ordinal))
                    properties[pair.Key] = Sanitize(ToInvariantString(pair.Value));
            }
        }
        return properties;
    }

    private static string ToInvariantString(object? value) => value switch
    {
        null => string.Empty,
        IFormattable formattable => formattable.ToString(null, CultureInfo.InvariantCulture) ?? string.Empty,
        _ => value.ToString() ?? string.Empty
    };

    private static string Sanitize(string value)
    {
        var sanitized = Regex.Replace(value, @"(?<=/s/)[^/""'\s?]+", "[redacted]");
        sanitized = Regex.Replace(sanitized, @"(?<=/g/\d+/)[^/""'\s?]+", "[redacted]");
        return Regex.Replace(sanitized, @"(https?://[^""'\s?]+)\?[^""'\s]+", "$1?[query-redacted]");
    }

    public void Dispose() { }


}
