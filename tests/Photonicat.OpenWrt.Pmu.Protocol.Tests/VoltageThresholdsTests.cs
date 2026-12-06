using Photonicat.OpenWrt.Pmu.Protocol;
using System;
using Xunit;

namespace Photonicat.OpenWrt.Pmu.Protocol.Tests;

/// <summary>
/// Tests for <see cref="VoltageThresholds"/>.
/// </summary>
public sealed class VoltageThresholdsTests
{
    [Fact]
    public void TryEncode_WritesNineLittleEndianValues()
    {
        var thresholds = new VoltageThresholds(1, 2, 3, 4, 5, 3600, 7, 8, 4100);
        Span<byte> buffer = stackalloc byte[VoltageThresholds.EncodedLength];

        Assert.True(thresholds.TryEncode(buffer, out var written));
        Assert.Equal(VoltageThresholds.EncodedLength, written);
        Assert.Equal(1, buffer[0]);
        Assert.Equal(0, buffer[1]);
        Assert.Equal(3600 & 0xFF, buffer[10]);
        Assert.Equal(3600 >> 8, buffer[11]);
        Assert.Equal(4100 & 0xFF, buffer[16]);
        Assert.Equal(4100 >> 8, buffer[17]);
    }

    [Fact]
    public void TryDecode_RoundTripsThresholds()
    {
        var thresholds = new VoltageThresholds(10, 20, 30, 40, 50, 60, 70, 80, 90);
        Span<byte> buffer = stackalloc byte[VoltageThresholds.EncodedLength];
        Assert.True(thresholds.TryEncode(buffer, out _));

        Assert.True(VoltageThresholds.TryDecode(buffer, out var decoded));
        Assert.Equal(10, decoded.LedHighVoltage);
        Assert.Equal(20, decoded.LedMediumVoltage);
        Assert.Equal(30, decoded.LedLowVoltage);
        Assert.Equal(40, decoded.StartupVoltage);
        Assert.Equal(50, decoded.ChargerLimitVoltage);
        Assert.Equal(60, decoded.ShutdownVoltage);
        Assert.Equal(70, decoded.LedWorkLowVoltage);
        Assert.Equal(80, decoded.ChargerFastVoltage);
        Assert.Equal(90, decoded.BatteryFullThreshold);
    }

    [Fact]
    public void TryEncode_DestinationTooSmall_ReturnsFalse()
    {
        var thresholds = default(VoltageThresholds);
        Span<byte> buffer = stackalloc byte[VoltageThresholds.EncodedLength - 1];

        Assert.False(thresholds.TryEncode(buffer, out var written));
        Assert.Equal(0, written);
    }

    [Fact]
    public void TryDecode_TruncatedBuffer_ReturnsFalse()
    {
        var buffer = new byte[VoltageThresholds.EncodedLength - 1];

        Assert.False(VoltageThresholds.TryDecode(buffer, out _));
    }
}
