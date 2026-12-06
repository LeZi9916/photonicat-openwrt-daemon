using System;

namespace Photonicat.OpenWrt.Control;

/// <summary>
/// Splits a byte stream into NUL terminated control messages.
/// </summary>
/// <remarks>
/// The reader keeps incomplete messages until the remaining bytes arrive and bounds its buffer
/// the same way the baseline daemon does, dropping the oldest megabyte once the limit is exceeded.
/// A message returned by <see cref="TryRead"/> stays valid until the next call on this reader.
/// </remarks>
public sealed class ControlMessageReader
{
    private byte[] _buffer;
    private int _length;
    private int _offset;

    /// <summary>
    /// Initializes a new instance of the <see cref="ControlMessageReader"/> class.
    /// </summary>
    /// <param name="initialCapacity">Initial capacity of the internal buffer in bytes.</param>
    /// <exception cref="ArgumentOutOfRangeException">Thrown when <paramref name="initialCapacity"/> is not positive.</exception>
    public ControlMessageReader(int initialCapacity = 4096)
    {
        ArgumentOutOfRangeException.ThrowIfLessThanOrEqual(initialCapacity, 0);
        _buffer = new byte[initialCapacity];
    }

    /// <summary>Gets the number of buffered bytes that have not been consumed yet.</summary>
    public int BufferedLength => _length - _offset;

    /// <summary>
    /// Appends freshly read bytes to the internal buffer.
    /// </summary>
    /// <param name="data">Bytes read from the connection.</param>
    public void Append(ReadOnlySpan<byte> data)
    {
        if (data.IsEmpty)
        {
            return;
        }

        Compact();

        if (_length > ControlProtocol.InputBufferLimit)
        {
            var drop = Math.Min(ControlProtocol.InputBufferDropLength, _length);
            var remaining = _length - drop;
            Buffer.BlockCopy(_buffer, drop, _buffer, 0, remaining);
            _length = remaining;
        }

        EnsureCapacity(_length + data.Length);
        data.CopyTo(_buffer.AsSpan(_length));
        _length += data.Length;
    }

    /// <summary>
    /// Attempts to extract the next non-empty message.
    /// </summary>
    /// <param name="message">
    /// Receives the message bytes without the terminator. The span stays valid until the next call
    /// on this reader.
    /// </param>
    /// <returns><see langword="true"/> when a message was extracted.</returns>
    public bool TryRead(out ReadOnlySpan<byte> message)
    {
        Compact();

        while (true)
        {
            var span = _buffer.AsSpan(_offset, _length - _offset);
            var index = span.IndexOf(ControlProtocol.MessageTerminator);

            if (index < 0)
            {
                message = default;
                return false;
            }

            if (index > 0)
            {
                message = span[..index];
                _offset += index + 1;
                return true;
            }

            _offset += 1;
        }
    }

    /// <summary>
    /// Discards every buffered byte.
    /// </summary>
    public void Clear()
    {
        _length = 0;
        _offset = 0;
    }

    private void Compact()
    {
        if (_offset == 0)
        {
            return;
        }

        var remaining = _length - _offset;

        if (remaining > 0)
        {
            Buffer.BlockCopy(_buffer, _offset, _buffer, 0, remaining);
        }

        _length = remaining;
        _offset = 0;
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
