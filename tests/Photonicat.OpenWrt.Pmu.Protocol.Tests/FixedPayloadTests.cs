using Photonicat.OpenWrt.Pmu.Protocol;
using System;
using Xunit;

namespace Photonicat.OpenWrt.Pmu.Protocol.Tests;

/// <summary>
/// Tests for the small fixed-size payloads of the PMU protocol.
/// </summary>
public sealed class FixedPayloadTests
{
    [Fact]
    public void WatchdogTimeouts_TryEncode_WritesTwoFixedBytesAndTheInterval()
    {
        Span<byte> buffer = stackalloc byte[WatchdogTimeouts.EncodedLength];

        Assert.True(WatchdogTimeouts.TryEncode(buffer, 5, out var written));

        Assert.Equal(WatchdogTimeouts.EncodedLength, written);
        Assert.Equal(60, buffer[0]);
        Assert.Equal(60, buffer[1]);
        Assert.Equal(5, buffer[2]);
    }

    [Fact]
    public void WatchdogTimeouts_TryEncode_ZeroDisablesTheWatchdog()
    {
        Span<byte> buffer = stackalloc byte[WatchdogTimeouts.EncodedLength];

        Assert.True(WatchdogTimeouts.TryEncode(buffer, 0, out _));
        Assert.Equal(0, buffer[2]);
    }

    [Fact]
    public void WatchdogTimeouts_TryEncode_DestinationTooSmall_ReturnsFalse()
    {
        Span<byte> buffer = stackalloc byte[WatchdogTimeouts.EncodedLength - 1];

        Assert.False(WatchdogTimeouts.TryEncode(buffer, 5, out _));
    }

    [Fact]
    public void NetStatusLedPattern_TryEncode_WritesThreeLittleEndianValues()
    {
        var pattern = new NetStatusLedPattern(50, 50, 0);
        Span<byte> buffer = stackalloc byte[NetStatusLedPattern.EncodedLength];

        Assert.True(pattern.TryEncode(buffer, out var written));

        Assert.Equal(NetStatusLedPattern.EncodedLength, written);
        Assert.Equal(50, buffer[0]);
        Assert.Equal(0, buffer[1]);
        Assert.Equal(50, buffer[2]);
        Assert.Equal(0, buffer[3]);
        Assert.Equal(0, buffer[4]);
        Assert.Equal(0, buffer[5]);
    }

    [Fact]
    public void NetStatusLedPattern_TryEncode_DestinationTooSmall_ReturnsFalse()
    {
        var pattern = default(NetStatusLedPattern);
        Span<byte> buffer = stackalloc byte[NetStatusLedPattern.EncodedLength - 1];

        Assert.False(pattern.TryEncode(buffer, out _));
    }

    [Fact]
    public void DateTimeSyncPayload_TryEncode_WritesUtcFields()
    {
        var timestamp = new DateTimeOffset(2026, 12, 24, 13, 45, 59, TimeSpan.FromHours(8));
        Span<byte> buffer = stackalloc byte[DateTimeSyncPayload.EncodedLength];

        Assert.True(DateTimeSyncPayload.TryEncode(buffer, timestamp, out var written));

        Assert.Equal(DateTimeSyncPayload.EncodedLength, written);
        Assert.Equal(0xEA, buffer[0]);
        Assert.Equal(0x07, buffer[1]);
        Assert.Equal(12, buffer[2]);
        Assert.Equal(24, buffer[3]);
        Assert.Equal(5, buffer[4]);
        Assert.Equal(45, buffer[5]);
        Assert.Equal(59, buffer[6]);
    }

    [Fact]
    public void DateTimeSyncPayload_TryEncode_DestinationTooSmall_ReturnsFalse()
    {
        Span<byte> buffer = stackalloc byte[DateTimeSyncPayload.EncodedLength - 1];

        Assert.False(DateTimeSyncPayload.TryEncode(buffer, DateTimeOffset.UnixEpoch, out _));
    }

    [Fact]
    public void PmuTextPayload_TryDecodeText_RequiresFourteenBytes()
    {
        var payload = new byte[13];

        Assert.False(PmuTextPayload.TryDecodeText(payload, out _));
    }

    [Fact]
    public void PmuTextPayload_TryDecodeText_StopsAtTheFirstNulByte()
    {
        var payload = new byte[20];
        "RA2E1260715004"u8.CopyTo(payload);

        Assert.True(PmuTextPayload.TryDecodeText(payload, out var value));
        Assert.Equal("RA2E1260715004", value);
    }
}
