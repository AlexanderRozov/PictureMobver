using System.Text.Json;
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
        private readonly string _directory = Path.Combine(
            Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData),
            "PictureMobver", "logs");

        public ILogger CreateLogger(string categoryName) => new FileLogger(this, categoryName);

        private void Write(string category, LogLevel level, EventId eventId, string message, Exception? exception)
        {
            try
            {
                Directory.CreateDirectory(_directory);
                var record = new
                {
                    timestamp = DateTimeOffset.UtcNow,
                    level = level.ToString(),
                    category,
                    eventId = eventId.Id,
                    eventName = eventId.Name,
                    message,
                    exception = exception?.ToString(),
                    processId = Environment.ProcessId,
                    threadId = Environment.CurrentManagedThreadId
                };
                var line = JsonSerializer.Serialize(record) + Environment.NewLine;
                var path = Path.Combine(_directory, $"picturemobver-{DateTimeOffset.UtcNow:yyyyMMdd}.jsonl");
                lock (_sync)
                    File.AppendAllText(path, line);
            }
            catch
            {
                // Logging must never interrupt application work.
            }
        }

        public void Dispose() { }

        private sealed class FileLogger(JsonLineFileLoggerProvider owner, string category) : ILogger
        {
            public IDisposable? BeginScope<TState>(TState state) where TState : notnull => NullScope.Instance;
            public bool IsEnabled(LogLevel logLevel) => logLevel != LogLevel.None;

            public void Log<TState>(LogLevel logLevel, EventId eventId, TState state,
                Exception? exception, Func<TState, Exception?, string> formatter)
            {
                if (!IsEnabled(logLevel)) return;
                owner.Write(category, logLevel, eventId, formatter(state, exception), exception);
            }
        }

        private sealed class NullScope : IDisposable
        {
            public static readonly NullScope Instance = new();
            public void Dispose() { }
        }
    }
}
