using Photonicat.OpenWrt.Pmu.Transport;
using System;
using System.Collections.Generic;
using System.IO;

namespace Photonicat.OpenWrt.Pmu.Transport.Tests;

/// <summary>
/// In-memory serial port used by the link tests.
/// </summary>
public sealed class FakeSerialPort : ISerialPort
{
    private readonly Queue<byte[]> _inbound = new();

    /// <summary>Gets the bytes the link wrote to the port.</summary>
    public List<byte> Written { get; } = [];

    /// <summary>Gets or sets a value indicating whether <see cref="Open"/> succeeds.</summary>
    public bool OpenSucceeds { get; set; } = true;

    /// <summary>Gets or sets the largest number of bytes a single write accepts.</summary>
    public int MaximumWriteChunk { get; set; } = int.MaxValue;

    /// <summary>Gets or sets a value that overrides the result of <see cref="Read"/>; zero keeps the default behaviour.</summary>
    public int ReadResultOverride { get; set; }

    /// <summary>Gets or sets a value that overrides the result of <see cref="Write"/>; zero keeps the default behaviour.</summary>
    public int WriteResultOverride { get; set; }

    /// <inheritdoc />
    public bool IsOpen { get; private set; }

    /// <inheritdoc />
    public int Descriptor => IsOpen ? 3 : -1;

    /// <summary>
    /// Queues bytes that the next <see cref="Read"/> call returns.
    /// </summary>
    /// <param name="data">Bytes to queue.</param>
    public void QueueInbound(ReadOnlySpan<byte> data)
    {
        _inbound.Enqueue(data.ToArray());
    }

    /// <inheritdoc />
    public void Open(string devicePath, int baudRate)
    {
        if (!OpenSucceeds)
        {
            throw new IOException("open failed");
        }

        IsOpen = true;
    }

    /// <inheritdoc />
    public void Close()
    {
        IsOpen = false;
    }

    /// <inheritdoc />
    public int Read(Span<byte> buffer)
    {
        if (ReadResultOverride != 0)
        {
            return ReadResultOverride;
        }

        if (_inbound.Count == 0)
        {
            return 0;
        }

        var chunk = _inbound.Dequeue();
        var count = Math.Min(chunk.Length, buffer.Length);
        chunk.AsSpan(0, count).CopyTo(buffer);
        return count;
    }

    /// <inheritdoc />
    public int Write(ReadOnlySpan<byte> buffer)
    {
        if (WriteResultOverride != 0)
        {
            return WriteResultOverride;
        }

        var count = Math.Min(buffer.Length, MaximumWriteChunk);

        for (var index = 0; index < count; index++)
        {
            Written.Add(buffer[index]);
        }

        return count;
    }

    /// <inheritdoc />
    public int Poll(int timeoutMilliseconds, bool waitForWritable)
    {
        return 0;
    }

    /// <inheritdoc />
    public void Dispose()
    {
        Close();
    }
}
