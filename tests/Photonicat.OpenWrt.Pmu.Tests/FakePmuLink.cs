using Photonicat.OpenWrt.Pmu.Protocol;
using Photonicat.OpenWrt.Pmu.Transport;
using System;
using System.Collections.Generic;

namespace Photonicat.OpenWrt.Pmu.Tests;

/// <summary>
/// Link double that records queued commands and lets the test inject frames.
/// </summary>
public sealed class FakePmuLink : IPmuLink
{
    /// <summary>Gets the commands the manager queued, in order.</summary>
    public List<QueuedCommand> Queued { get; } = [];

    /// <inheritdoc />
    public event Action<PmuFrame>? FrameReceived;

    /// <inheritdoc />
    public event Action<PmuCommand, bool>? CommandCompleted;

    /// <inheritdoc />
    public bool IsOpen { get; private set; }

    /// <inheritdoc />
    public bool WantsWrite => false;

    /// <inheritdoc />
    public int PendingCommandCount => 0;

    /// <summary>Gets or sets a value indicating whether <see cref="TryOpen"/> succeeds.</summary>
    public bool OpenSucceeds { get; set; } = true;

    /// <summary>Gets the number of times the manager tried to open the port.</summary>
    public int OpenAttempts { get; private set; }

    /// <inheritdoc />
    public bool TryOpen(string devicePath, int baudRate)
    {
        OpenAttempts++;
        IsOpen = OpenSucceeds;
        return OpenSucceeds;
    }

    /// <inheritdoc />
    public void Close()
    {
        IsOpen = false;
    }

    /// <inheritdoc />
    public bool Enqueue(PmuCommand command, ReadOnlyMemory<byte> payload, bool needsAck)
    {
        Queued.Add(new QueuedCommand(command, payload.ToArray(), needsAck, null));
        return true;
    }

    /// <inheritdoc />
    public bool EnqueueAcknowledgement(PmuCommand command, ushort frameNumber, ReadOnlyMemory<byte> payload)
    {
        Queued.Add(new QueuedCommand(command, payload.ToArray(), false, frameNumber));
        return true;
    }

    /// <inheritdoc />
    public int ProcessOnce()
    {
        return 100;
    }

    /// <summary>
    /// Delivers a frame to the manager.
    /// </summary>
    /// <param name="frame">Frame to deliver.</param>
    public void InjectFrame(PmuFrame frame)
    {
        FrameReceived?.Invoke(frame);
    }

    /// <summary>
    /// Reports the completion of a command.
    /// </summary>
    /// <param name="command">Command that completed.</param>
    /// <param name="acknowledged">Whether the command was acknowledged.</param>
    public void CompleteCommand(PmuCommand command, bool acknowledged)
    {
        CommandCompleted?.Invoke(command, acknowledged);
    }

    /// <summary>
    /// A command the manager queued.
    /// </summary>
    /// <param name="Command">Command identifier.</param>
    /// <param name="Payload">Payload bytes.</param>
    /// <param name="NeedsAck">Whether the command expects an acknowledgement.</param>
    /// <param name="FrameNumber">Frame number of an acknowledgement, or <see langword="null"/> for a normal command.</param>
    public sealed record QueuedCommand(PmuCommand Command, byte[] Payload, bool NeedsAck, ushort? FrameNumber);
}
