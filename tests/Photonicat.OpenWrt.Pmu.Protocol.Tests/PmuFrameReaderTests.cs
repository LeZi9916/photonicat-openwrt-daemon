using Photonicat.OpenWrt.Pmu.Protocol;
using System;
using System.Collections.Generic;
using Xunit;

namespace Photonicat.OpenWrt.Pmu.Protocol.Tests;

/// <summary>
/// Tests for <see cref="PmuFrameReader"/>.
/// </summary>
public sealed class PmuFrameReaderTests
{
    [Fact]
    public void TryRead_SingleFrame_ReturnsFrame()
    {
        var reader = new PmuFrameReader();
        reader.Append(Encode(PmuCommand.Heartbeat, frameNumber: 7));

        Assert.True(reader.TryRead(out var frame));
        Assert.Equal(PmuCommand.Heartbeat, frame.Command);
        Assert.Equal(7, frame.FrameNumber);
        Assert.Equal(0, reader.BufferedLength);
        Assert.False(reader.TryRead(out _));
    }

    [Fact]
    public void TryRead_GarbageBeforeFrame_DropsGarbage()
    {
        var reader = new PmuFrameReader();
        ReadOnlySpan<byte> garbage = [0x00, 0x11, 0x22];
        reader.Append(garbage);
        reader.Append(Encode(PmuCommand.Heartbeat, frameNumber: 1));

        Assert.True(reader.TryRead(out var frame));
        Assert.Equal(1, frame.FrameNumber);
        Assert.Equal(0, reader.BufferedLength);
    }

    [Fact]
    public void TryRead_TwoFramesInOneAppend_ReturnsBoth()
    {
        var reader = new PmuFrameReader();
        var first = Encode(PmuCommand.Heartbeat, frameNumber: 1);
        var second = Encode(PmuCommand.StatusReportAck, frameNumber: 2);
        var combined = new byte[first.Length + second.Length];
        first.CopyTo(combined, 0);
        second.CopyTo(combined, first.Length);

        reader.Append(combined);

        Assert.True(reader.TryRead(out var firstFrame));
        Assert.True(reader.TryRead(out var secondFrame));
        Assert.Equal(1, firstFrame.FrameNumber);
        Assert.Equal(2, secondFrame.FrameNumber);
        Assert.False(reader.TryRead(out _));
    }

    [Fact]
    public void TryRead_FrameSplitAcrossAppends_WaitsForRemainder()
    {
        var reader = new PmuFrameReader();
        var frame = Encode(PmuCommand.Heartbeat, frameNumber: 3);

        reader.Append(frame.AsSpan(0, 5));
        Assert.False(reader.TryRead(out _));
        Assert.Equal(5, reader.BufferedLength);

        reader.Append(frame.AsSpan(5));
        Assert.True(reader.TryRead(out var decoded));
        Assert.Equal(3, decoded.FrameNumber);
    }

    [Fact]
    public void TryRead_FrameWithBrokenTail_SkipsToNextFrame()
    {
        var reader = new PmuFrameReader();
        var broken = Encode(PmuCommand.Heartbeat, frameNumber: 1);
        broken[12] = 0x00;
        var good = Encode(PmuCommand.Heartbeat, frameNumber: 2);
        var combined = new byte[broken.Length + good.Length];
        broken.CopyTo(combined, 0);
        good.CopyTo(combined, broken.Length);

        reader.Append(combined);

        Assert.Contains((ushort)2, ReadFrameNumbers(reader));
    }

    [Fact]
    public void TryRead_FrameWithBrokenChecksum_SkipsWholeFrame()
    {
        var reader = new PmuFrameReader();
        var broken = Encode(PmuCommand.Heartbeat, frameNumber: 1);
        broken[10] ^= 0xFF;
        var good = Encode(PmuCommand.Heartbeat, frameNumber: 2);
        var combined = new byte[broken.Length + good.Length];
        broken.CopyTo(combined, 0);
        good.CopyTo(combined, broken.Length);

        reader.Append(combined);

        Assert.Contains((ushort)2, ReadFrameNumbers(reader));
    }

    [Fact]
    public void Append_BeyondTrimThreshold_KeepsTrailingBytes()
    {
        var reader = new PmuFrameReader();
        var data = new byte[PmuProtocolConstants.ReadBufferTrimThreshold + 16];
        data.AsSpan().Fill(0x00);

        reader.Append(data);

        Assert.Equal(PmuProtocolConstants.ReadBufferRetainedLength, reader.BufferedLength);
    }

    [Fact]
    public void Clear_DiscardsBufferedBytes()
    {
        var reader = new PmuFrameReader();
        reader.Append(Encode(PmuCommand.Heartbeat, frameNumber: 1));
        reader.Clear();

        Assert.Equal(0, reader.BufferedLength);
        Assert.False(reader.TryRead(out _));
    }

    private static List<ushort> ReadFrameNumbers(PmuFrameReader reader)
    {
        var numbers = new List<ushort>();

        for (var attempt = 0; attempt < 8 && reader.TryRead(out var frame); attempt++)
        {
            numbers.Add(frame.FrameNumber);
        }

        return numbers;
    }

    private static byte[] Encode(PmuCommand command, ushort frameNumber)
    {
        var buffer = new byte[PmuProtocolConstants.MinimumFrameLength];
        Assert.True(PmuFrame.TryEncode(buffer, command, ReadOnlySpan<byte>.Empty, frameNumber, false, out var written));
        return buffer.AsSpan(0, written).ToArray();
    }
}
