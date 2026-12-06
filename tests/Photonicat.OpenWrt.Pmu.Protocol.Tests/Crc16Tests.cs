using Photonicat.OpenWrt.Pmu.Protocol;
using System;
using Xunit;

namespace Photonicat.OpenWrt.Pmu.Protocol.Tests;

/// <summary>
/// Tests for <see cref="Crc16"/>.
/// </summary>
public sealed class Crc16Tests
{
    [Fact]
    public void Compute_AsciiCheckValue_ReturnsModbusCheckValue()
    {
        var data = "123456789"u8;

        Assert.Equal(0x4B37, Crc16.Compute(data));
    }

    [Fact]
    public void Compute_EmptyInput_ReturnsInitialValue()
    {
        Assert.Equal(Crc16.InitialValue, Crc16.Compute(ReadOnlySpan<byte>.Empty));
    }

    [Fact]
    public void Compute_HeartbeatHeader_ReturnsBaselineVector()
    {
        ReadOnlySpan<byte> header = [0x01, 0x81, 0x00, 0x00, 0x03, 0x00, 0x01, 0x00, 0x00];

        Assert.Equal(0x0CDB, Crc16.Compute(header));
    }
}
