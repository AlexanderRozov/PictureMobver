using System.Text.Json;
using System.Text.RegularExpressions;
using Microsoft.Extensions.Logging;

namespace PictureMobver.Infrastructure.Diagnostics;

/// <summary>Single structured JSONL logging pipeline shared by all application subsystems.</summary>
public static class PictureMobverLogging
{
    private static readonly Lazy<ILoggerFactory> Factory = new(CreateFactory);

    public static ILogger<T> CreateLogger<T>() => Factory.Value.CreateLogger<T>();
    public static ILogger CreateLogger(string categoryName) => Factory.Value.CreateLogger(categoryName);

    private static ILoggerFactory CreateFactory()
    {
        var configuredLevel = Environment.GetEnvironmentVariable("PICTUREMOBVER_LOG_LEVEL");
        var minimumLevel = Enum.TryParse<LogLevel>(configuredLevel, true, out var parsed) && parsed != LogLevel.None
            ? parsed
            : LogLevel.Information;
        return LoggerFactory.Create(builder =>
        {
            builder.SetMinimumLevel(minimumLevel);
            builder.AddProvider(new JsonLineFileLoggerProvider());
        });
    }

    private sealed class JsonLineFileLoggerProvider : ILoggerProvider
    {
        private readonly object _sync = new();
        private readonly AsyncLocal<ScopeNode?> _currentScope = new();
        private readonly string _directory = Path.Combine(
            Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData),
            "PictureMobver", "logs");

        public ILogger CreateLogger(string categoryName) => new FileLogger(this, categoryName);

        private IDisposable BeginScope(object? state)
        {
            var node = new ScopeNode(state, _currentScope.Value);
            _currentScope.Value = node;
            return new ScopeLease(this, node);
        }

        private void Write(
            string category, LogLevel level, EventId eventId, string message,
            Exception? exception, IReadOnlyDictionary<string, object?> properties)
        {
            try
            {
                var scopes = GetScopes();
                var record = new
                {
                    timestamp = DateTimeOffset.UtcNow,
                    level = level.ToString(),
                    category,
                    eventId = eventId.Id,
                    eventName = eventId.Name,
                    message = Sanitize(message),
                    properties,
                    scopes,
                    exception = exception is null ? null : Sanitize(exception.ToString()),
                    processId = Environment.ProcessId,
                    threadId = Environment.CurrentManagedThreadId
                };
                var line = JsonSerializer.Serialize(record) + Environment.NewLine;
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

        private IReadOnlyList<object?> GetScopes()
        {
            var scopes = new List<object?>();
            for (var node = _currentScope.Value; node is not null; node = node.Parent)
            {
                if (node.State is IEnumerable<KeyValuePair<string, object?>> values)
                    scopes.Add(values.ToDictionary(pair => pair.Key, pair => SanitizeValue(pair.Value)));
                else if (node.State is not null)
                    scopes.Add(Sanitize(node.State.ToString() ?? string.Empty));
            }
            scopes.Reverse();
            return scopes;
        }

        private static IReadOnlyDictionary<string, object?> GetProperties<TState>(TState state)
        {
            var properties = new Dictionary<string, object?>(StringComparer.Ordinal);
            if (state is IEnumerable<KeyValuePair<string, object?>> values)
            {
                foreach (var pair in values)
                {
                    if (!string.Equals(pair.Key, "{OriginalFormat}", StringComparison.Ordinal))
                        properties[pair.Key] = SanitizeValue(pair.Value);
                }
            }
            return properties;
        }

        private static object? SanitizeValue(object? value) =>
            value is string text ? Sanitize(text) : value;

        private static string Sanitize(string value)
        {
            var sanitized = Regex.Replace(value, @"(?<=/s/)[^/""'\s?]+", "[redacted]");
            sanitized = Regex.Replace(sanitized, @"(?<=/g/\d+/)[^/""'\s?]+", "[redacted]");
            return Regex.Replace(sanitized, @"(https?://[^""'\s?]+)\?[^""'\s]+", "$1?[query-redacted]");
        }

        public void Dispose() { }

        private sealed class FileLogger(JsonLineFileLoggerProvider owner, string category) : ILogger
        {
            public IDisposable? BeginScope<TState>(TState state) where TState : notnull => owner.BeginScope(state);
            public bool IsEnabled(LogLevel logLevel) => logLevel != LogLevel.None;

            public void Log<TState>(LogLevel logLevel, EventId eventId, TState state,
                Exception? exception, Func<TState, Exception?, string> formatter)
            {
                if (!IsEnabled(logLevel)) return;
                owner.Write(category, logLevel, eventId, formatter(state, exception), exception,
                    GetProperties(state));
            }
        }

        private sealed record ScopeNode(object? State, ScopeNode? Parent);

        private sealed class ScopeLease(JsonLineFileLoggerProvider owner, ScopeNode node) : IDisposable
        {
            private bool _disposed;

            public void Dispose()
            {
                if (_disposed) return;
                _disposed = true;
                if (ReferenceEquals(owner._currentScope.Value, node))
                    owner._currentScope.Value = node.Parent;
            }
        }
    }
}
