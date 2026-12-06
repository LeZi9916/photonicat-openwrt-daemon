using Photonicat.OpenWrt.Config;
using System;
using System.IO;
using Xunit;

namespace Photonicat.OpenWrt.Config.Tests;

/// <summary>
/// Tests for <see cref="MainConfig"/>.
/// </summary>
public sealed class MainConfigTests
{
    private const string SampleText = """
        [Hardware]
        GPIOModemPowerChip=gpiochip4

        [PowerManager]
        SerialDevice=/dev/ttyS4
        SerialBaud=115200
        AutoShutdownVoltageGeneral=0
        AutoShutdownVoltageLTE=3500
        AutoShutdownVoltage5G=3600
        LEDHighVoltage=4100
        LEDMediumVoltage=0
        LEDLowVoltage=3700
        LEDWorkLowVoltage=3600
        StartupVoltage=3300
        ChargerLimitVoltage=5500
        ChargerFastVoltage=9000
        BatteryFullThreshold=4100
        BatteryChargeDetectionThreshold=4300
        ModemPowerClass=2
        BatteryDischargeTableNormal=4100;4040;3980;3920;3870;3820;3790;3770;3740;3680;3450
        BatteryDischargeTable5G=4050;3980;3930;3890;3850;3815;3780;3740;3700;3655;3610
        BatteryChargeTable=4100;4085;4067;4040;4003;3942;3880;3825;3780;3725;3600

        [Debug]
        OutputLog=1
        """;

    [Fact]
    public void FromKeyFile_ReadsEveryKey()
    {
        var config = MainConfig.FromKeyFile(KeyFile.Parse(SampleText));

        Assert.Equal("/dev/ttyS4", config.SerialDevice);
        Assert.Equal(115200, config.SerialBaud);
        Assert.Equal(0, config.AutoShutdownVoltageGeneral);
        Assert.Equal(3500, config.AutoShutdownVoltageLte);
        Assert.Equal(3600, config.AutoShutdownVoltage5G);
        Assert.Equal(4100, config.LedHighVoltage);
        Assert.Equal(0, config.LedMediumVoltage);
        Assert.Equal(3700, config.LedLowVoltage);
        Assert.Equal(3600, config.LedWorkLowVoltage);
        Assert.Equal(3300, config.StartupVoltage);
        Assert.Equal(5500, config.ChargerLimitVoltage);
        Assert.Equal(9000, config.ChargerFastVoltage);
        Assert.Equal(4100, config.BatteryFullThreshold);
        Assert.Equal(4300, config.BatteryChargeDetectionThreshold);
        Assert.Equal(4300, config.EffectiveChargeDetectionThreshold);
        Assert.Equal(2, config.ModemPowerClass);
        Assert.True(config.OutputLog);
        Assert.Equal(11, config.BatteryDischargeTableNormal?.Count);
        Assert.Equal(11, config.BatteryDischargeTable5G?.Count);
        Assert.Equal(11, config.BatteryChargeTable?.Count);
    }

    [Theory]
    [InlineData(2999, 0)]
    [InlineData(3000, 3000)]
    [InlineData(3699, 3699)]
    [InlineData(3700, 0)]
    [InlineData(0, 0)]
    [InlineData(-1, 0)]
    public void FromKeyFile_AutoShutdownVoltage_OnlyAcceptsTheBaselineRange(int value, int expected)
    {
        var config = MainConfig.FromKeyFile(KeyFile.Parse($"[PowerManager]\nAutoShutdownVoltageGeneral={value}\n"));

        Assert.Equal(expected, config.AutoShutdownVoltageGeneral);
    }

    [Theory]
    [InlineData(0, 0)]
    [InlineData(1, 1)]
    [InlineData(2, 2)]
    [InlineData(3, 0)]
    [InlineData(-1, 0)]
    public void FromKeyFile_ModemPowerClass_OnlyAcceptsZeroToTwo(int value, int expected)
    {
        var config = MainConfig.FromKeyFile(KeyFile.Parse($"[PowerManager]\nModemPowerClass={value}\n"));

        Assert.Equal(expected, config.ModemPowerClass);
    }

    [Fact]
    public void FromKeyFile_EmptyFile_UsesDefaults()
    {
        var config = MainConfig.FromKeyFile(KeyFile.Parse(string.Empty));

        Assert.Null(config.SerialDevice);
        Assert.Equal(0, config.SerialBaud);
        Assert.Equal(0, config.ModemPowerClass);
        Assert.False(config.OutputLog);
        Assert.Null(config.BatteryChargeTable);
        Assert.Equal(MainConfig.DefaultChargeDetectionThreshold, config.EffectiveChargeDetectionThreshold);
    }

    [Fact]
    public void FromKeyFile_InvalidTable_ReturnsNull()
    {
        var config = MainConfig.FromKeyFile(KeyFile.Parse("[PowerManager]\nBatteryChargeTable=4100;abc\n"));

        Assert.Null(config.BatteryChargeTable);
    }

    [Fact]
    public void Load_MissingFile_Throws()
    {
        var path = Path.Combine(AppContext.BaseDirectory, $"pcat-main-{Guid.NewGuid():N}.conf");

        Assert.Throws<FileNotFoundException>(() => MainConfig.Load(path));
    }

    [Fact]
    public void Load_ExistingFile_ReadsConfiguration()
    {
        var path = Path.Combine(AppContext.BaseDirectory, $"pcat-main-{Guid.NewGuid():N}.conf");

        try
        {
            File.WriteAllText(path, SampleText);

            var config = MainConfig.Load(path);

            Assert.Equal("/dev/ttyS4", config.SerialDevice);
            Assert.Equal(2, config.ModemPowerClass);
        }
        finally
        {
            File.Delete(path);
        }
    }

    [Fact]
    public void FromKeyFile_NullKeyFile_Throws()
    {
        Assert.Throws<ArgumentNullException>(() => MainConfig.FromKeyFile(null!));
    }
}
