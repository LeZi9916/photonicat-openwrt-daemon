using Photonicat.OpenWrt.Pmu.Protocol;
using System;
using Xunit;

namespace Photonicat.OpenWrt.Pmu.Protocol.Tests;

/// <summary>
/// Tests for <see cref="PmuFrame"/>.
/// </summary>
public sealed class PmuFrameTests
{
    [Fact]
    public void TryEncode_HeartbeatWithoutAck_MatchesBaselineVector()
    {
        Span<byte> buffer = stackalloc byte[32];

        Assert.True(PmuFrame.TryEncode(buffer, PmuCommand.Heartbeat, ReadOnlySpan<byte>.Empty, 0, false, out var written));

        ReadOnlySpan<byte> expected =
        [
            0xA5, 0x01, 0x81, 0x00, 0x00, 0x03, 0x00, 0x01, 0x00, 0x00, 0xDB, 0x0C, 0x5A,
        ];

        Assert.Equal(expected.Length, written);
        Assert.True(expected.SequenceEqual(buffer[..written]));
    }

    [Fact]
    public void TryEncode_WithPayload_RoundTripsThroughTryDecode()
    {
        ReadOnlySpan<byte> payload = [0x11, 0x22, 0x33];
        Span<byte> buffer = stackalloc byte[64];

        Assert.True(PmuFrame.TryEncode(buffer, PmuCommand.ChargerOnAutoStart, payload, 0x1234, true, out var written));

        var result = PmuFrame.TryDecode(buffer[..written], out var frame, out var consumed);

        Assert.Equal(PmuFrameDecodeResult.Success, result);
        Assert.Equal(written, consumed);
        Assert.Equal(PmuProtocolConstants.HostSource, frame.Source);
        Assert.Equal(PmuProtocolConstants.PmuDestination, frame.Destination);
        Assert.Equal(0x1234, frame.FrameNumber);
        Assert.Equal(PmuCommand.ChargerOnAutoStart, frame.Command);
        Assert.True(frame.NeedsAck);
        Assert.True(payload.SequenceEqual(frame.Payload.Span));
    }

    [Fact]
    public void TryEncode_DestinationTooSmall_ReturnsFalse()
    {
        Span<byte> buffer = stackalloc byte[12];

        Assert.False(PmuFrame.TryEncode(buffer, PmuCommand.Heartbeat, ReadOnlySpan<byte>.Empty, 0, false, out var written));
        Assert.Equal(0, written);
    }

    [Fact]
    public void TryEncode_PayloadTooLarge_ReturnsFalse()
    {
        var payload = new byte[PmuProtocolConstants.MaximumPayloadLength + 1];
        var buffer = new byte[payload.Length + 32];

        Assert.False(PmuFrame.TryEncode(buffer, PmuCommand.VoltageThresholdSet, payload, 0, false, out _));
    }

    [Fact]
    public void TryDecode_EmptyBuffer_ReturnsInvalidStart()
    {
        Assert.Equal(PmuFrameDecodeResult.InvalidStart, PmuFrame.TryDecode(ReadOnlySpan<byte>.Empty, out _, out _));
    }

    [Fact]
    public void TryDecode_GarbagePrefix_ReturnsInvalidStart()
    {
        ReadOnlySpan<byte> buffer = [0x00, 0x01, 0x02];

        Assert.Equal(PmuFrameDecodeResult.InvalidStart, PmuFrame.TryDecode(buffer, out _, out _));
    }

    [Fact]
    public void TryDecode_TruncatedHeader_ReturnsNeedMoreData()
    {
        ReadOnlySpan<byte> buffer = [0xA5, 0x01, 0x81, 0x00, 0x00];

        Assert.Equal(PmuFrameDecodeResult.NeedMoreData, PmuFrame.TryDecode(buffer, out _, out _));
    }

    [Fact]
    public void TryDecode_TruncatedPayload_ReturnsNeedMoreData()
    {
        var buffer = new byte[32];
        Assert.True(PmuFrame.TryEncode(buffer, PmuCommand.Heartbeat, ReadOnlySpan<byte>.Empty, 0, false, out var written));

        Assert.Equal(PmuFrameDecodeResult.NeedMoreData, PmuFrame.TryDecode(buffer.AsSpan(0, written - 1), out _, out _));
    }

    [Fact]
    public void TryDecode_LengthFieldOutOfRange_ReturnsInvalidLength()
    {
        var buffer = new byte[32];
        Assert.True(PmuFrame.TryEncode(buffer, PmuCommand.Heartbeat, ReadOnlySpan<byte>.Empty, 0, false, out _));
        buffer[5] = 0x02;

        Assert.Equal(PmuFrameDecodeResult.InvalidLength, PmuFrame.TryDecode(buffer, out _, out _));
    }

    [Fact]
    public void TryDecode_MissingTail_ReturnsInvalidTail()
    {
        var buffer = new byte[32];
        Assert.True(PmuFrame.TryEncode(buffer, PmuCommand.Heartbeat, ReadOnlySpan<byte>.Empty, 0, false, out _));
        buffer[12] = 0x00;

        Assert.Equal(PmuFrameDecodeResult.InvalidTail, PmuFrame.TryDecode(buffer, out _, out _));
    }

    [Fact]
    public void TryDecode_ChecksumMismatch_ReturnsInvalidChecksumAndFrameLength()
    {
        var buffer = new byte[32];
        Assert.True(PmuFrame.TryEncode(buffer, PmuCommand.Heartbeat, ReadOnlySpan<byte>.Empty, 0, false, out var written));
        buffer[10] ^= 0xFF;

        var result = PmuFrame.TryDecode(buffer, out _, out var consumed);

        Assert.Equal(PmuFrameDecodeResult.InvalidChecksum, result);
        Assert.Equal(written, consumed);
    }

    [Fact]
    public void TryDecode_CopiesPayloadOutOfTheReceiveBuffer()
    {
        var buffer = new byte[32];
        ReadOnlySpan<byte> payload = [0xAA];
        Assert.True(PmuFrame.TryEncode(buffer, PmuCommand.ChargerOnAutoStart, payload, 1, false, out var written));

        Assert.Equal(PmuFrameDecodeResult.Success, PmuFrame.TryDecode(buffer.AsSpan(0, written), out var frame, out _));
        buffer[9] = 0x00;

        Assert.Equal(0xAA, frame.Payload.Span[0]);
    }
}
