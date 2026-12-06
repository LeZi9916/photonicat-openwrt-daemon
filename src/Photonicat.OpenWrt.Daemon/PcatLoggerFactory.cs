using System;
using Microsoft.Extensions.Logging;

namespace Photonicat.OpenWrt.Daemon;

/// <summary>
/// Minimal logger factory that hands out loggers from a single <see cref="PcatLoggerProvider"/>.
/// </summary>
/// <remarks>
/// The daemon does not need the dependency injection based logging infrastructure, so it avoids
/// the concrete logging package and keeps the NativeAOT publish free of extra dependencies.
/// </remarks>
public sealed class PcatLoggerFactory : ILoggerFactory
{
    private readonly PcatLoggerProvider _provider;

    /// <summary>
    /// Initializes a new instance of the <see cref="PcatLoggerFactory"/> class.
    /// </summary>
    /// <param name="provider">Provider that creates the loggers.</param>
    /// <exception cref="ArgumentNullException">Thrown when <paramref name="provider"/> is <see langword="null"/>.</exception>
    public PcatLoggerFactory(PcatLoggerProvider provider)
    {
        ArgumentNullException.ThrowIfNull(provider);
        _provider = provider;
    }

    /// <inheritdoc />
    public void AddProvider(ILoggerProvider provider)
    {
        // The daemon uses a single fixed provider; additional providers are ignored.
    }

    /// <inheritdoc />
    public ILogger CreateLogger(string categoryName)
    {
        return _provider.CreateLogger(categoryName);
    }

    /// <inheritdoc />
    public void Dispose()
    {
        _provider.Dispose();
    }
}
