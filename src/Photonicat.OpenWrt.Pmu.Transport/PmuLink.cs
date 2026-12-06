using Microsoft.Extensions.Logging;
using Photonicat.OpenWrt.Pmu.Protocol;
using System;
using System.Collections.Generic;

namespace Photonicat.OpenWrt.Pmu.Transport;

/// <summary>
/// Stop-and-wait link layer for the PMU serial protocol.
/// </summary>
/// <remarks>
/// The link keeps a single command in flight and a bounded queue behind it. A command that
/// expects an acknowledgement is written up to <see cref="PmuProtocolConstants.CommandRetryCount"/>
/// times, one second apart, and is dropped when the last attempt is not acknowledged. Commands
/// that do not expect an acknowledgement are written exactly once. Acknowledgements are matched
/// against the command in flight by command identifier and frame number.
/// </remarks>
public sealed class PmuLink : IPmuLink
{
    private const int IdleWaitMilliseconds = 100;

    private readonly object _sync = new();
    private readonly ISerialPort _port;
    private readonly TimeProvider _timeProvider;
    private readonly ILogger<PmuLink> _logger;
    private readonly Queue<PendingCommand> _queue = new();
    private readonly PmuFrameReader _reader = new();
    private readonly byte[] _readBuffer = new byte[PmuProtocolConstants.MaximumWriteChunk];

    private PendingCommand? _current;
    private ushort _frameNumber;
    private bool _wantsWrite;

    /// <summary>
    /// Initializes a new instance of the <see cref="PmuLink"/> class.
    /// </summary>
    /// <param name="port">Serial port used to reach the PMU.</param>
    /// <param name="timeProvider">Clock used for retry timing; must be monotonic.</param>
    /// <param name="logger">Logger used for protocol diagnostics.</param>
    /// <exception cref="ArgumentNullException">Thrown when one of the arguments is <see langword="null"/>.</exception>
    public PmuLink(ISerialPort port, TimeProvider timeProvider, ILogger<PmuLink> logger)
    {
        ArgumentNullException.ThrowIfNull(port);
        ArgumentNullException.ThrowIfNull(timeProvider);
        ArgumentNullException.ThrowIfNull(logger);

        _port = port;
        _timeProvider = timeProvider;
        _logger = logger;
    }

    /// <inheritdoc />
    public event Action<PmuFrame>? FrameReceived;

    /// <inheritdoc />
    public event Action<PmuCommand, bool>? CommandCompleted;

    /// <inheritdoc />
    public bool IsOpen => _port.IsOpen;

    /// <inheritdoc />
    public bool WantsWrite
    {
        get
        {
            lock (_sync)
            {
                return _wantsWrite;
            }
        }
    }

    /// <inheritdoc />
    public int PendingCommandCount
    {
        get
        {
            lock (_sync)
            {
                return _queue.Count;
            }
        }
    }

    /// <inheritdoc />
    public bool TryOpen(string devicePath, int baudRate)
    {
        lock (_sync)
        {
            try
            {
                _port.Open(devicePath, baudRate);
            }
            catch (Exception exception) when (exception is System.IO.IOException or PlatformNotSupportedException)
            {
                _logger.LogWarning("Failed to open PMU serial port {Device}: {Message}", devicePath, exception.Message);
                return false;
            }

            _logger.LogInformation("Opened PMU serial port {Device} at {BaudRate} baud.", devicePath, baudRate);
            return true;
        }
    }

    /// <inheritdoc />
    public void Close()
    {
        lock (_sync)
        {
            _port.Close();
            _current = null;
            _wantsWrite = false;
        }
    }

    /// <inheritdoc />
    public bool Enqueue(PmuCommand command, ReadOnlyMemory<byte> payload, bool needsAck)
    {
        lock (_sync)
        {
            var frameNumber = _frameNumber;
            _frameNumber = unchecked((ushort)(_frameNumber + 1));
            return EnqueueCore(command, payload, needsAck, frameNumber);
        }
    }

    /// <inheritdoc />
    public bool EnqueueAcknowledgement(PmuCommand command, ushort frameNumber, ReadOnlyMemory<byte> payload)
    {
        lock (_sync)
        {
            return EnqueueCore(command, payload, needsAck: false, frameNumber);
        }
    }

    /// <inheritdoc />
    public int ProcessOnce()
    {
        lock (_sync)
        {
            if (!_port.IsOpen)
            {
                _wantsWrite = false;
                return IdleWaitMilliseconds;
            }

            if (!PumpReads())
            {
                _wantsWrite = false;
                return IdleWaitMilliseconds;
            }

            PumpWrites();
            return ComputeWait(_timeProvider.GetTimestamp());
        }
    }

    private bool EnqueueCore(PmuCommand command, ReadOnlyMemory<byte> payload, bool needsAck, ushort frameNumber)
    {
        if (payload.Length > PmuProtocolConstants.MaximumPayloadLength)
        {
            _logger.LogWarning("Refusing command {Command} with a payload of {Length} bytes.", command, payload.Length);
            return false;
        }

        var frame = new byte[PmuProtocolConstants.MinimumFrameLength + payload.Length];

        if (!PmuFrame.TryEncode(frame, command, payload.Span, frameNumber, needsAck, out _))
        {
            _logger.LogWarning("Failed to encode command {Command}.", command);
            return false;
        }

        _queue.Enqueue(new PendingCommand(command, frame, frameNumber, needsAck));

        while (_queue.Count > PmuProtocolConstants.CommandQueueLimit)
        {
            var dropped = _queue.Dequeue();
            _logger.LogWarning("Dropped queued command {Command} because the queue is full.", dropped.Command);
        }

        return true;
    }

