using Microsoft.Extensions.Logging;
using System;
using System.IO;
using System.Net.Sockets;
using System.Threading;
using System.Threading.Tasks;

namespace Photonicat.OpenWrt.Control;

/// <summary>
/// Serves the control protocol on a Unix domain socket.
/// </summary>
/// <remarks>
/// Requests are JSON objects terminated by a NUL byte; responses are JSON objects terminated by a
/// NUL byte. Invalid requests and unknown commands are answered with silence, exactly like the
/// baseline daemon, so clients must time out on their own.
/// </remarks>
public sealed class ControlServer : IAsyncDisposable
{
    private readonly string _socketPath;
    private readonly ControlResponseBuilder _responses;
    private readonly ILogger<ControlServer> _logger;
    private readonly CancellationTokenSource _shutdown = new();

    private Socket? _listener;
    private Task? _acceptLoop;

    /// <summary>
    /// Initializes a new instance of the <see cref="ControlServer"/> class.
    /// </summary>
    /// <param name="socketPath">Path of the Unix domain socket.</param>
    /// <param name="dispatcher">Dispatcher that resolves command handlers.</param>
    /// <param name="logger">Logger used for diagnostics.</param>
    /// <exception cref="ArgumentNullException">Thrown when one of the arguments is <see langword="null"/>.</exception>
    public ControlServer(string socketPath, IControlCommandDispatcher dispatcher, ILogger<ControlServer> logger)
    {
        ArgumentException.ThrowIfNullOrEmpty(socketPath);
        ArgumentNullException.ThrowIfNull(dispatcher);
        ArgumentNullException.ThrowIfNull(logger);

        _socketPath = socketPath;
        _responses = new ControlResponseBuilder(dispatcher, logger);
        _logger = logger;
    }

    /// <summary>Gets a value indicating whether the server is listening.</summary>
    public bool IsRunning => _listener is not null;

    /// <summary>
    /// Binds the socket and starts accepting connections.
    /// </summary>
    /// <exception cref="SocketException">Thrown when the socket cannot be bound.</exception>
    /// <exception cref="IOException">Thrown when a stale socket file cannot be removed.</exception>
    public void Start()
    {
        if (_listener is not null)
        {
            return;
        }

        if (File.Exists(_socketPath))
        {
            File.Delete(_socketPath);
        }

        var listener = new Socket(AddressFamily.Unix, SocketType.Stream, ProtocolType.Unspecified);
        listener.Bind(new UnixDomainSocketEndPoint(_socketPath));
        listener.Listen(16);

        _listener = listener;
        _acceptLoop = Task.Run(() => AcceptLoopAsync(_shutdown.Token), CancellationToken.None);

        _logger.LogInformation("Control socket listening on {Path}.", _socketPath);
    }

    /// <summary>
    /// Stops accepting connections and removes the socket file.
    /// </summary>
    /// <returns>A task that completes when the accept loop has finished.</returns>
    public async Task StopAsync()
    {
        if (_listener is null)
        {
            return;
        }

        await _shutdown.CancelAsync();
        _listener.Close();
        _listener = null;

        if (_acceptLoop is not null)
        {
            try
            {
                await _acceptLoop;
            }
            catch (OperationCanceledException)
            {
                // The loop observes the cancellation token; nothing else to do.
            }

            _acceptLoop = null;
        }

        TryDeleteSocketFile();
    }

    /// <inheritdoc />
    public async ValueTask DisposeAsync()
    {
        await StopAsync();
        _shutdown.Dispose();
    }

    private async Task AcceptLoopAsync(CancellationToken cancellationToken)
    {
        var listener = _listener;

        if (listener is null)
        {
            return;
        }

        while (!cancellationToken.IsCancellationRequested)
        {
            Socket connection;

            try
            {
                connection = await listener.AcceptAsync(cancellationToken);
            }
            catch (Exception exception) when (exception is SocketException or OperationCanceledException or ObjectDisposedException)
            {
                return;
            }

            _ = Task.Run(() => HandleConnectionAsync(connection, cancellationToken), CancellationToken.None);
        }
    }

    private async Task HandleConnectionAsync(Socket connection, CancellationToken cancellationToken)
    {
        using (connection)
        {
            var reader = new ControlMessageReader();
            var buffer = new byte[ControlProtocol.ReadChunkSize];

            try
            {
                while (!cancellationToken.IsCancellationRequested)
                {
                    var read = await connection.ReceiveAsync(buffer.AsMemory(), SocketFlags.None, cancellationToken);

                    if (read == 0)
                    {
                        break;
                    }

                    reader.Append(buffer.AsSpan(0, read));

                    while (reader.TryRead(out var message))
                    {
                        if (!_responses.TryBuild(message, out var response, out var deferred))
                        {
                            continue;
                        }

                        await connection.SendAsync(response, SocketFlags.None, cancellationToken);
                        deferred?.Invoke();
                    }
                }
            }
            catch (Exception exception) when (exception is SocketException or OperationCanceledException or ObjectDisposedException)
            {
                _logger.LogDebug("Control connection closed: {Message}", exception.Message);
            }
        }

        _logger.LogDebug("Control client disconnected.");
    }
    private void TryDeleteSocketFile()
    {
        try
        {
            if (File.Exists(_socketPath))
            {
                File.Delete(_socketPath);
            }
        }
        catch (IOException exception)
        {
            _logger.LogWarning("Failed to remove the control socket {Path}: {Message}", _socketPath, exception.Message);
        }
    }
}
