using System.Globalization;
using System.Text.Json;
using System.Text.RegularExpressions;
using Microsoft.Extensions.Logging;

namespace PictureMobver.Infrastructure.Diagnostics;

internal sealed class JsonLineFileLogger(JsonLineFileLoggerProvider owner, string category) : ILogger
{
    public IDisposable? BeginScope<TState>(TState state) where TState : notnull => owner.BeginScope(state);
    public bool IsEnabled(LogLevel logLevel) => logLevel != LogLevel.None;

    public void Log<TState>(LogLevel logLevel, EventId eventId, TState state,
        Exception? exception, Func<TState, Exception?, string> formatter)
    {
        if (!IsEnabled(logLevel)) return;
        owner.Write(category, logLevel, eventId, formatter(state, exception), exception,
            JsonLineFileLoggerProvider.GetProperties(state));
    }
}
