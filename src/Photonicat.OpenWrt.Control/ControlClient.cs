using System;
using System.Net.Sockets;
using System.Threading;
using System.Threading.Tasks;

namespace Photonicat.OpenWrt.Control;

/// <summary>
/// Sends a single control request to the daemon and returns its response.
/// </summary>
/// <remarks>
/// The client mirrors the baseline contract: one connection per request, a JSON object terminated
/// by a NUL byte, and a response that is also terminated by a NUL byte. A missing response or a
/// timeout yields <see langword="null"/>, because the daemon stays silent on unknown commands.
/// </remarks>
public sealed class ControlClient
{
    private readonly string _socketPath;

    /// <summary>
    /// Initializes a new instance of the <see cref="ControlClient"/> class.
    /// </summary>
    /// <param name="socketPath">Path of the Unix domain socket.</param>
    /// <exception cref="ArgumentException">Thrown when <paramref name="socketPath"/> is empty.</exception>
    public ControlClient(string socketPath)
    {
        ArgumentException.ThrowIfNullOrEmpty(socketPath);
        _socketPath = socketPath;
    }

    /// <summary>
    /// Sends a request and waits for the response.
    /// </summary>
    /// <param name="request">UTF-8 encoded JSON object, without the terminator.</param>
    /// <param name="timeout">Maximum time to wait for the response.</param>
    /// <param name="cancellationToken">Token that cancels the operation.</param>
    /// <returns>
    /// The response bytes without the terminator, or <see langword="null"/> when the daemon did not
    /// answer in time.
    /// </returns>
    public async Task<byte[]?> SendAsync(
        ReadOnlyMemory<byte> request,
        TimeSpan timeout,
        CancellationToken cancellationToken = default)
    {
        using var socket = new Socket(AddressFamily.Unix, SocketType.Stream, ProtocolType.Unspecified);
        using var timeoutSource = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        timeoutSource.CancelAfter(timeout);

        try
        {
            await socket.ConnectAsync(new UnixDomainSocketEndPoint(_socketPath), timeoutSource.Token);

            var payload = new byte[request.Length + 1];
            request.Span.CopyTo(payload);
            payload[^1] = ControlProtocol.MessageTerminator;

            await socket.SendAsync(payload, SocketFlags.None, timeoutSource.Token);

            var reader = new ControlMessageReader();
            var buffer = new byte[ControlProtocol.ReadChunkSize];

            while (true)
            {
                var read = await socket.ReceiveAsync(buffer.AsMemory(), SocketFlags.None, timeoutSource.Token);

                if (read == 0)
                {
                    return null;
                }

                reader.Append(buffer.AsSpan(0, read));

                if (reader.TryRead(out var message))
                {
                    return message.ToArray();
                }
            }
        }
        catch (Exception exception) when (exception is SocketException or OperationCanceledException)
        {
            return null;
        }
    }
}
