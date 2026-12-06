using System;
using System.Threading;
using System.Threading.Tasks;
using Microsoft.Extensions.Logging;
using Photonicat.OpenWrt.Pmu.Transport;

namespace Photonicat.OpenWrt.Daemon;

/// <summary>
/// Drives the PMU link state machine on a dedicated thread.
/// </summary>
/// <remarks>
/// The pump owns the blocking wait: it asks the link to process once and then waits in
/// <c>poll</c> until the port becomes readable, writable or the suggested timeout expires, so the
/// protocol code never blocks.
/// </remarks>
public sealed class PmuLinkPump
{
    private readonly IPmuLink _link;
    private readonly ISerialPort _port;
    private readonly ILogger<PmuLinkPump> _logger;

    /// <summary>
    /// Initializes a new instance of the <see cref="PmuLinkPump"/> class.
    /// </summary>
    /// <param name="link">Link to drive.</param>
    /// <param name="port">Serial port the link writes to and reads from.</param>
    /// <param name="logger">Logger used for diagnostics.</param>
    /// <exception cref="ArgumentNullException">Thrown when one of the arguments is <see langword="null"/>.</exception>
    public PmuLinkPump(IPmuLink link, ISerialPort port, ILogger<PmuLinkPump> logger)
    {
        ArgumentNullException.ThrowIfNull(link);
        ArgumentNullException.ThrowIfNull(port);
        ArgumentNullException.ThrowIfNull(logger);

        _link = link;
        _port = port;
        _logger = logger;
    }

    /// <summary>
    /// Runs the pump until the token is cancelled.
    /// </summary>
    /// <param name="cancellationToken">Token that stops the pump.</param>
    /// <returns>A task that completes when the pump stopped.</returns>
    public Task RunAsync(CancellationToken cancellationToken)
    {
        return Task.Factory.StartNew(
            () => LoopAsync(cancellationToken),
            cancellationToken,
            TaskCreationOptions.LongRunning,
            TaskScheduler.Default).Unwrap();
    }

    private async Task LoopAsync(CancellationToken cancellationToken)
    {
        while (!cancellationToken.IsCancellationRequested)
        {
            int wait;

            try
            {
                wait = _link.ProcessOnce();
            }
            catch (Exception exception) when (exception is not OperationCanceledException)
            {
                _logger.LogError(exception, "The PMU link failed; retrying.");
                wait = 100;
            }

            if (_port.IsOpen)
            {
                _port.Poll(wait, _link.WantsWrite);
                continue;
            }

            try
            {
                await Task.Delay(wait, cancellationToken);
            }
            catch (OperationCanceledException)
            {
                return;
            }
        }
    }
}
