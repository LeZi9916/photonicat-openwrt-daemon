using Photonicat.OpenWrt.Pmu.Protocol;
using System;
using Xunit;

namespace Photonicat.OpenWrt.Pmu.Protocol.Tests;

/// <summary>
/// Tests for <see cref="BatteryGauge"/>.
/// </summary>
public sealed class BatteryGaugeTests
{
    [Fact]
    public void Update_VoltageAboveTableHead_ReturnsFullPercentage()
    {
        var gauge = CreateGauge();

        Assert.Equal(100.0, gauge.Update(4300, onBattery: true, modemPowerClass: 0));
        Assert.Equal(BatteryGauge.MaximumScaledPercentage, gauge.ScaledPercentage);
    }

    [Fact]
    public void Update_VoltageAtTableHead_ReturnsFullPercentage()
    {
        var gauge = CreateGauge();

        Assert.Equal(100.0, gauge.Update(4200, onBattery: true, modemPowerClass: 0));
    }

    [Fact]
    public void Update_VoltageAtSecondEntry_ReturnsNinetyPercent()
    {
        var gauge = CreateGauge();

        Assert.Equal(90.0, gauge.Update(4060, onBattery: true, modemPowerClass: 0));
    }

    [Fact]
    public void Update_VoltageInsideSegment_InterpolatesLinearly()
    {
        var gauge = CreateGauge();

        Assert.Equal(82.5, gauge.Update(4000, onBattery: true, modemPowerClass: 0), 3);
    }

    [Fact]
    public void Update_VoltageAtTableTail_ReturnsZero()
    {
        var gauge = CreateGauge();

        Assert.Equal(0.0, gauge.Update(3450, onBattery: true, modemPowerClass: 0));
    }

    [Fact]
    public void Update_VoltageBelowTableTail_ReturnsZero()
    {
        var gauge = CreateGauge();

        Assert.Equal(0.0, gauge.Update(3000, onBattery: true, modemPowerClass: 0));
    }

    [Fact]
    public void Update_WhileOnBattery_NeverIncreasesTheScaledPercentage()
    {
        var gauge = CreateGauge();

        gauge.Update(4000, onBattery: true, modemPowerClass: 0);
        var first = gauge.ScaledPercentage;

        gauge.Update(4100, onBattery: true, modemPowerClass: 0);

        Assert.Equal(first, gauge.ScaledPercentage);
        Assert.True(gauge.Percentage > 82.5);
    }

    [Fact]
    public void Update_WhileCharging_ReleasesTheMonotonicClamp()
    {
        var gauge = CreateGauge();
        gauge.Update(4000, onBattery: true, modemPowerClass: 0);

        gauge.Update(4200, onBattery: false, modemPowerClass: 0);

        Assert.Equal(BatteryGauge.MaximumScaledPercentage, gauge.ScaledPercentage);
    }

    [Fact]
    public void Update_FiveGModemClass_UsesTheFiveGDischargeCurve()
    {
        var gauge = CreateGauge();

        var normal = gauge.Update(3640, onBattery: true, modemPowerClass: 0);
        gauge.Reset();
        var fiveG = gauge.Update(3640, onBattery: true, modemPowerClass: 2);

        Assert.Equal(8.2609, normal, 3);
        Assert.Equal(5.0, fiveG, 3);
    }

    [Fact]
    public void Update_AveragesTheCollectedSamples()
    {
        var gauge = CreateGauge();
        gauge.Update(4200, onBattery: true, modemPowerClass: 0);
        gauge.Update(4000, onBattery: true, modemPowerClass: 0);

        Assert.Equal(4100, gauge.AverageVoltageMillivolts);
    }

    [Fact]
    public void Update_PowerSourceChange_DiscardsCollectedSamples()
    {
        var gauge = CreateGauge();
        gauge.Update(4200, onBattery: true, modemPowerClass: 0);

        gauge.Update(4000, onBattery: false, modemPowerClass: 0);

        Assert.Equal(4000, gauge.AverageVoltageMillivolts);
    }

    [Fact]
    public void Update_MoreSamplesThanTheWindow_KeepsTheMostRecentSamples()
    {
        var gauge = CreateGauge();

        for (var index = 0; index < BatteryGauge.SampleCount; index++)
        {
            gauge.Update(4200, onBattery: true, modemPowerClass: 0);
        }

        for (var index = 0; index < BatteryGauge.SampleCount; index++)
        {
            gauge.Update(4000, onBattery: true, modemPowerClass: 0);
        }

        Assert.Equal(4000, gauge.AverageVoltageMillivolts);
    }

    [Fact]
    public void Reset_ClearsSamplesAndClamp()
    {
        var gauge = CreateGauge();
        gauge.Update(4000, onBattery: true, modemPowerClass: 0);

        gauge.Reset();

        Assert.Equal(0, gauge.ScaledPercentage);
        Assert.Equal(0.0, gauge.Percentage);
        Assert.Equal(0, gauge.AverageVoltageMillivolts);
    }

    [Fact]
    public void Constructor_NullTable_Throws()
    {
        Assert.Throws<ArgumentNullException>(() => new BatteryGauge(null!, BatteryTable.DefaultDischarge, BatteryTable.DefaultDischarge5G));
    }

    private static BatteryGauge CreateGauge()
    {
        return new BatteryGauge(BatteryTable.DefaultCharge, BatteryTable.DefaultDischarge, BatteryTable.DefaultDischarge5G);
    }
}
