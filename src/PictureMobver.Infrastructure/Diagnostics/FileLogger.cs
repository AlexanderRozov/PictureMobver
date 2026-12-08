using Microsoft.Extensions.Logging;

namespace PictureMobver.Infrastructure.Diagnostics;

internal sealed class FileLogger : ILogger
{
    private readonly JsonLineFileLoggerProvider _provider;
    private readonly string _categoryName;

    public FileLogger(JsonLineFileLoggerProvider provider, string categoryName)
    {
        _provider = provider;
        _categoryName = categoryName;
    }

    public IDisposable? BeginScope<TState>(TState state) where TState : notnull =>
        _provider.BeginScope(state);

    public bool IsEnabled(LogLevel logLevel) => logLevel != LogLevel.None;

    public void Log<TState>(
        LogLevel logLevel,
        EventId eventId,
        TState state,
        Exception? exception,
        Func<TState, Exception?, string> formatter) where TState : notnull
    {
        if (!IsEnabled(logLevel))
            return;

        var message = formatter(state, exception);
        var properties = JsonLineFileLoggerProvider.GetProperties(state);

        _provider.Write(_categoryName, logLevel, eventId, message, exception, properties);
    }
}
