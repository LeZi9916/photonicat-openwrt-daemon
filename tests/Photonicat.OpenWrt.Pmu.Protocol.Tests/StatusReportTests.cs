using Photonicat.OpenWrt.Pmu.Protocol;
using System;
using Xunit;

namespace Photonicat.OpenWrt.Pmu.Protocol.Tests;

/// <summary>
/// Tests for <see cref="StatusReport"/>.
/// </summary>
public sealed class StatusReportTests
{
    [Fact]
    public void TryParse_FullPayload_ReadsEveryField()
    {
        var payload = new byte[StatusReport.LengthWithExtendedFields];
        payload[0] = 0x68;
        payload[1] = 0x10;
        payload[2] = 0x88;
        payload[3] = 0x13;
        payload[4] = 0x34;
        payload[5] = 0x12;
        payload[6] = 0x78;
        payload[7] = 0x56;
        payload[8] = 0xE6;
        payload[9] = 0x07;
        payload[10] = 12;
        payload[11] = 24;
        payload[12] = 13;
        payload[13] = 45;
        payload[14] = 59;
        payload[15] = 0x00;
        payload[16] = 0x02;
        payload[17] = 75;

        Assert.True(StatusReport.TryParse(payload, out var report));

        Assert.Equal(4200, report.BatteryVoltageMillivolts);
        Assert.Equal(5000, report.ChargerVoltageMillivolts);
        Assert.Equal(0x1234, report.GpioInput);
        Assert.Equal(0x5678, report.GpioOutput);
        Assert.Equal(2022, report.Year);
        Assert.Equal(12, report.Month);
        Assert.Equal(24, report.Day);
        Assert.Equal(13, report.Hour);
        Assert.Equal(45, report.Minute);
        Assert.Equal(59, report.Second);
        Assert.True(report.HasExtendedFields);
        Assert.Equal(0x02, report.RtcStatus);
        Assert.Equal(75, report.BoardTemperatureRaw);
        Assert.Equal(35, report.BoardTemperatureCelsius);
    }

    [Fact]
    public void TryParse_ShortPayload_OmitsExtendedFields()
    {
        var payload = new byte[StatusReport.MinimumLength];

        Assert.True(StatusReport.TryParse(payload, out var report));
        Assert.False(report.HasExtendedFields);
        Assert.Equal(0, report.RtcStatus);
        Assert.Equal(-StatusReport.TemperatureOffset, report.BoardTemperatureCelsius);
    }

    [Theory]
    [InlineData(0)]
    [InlineData(15)]
    public void TryParse_PayloadTooShort_ReturnsFalse(int length)
    {
        var payload = new byte[length];

        Assert.False(StatusReport.TryParse(payload, out _));
    }

    [Fact]
    public void TryParse_TemperatureBelowOffset_ReturnsNegativeCelsius()
    {
        var payload = new byte[StatusReport.LengthWithExtendedFields];
        payload[17] = 10;

        Assert.True(StatusReport.TryParse(payload, out var report));
        Assert.Equal(-30, report.BoardTemperatureCelsius);
    }
}
