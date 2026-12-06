using System;

namespace Photonicat.OpenWrt.Pmu.Protocol;

/// <summary>
/// Accumulates bytes read from the PMU serial port and extracts complete frames.
/// </summary>
/// <remarks>
/// The reader resynchronises on the start-of-frame byte, keeps incomplete frames until the
/// remaining bytes arrive and bounds its buffer the same way the baseline daemon does.
/// </remarks>
public sealed class PmuFrameReader
{
    private byte[] _buffer;
    private int _length;

    /// <summary>
    /// Initializes a new instance of the <see cref="PmuFrameReader"/> class.
    /// </summary>
    /// <param name="initialCapacity">Initial capacity of the internal buffer in bytes.</param>
    /// <exception cref="ArgumentOutOfRangeException">Thrown when <paramref name="initialCapacity"/> is not positive.</exception>
    public PmuFrameReader(int initialCapacity = 4096)
    {
        ArgumentOutOfRangeException.ThrowIfLessThanOrEqual(initialCapacity, 0);
        _buffer = new byte[initialCapacity];
    }

    /// <summary>Gets the number of buffered bytes that have not been consumed yet.</summary>
    public int BufferedLength => _length;

    /// <summary>
    /// Appends freshly read bytes to the internal buffer.
    /// </summary>
    /// <param name="data">Bytes read from the serial port.</param>
    public void Append(ReadOnlySpan<byte> data)
    {
        if (data.IsEmpty)
        {
            return;
        }

        EnsureCapacity(_length + data.Length);
        data.CopyTo(_buffer.AsSpan(_length));
        _length += data.Length;

        if (_length > PmuProtocolConstants.ReadBufferTrimThreshold)
        {
            var keep = PmuProtocolConstants.ReadBufferRetainedLength;
            Buffer.BlockCopy(_buffer, _length - keep, _buffer, 0, keep);
            _length = keep;
        }
    }

    /// <summary>
    /// Attempts to extract the next complete frame.
    /// </summary>
    /// <param name="frame">Receives the decoded frame when one is available.</param>
    /// <returns><see langword="true"/> when a frame was decoded.</returns>
    public bool TryRead(out PmuFrame frame)
    {
        var span = _buffer.AsSpan(0, _length);
        var offset = 0;

        while (true)
        {
            var index = span[offset..].IndexOf(PmuProtocolConstants.StartOfFrame);

            if (index < 0)
            {
                Consume(span.Length);
                frame = default;
                return false;
            }

            offset += index;

            var result = PmuFrame.TryDecode(span[offset..], out frame, out var consumed);

            switch (result)
            {
                case PmuFrameDecodeResult.Success:
                    Consume(offset + consumed);
                    return true;

                case PmuFrameDecodeResult.NeedMoreData:
                    Consume(offset);
                    return false;

                case PmuFrameDecodeResult.InvalidChecksum:
                    offset += consumed;
                    continue;

                default:
                    offset += 1;
                    continue;
            }
        }
    }

    /// <summary>
    /// Discards every buffered byte.
    /// </summary>
    public void Clear()
    {
        _length = 0;
    }

    private void Consume(int count)
    {
        if (count <= 0)
        {
            return;
        }

        var remaining = _length - count;

        if (remaining > 0)
        {
            Buffer.BlockCopy(_buffer, count, _buffer, 0, remaining);
        }

        _length = remaining;
    }

    private void EnsureCapacity(int required)
    {
        if (_buffer.Length >= required)
        {
            return;
        }

        var capacity = _buffer.Length;

        while (capacity < required)
        {
            capacity *= 2;
        }

        Array.Resize(ref _buffer, capacity);
    }
}