    private bool PumpReads()
    {
        while (true)
        {
            int read;

            try
            {
                read = _port.Read(_readBuffer);
            }
            catch (System.IO.IOException exception)
            {
                _logger.LogWarning("Reading the PMU serial port failed: {Message}", exception.Message);
                Close();
                return false;
            }

            if (read < 0)
            {
                _logger.LogWarning("Reading the PMU serial port failed; closing the port.");
                Close();
                return false;
            }

            if (read == 0)
            {
                return true;
            }

            _reader.Append(_readBuffer.AsSpan(0, read));

            while (_reader.TryRead(out var frame))
            {
                HandleFrame(frame);
            }
        }
    }

    private void HandleFrame(PmuFrame frame)
    {
        if (_current is not null &&
            (ushort)_current.Command + 1 == (ushort)frame.Command &&
            _current.FrameNumber == frame.FrameNumber)
        {
            var completed = _current;
            _current = null;
            _logger.LogDebug("Command {Command} acknowledged in frame {FrameNumber}.", completed.Command, frame.FrameNumber);
            CommandCompleted?.Invoke(completed.Command, true);
        }

        if (PmuProtocolConstants.IsHostDestination(frame.Destination))
        {
            FrameReceived?.Invoke(frame);
        }
    }

    private void PumpWrites()
    {
        var now = _timeProvider.GetTimestamp();

        while (true)
        {
            if (_current is null)
            {
                if (_queue.Count == 0)
                {
                    break;
                }

                _current = _queue.Dequeue();
            }

            var pending = _current;

            if (!pending.FirstRun && pending.Written == 0)
            {
                if (ElapsedMicroseconds(now, pending.Timestamp) <= PmuProtocolConstants.CommandTimeoutMicroseconds)
                {
                    break;
                }

                if (pending.RetriesRemaining == 0)
                {
                    _logger.LogWarning("Command {Command} was not acknowledged; giving up.", pending.Command);
                    Complete(pending, acknowledged: false);
                    continue;
                }
            }

            if (pending.Written >= pending.Frame.Length)
            {
                if (pending.NeedsAck)
                {
                    break;
                }

                Complete(pending, acknowledged: true);
                continue;
            }

            var chunk = Math.Min(
                PmuProtocolConstants.MaximumWriteChunk,
                pending.Frame.Length - pending.Written);

            int written;

            try
            {
                written = _port.Write(pending.Frame.AsSpan(pending.Written, chunk));
            }
            catch (System.IO.IOException exception)
            {
                _logger.LogWarning("Writing to the PMU serial port failed: {Message}", exception.Message);
                Close();
                return;
            }

            if (written < 0)
            {
                _logger.LogWarning("Writing to the PMU serial port failed; closing the port.");
                Close();
                return;
            }

            if (written == 0)
            {
                break;
            }

            pending.Written += written;
            pending.Timestamp = now;
            pending.FirstRun = false;
        }

        if (_current is not null && _current.Written >= _current.Frame.Length)
        {
            if (_current.NeedsAck && _current.RetriesRemaining > 0)
            {
                _current.RetriesRemaining--;
                _current.Written = 0;
            }
            else
            {
                Complete(_current, acknowledged: !_current.NeedsAck);
            }
        }
    }

    private int ComputeWait(long now)
    {
        if (_current is null)
        {
            _wantsWrite = _queue.Count > 0;
            return IdleWaitMilliseconds;
        }

        var pending = _current;
        var waitingForRetry = !pending.FirstRun && pending.Written == 0;

        if (waitingForRetry)
        {
            var elapsed = ElapsedMicroseconds(now, pending.Timestamp);

            if (elapsed <= PmuProtocolConstants.CommandTimeoutMicroseconds)
            {
                _wantsWrite = false;
                var remaining = PmuProtocolConstants.CommandTimeoutMicroseconds - elapsed;
                return (int)Math.Min((remaining / 1000) + 1, IdleWaitMilliseconds);
            }
        }

        _wantsWrite = pending.Written < pending.Frame.Length;
        return _wantsWrite ? 0 : IdleWaitMilliseconds;
    }

    private void Complete(PendingCommand pending, bool acknowledged)
    {
        _current = null;
        CommandCompleted?.Invoke(pending.Command, acknowledged);
    }

    private long ElapsedMicroseconds(long now, long start)
    {
        var ticks = now - start;
        return ticks * 1_000_000L / _timeProvider.TimestampFrequency;
    }

    private sealed class PendingCommand
    {
        public PendingCommand(PmuCommand command, byte[] frame, ushort frameNumber, bool needsAck)
        {
            Command = command;
            Frame = frame;
            FrameNumber = frameNumber;
            NeedsAck = needsAck;
            RetriesRemaining = needsAck ? PmuProtocolConstants.CommandRetryCount : 1;
            Timestamp = 0;
            FirstRun = true;
        }

        public PmuCommand Command { get; }

        public byte[] Frame { get; }

        public ushort FrameNumber { get; }

        public bool NeedsAck { get; }

        public int RetriesRemaining { get; set; }

        public int Written { get; set; }

        public long Timestamp { get; set; }

        public bool FirstRun { get; set; }
    }
}
