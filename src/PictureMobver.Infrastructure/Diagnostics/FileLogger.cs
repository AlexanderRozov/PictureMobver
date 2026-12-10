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

    IDisposable? ILogger.BeginScope<TState>(TState state) =>
        _provider.BeginScope(state);

    bool ILogger.IsEnabled(LogLevel logLevel) => logLevel != LogLevel.None;

    void ILogger.Log<TState>(
        LogLevel logLevel,
        EventId eventId,
        TState state,
        Exception? exception,
        Func<TState, Exception?, string> formatter)
    {
        if (!((ILogger)this).IsEnabled(logLevel))
            return;

        var message = formatter(state, exception);
        var properties = JsonLineFileLoggerProvider.GetProperties(state);

        _provider.Write(_categoryName, logLevel, eventId, message, exception, properties);
    }
}
