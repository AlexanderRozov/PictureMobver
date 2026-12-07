using System.Globalization;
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
}
