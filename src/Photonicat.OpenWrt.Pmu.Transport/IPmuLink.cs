using Photonicat.OpenWrt.Pmu.Protocol;
using System;

namespace Photonicat.OpenWrt.Pmu.Transport;

/// <summary>
/// Link layer of the PMU protocol: command queue, acknowledgement matching, retries and frame dispatch.
/// </summary>
/// <remarks>
/// The link never blocks. Callers enqueue commands and drive the state machine with
/// <see cref="ProcessOnce"/>, which makes the behaviour deterministic in tests and keeps blocking
/// waits in the host loop instead of the protocol code.
/// </remarks>
public interface IPmuLink
{
    /// <summary>Gets a value indicating whether the underlying serial port is open.</summary>
    bool IsOpen { get; }

    /// <summary>Gets a value indicating whether the next <see cref="ProcessOnce"/> call wants to write.</summary>
    bool WantsWrite { get; }

    /// <summary>Gets the number of commands waiting in the queue, excluding the command in flight.</summary>
    int PendingCommandCount { get; }

    /// <summary>Raised for every frame the PMU sends to the host, including acknowledgements.</summary>
    event Action<PmuFrame>? FrameReceived;

    /// <summary>Raised when a command leaves the link, either acknowledged or given up.</summary>
    event Action<PmuCommand, bool>? CommandCompleted;

    /// <summary>
    /// Opens the underlying serial port.
    /// </summary>
    /// <param name="devicePath">Path of the serial device.</param>
    /// <param name="baudRate">Baud rate to configure.</param>
    /// <returns><see langword="true"/> when the port was opened.</returns>
    bool TryOpen(string devicePath, int baudRate);

    /// <summary>Closes the underlying serial port and drops the command in flight.</summary>
    void Close();

    /// <summary>
    /// Queues a command that uses the next frame number.
    /// </summary>
    /// <param name="command">Command to send.</param>
    /// <param name="payload">Payload of the command; may be empty.</param>
    /// <param name="needsAck">Whether the PMU must acknowledge the command.</param>
    /// <returns><see langword="true"/> when the command was queued.</returns>
    bool Enqueue(PmuCommand command, ReadOnlyMemory<byte> payload, bool needsAck);

    /// <summary>
    /// Queues an acknowledgement that echoes the frame number of the request.
    /// </summary>
    /// <param name="command">Acknowledgement command to send.</param>
    /// <param name="frameNumber">Frame number of the request being acknowledged.</param>
    /// <param name="payload">Payload of the acknowledgement; may be empty.</param>
    /// <returns><see langword="true"/> when the acknowledgement was queued.</returns>
    bool EnqueueAcknowledgement(PmuCommand command, ushort frameNumber, ReadOnlyMemory<byte> payload);

    /// <summary>
    /// Runs one iteration of the link state machine.
    /// </summary>
    /// <returns>The number of milliseconds the caller may wait before the next iteration.</returns>
    int ProcessOnce();
}
