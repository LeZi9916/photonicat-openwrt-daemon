using Photonicat.OpenWrt.Pmu.Protocol;
using System;
using Xunit;

namespace Photonicat.OpenWrt.Pmu.Protocol.Tests;

/// <summary>
/// Tests for <see cref="ScheduleRecord"/> and <see cref="ScheduleStartupPayload"/>.
/// </summary>
public sealed class ScheduleRecordTests
{
    [Fact]
    public void TryEncode_WritesBaselineLayout()
    {
        var record = new ScheduleRecord(2026, 12, 24, 13, 45, 0x41, 0x3F);
        Span<byte> buffer = stackalloc byte[ScheduleRecord.EncodedLength];

        Assert.True(record.TryEncode(buffer, out var written));

        ReadOnlySpan<byte> expected = [0xEA, 0x07, 12, 24, 13, 45, 0x41, 0x3F];
        Assert.Equal(ScheduleRecord.EncodedLength, written);
        Assert.True(expected.SequenceEqual(buffer));
    }

    [Fact]
    public void TryEncode_DestinationTooSmall_ReturnsFalse()
    {
        var record = new ScheduleRecord(2026, 12, 24, 13, 45, 0, 0);
        Span<byte> buffer = stackalloc byte[ScheduleRecord.EncodedLength - 1];

        Assert.False(record.TryEncode(buffer, out var written));
        Assert.Equal(0, written);
    }

    [Fact]
    public void TryDecode_RoundTripsRecord()
    {
        var record = new ScheduleRecord(2000, 1, 2, 3, 4, 0x7F, 0x10);
        Span<byte> buffer = stackalloc byte[ScheduleRecord.EncodedLength];
        Assert.True(record.TryEncode(buffer, out _));

        Assert.True(ScheduleRecord.TryDecode(buffer, out var decoded));
        Assert.Equal(record.Year, decoded.Year);
        Assert.Equal(record.Month, decoded.Month);
        Assert.Equal(record.Day, decoded.Day);
        Assert.Equal(record.Hour, decoded.Hour);
        Assert.Equal(record.Minute, decoded.Minute);
        Assert.Equal(record.DayOfWeekBits, decoded.DayOfWeekBits);
        Assert.Equal(record.EnableBits, decoded.EnableBits);
    }

    [Fact]
    public void TryDecode_TruncatedBuffer_ReturnsFalse()
    {
        ReadOnlySpan<byte> buffer = [0x00, 0x00, 0x00];

        Assert.False(ScheduleRecord.TryDecode(buffer, out _));
    }

    [Fact]
    public void Encode_NoRecords_ReturnsZeroToClearTheSchedule()
    {
        var destination = new byte[ScheduleStartupPayload.MaximumLength];

        Assert.Equal(0, ScheduleStartupPayload.Encode(destination, ReadOnlySpan<ScheduleRecord>.Empty));
    }

    [Fact]
    public void Encode_MoreRecordsThanThePmuAccepts_StopsAtTheLimit()
    {
        var records = new ScheduleRecord[ScheduleStartupPayload.MaximumRecords + 2];
        Array.Fill(records, new ScheduleRecord(2026, 1, 1, 0, 0, 0, 0x10));
        var destination = new byte[ScheduleStartupPayload.MaximumLength];

        var written = ScheduleStartupPayload.Encode(destination, records);

        Assert.Equal(ScheduleStartupPayload.MaximumLength, written);
    }

    [Fact]
    public void Encode_DestinationTooSmall_Throws()
    {
        var destination = new byte[ScheduleStartupPayload.MaximumLength - 1];

        Assert.Throws<ArgumentException>(() => ScheduleStartupPayload.Encode(destination, ReadOnlySpan<ScheduleRecord>.Empty));
    }
}
