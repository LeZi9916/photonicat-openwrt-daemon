using Microsoft.Extensions.Logging;
using System;
using System.Globalization;
using System.IO;

namespace Photonicat.OpenWrt.Daemon;

/// <summary>
/// Logger provider that writes the four daemon log levels to standard error and, when enabled, to
/// the log file of the baseline daemon.
/// </summary>
public sealed class PcatLoggerProvider : ILoggerProvider
{
    private readonly TextWriter _error;
    private readonly TextWriter? _file;
    private readonly TimeProvider _timeProvider;

    /// <summary>
    /// Initializes a new instance of the <see cref="PcatLoggerProvider"/> class.
    /// </summary>
    /// <param name="error">Writer that receives informational and higher levels.</param>
    /// <param name="file">Writer that receives every level, or <see langword="null"/> when file logging is off.</param>
    /// <param name="timeProvider">Clock used for the timestamps.</param>
    /// <exception cref="ArgumentNullException">Thrown when a required argument is <see langword="null"/>.</exception>
    public PcatLoggerProvider(TextWriter error, TextWriter? file, TimeProvider timeProvider)
    {
        ArgumentNullException.ThrowIfNull(error);
        ArgumentNullException.ThrowIfNull(timeProvider);

        _error = error;
        _file = file;
        _timeProvider = timeProvider;
    }

    /// <inheritdoc />
    public ILogger CreateLogger(string categoryName)
    {
        return new PcatLogger(this, categoryName);
    }

    /// <inheritdoc />
    public void Dispose()
    {
        _file?.Dispose();
    }

    private void Write(LogLevel level, string categoryName, string message, Exception? exception)
    {
        var timestamp = _timeProvider.GetLocalNow().ToString("yyyy/MM/dd HH:mm:ss", CultureInfo.InvariantCulture);
        var line = $"[{timestamp}] {MapLevel(level)} {categoryName}: {message}";

        if (exception is not null)
        {
            line += $" ({exception.GetType().Name}: {exception.Message})";
        }

        _file?.WriteLine(line);

        if (level <= LogLevel.Information)
        {
            _error.WriteLine(line);
        }
    }

    private static string MapLevel(LogLevel level)
    {
        return level switch
        {
            LogLevel.Trace or LogLevel.Debug => "DEBUG",
            LogLevel.Information => "INFO",
            LogLevel.Warning => "WARNING",
            _ => "ERROR",
        };
    }

    private sealed class PcatLogger : ILogger
    {
        private readonly PcatLoggerProvider _provider;
        private readonly string _categoryName;

        public PcatLogger(PcatLoggerProvider provider, string categoryName)
        {
            _provider = provider;
            _categoryName = categoryName;
        }

        public IDisposable? BeginScope<TState>(TState state)
            where TState : notnull
        {
            return null;
        }

        public bool IsEnabled(LogLevel logLevel)
        {
            return logLevel != LogLevel.None;
        }

        public void Log<TState>(
            LogLevel logLevel,
            EventId eventId,
            TState state,
            Exception? exception,
            Func<TState, Exception?, string> formatter)
        {
            if (!IsEnabled(logLevel))
            {
                return;
            }

            ArgumentNullException.ThrowIfNull(formatter);

            _provider.Write(logLevel, _categoryName, formatter(state, exception), exception);
        }
    }
}
