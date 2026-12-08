using Photonicat.OpenWrt.Config;
using System;
using System.IO;
using Xunit;

namespace Photonicat.OpenWrt.CpuScheduler.Tests;

/// <summary>
/// Tests for <see cref="CpuSchedulerConfig"/>.
/// </summary>
public sealed class CpuSchedulerConfigTests
{
    [Fact]
    public void FromKeyFile_MissingKeys_KeepsTheDefaults()
    {
        var config = CpuSchedulerConfig.FromKeyFile(KeyFile.Parse("[Scheduler]\n"));

        Assert.Empty(config.Warnings);
        Assert.False(config.Options.Enabled);
        Assert.Equal(100, config.Options.SampleIntervalMs);
        Assert.Equal(500, config.Options.CoreUpHoldMs);
        Assert.Equal(15000, config.Options.CoreDownHoldMs);
        Assert.Equal("55:1992000;62:1416000;68:1104000;72:816000;76:600000;80:408000", config.Options.ThermalCurve);
        Assert.Equal(KernelThermalMode.Raise, config.Options.KernelThermal);
    }

    [Fact]
    public void FromKeyFile_ReadsEveryKey()
    {
        var text = """
            [Scheduler]
            Enable=1
            MinFreqKHz=600000
            MaxFreqKHz=1608000
            MinOnlineCores=2
            MaxOnlineCores=3
            AllowCpu0Offline=1
            SampleIntervalMs=200
            TargetUtilization=80
            IdleUtilization=15
            DownHoldMs=1500
            CoreUpHoldMs=800
            CoreDownHoldMs=20000
            CoreCooldownMs=2500
            PredictionHorizonMs=300
            EwmaAlpha=0.4
            TrendBeta=0.3
            SpikeThreshold=30
            SkipInefficientFrequencies=0
            VoltageTableMicrovolts=408000000:900000
            OnBatteryMaxFreqKHz=1104000

            [Thermal]
            Enabled=0
            Zones=cpu-thermal
            IntervalMs=500
            Curve=60:1416000;70:816000
            CoreCurve=80:2
            HysteresisCelsius=4
            EmergencyCelsius=85
            KernelThermal=Keep
            KernelPassiveTripCelsius=88
            """;

        var config = CpuSchedulerConfig.FromKeyFile(KeyFile.Parse(text), "/etc/pcat-manager-cpu.conf");

        Assert.Empty(config.Warnings);
        Assert.True(config.Options.Enabled);
        Assert.Equal(600000, config.Options.MinFrequencyKHz);
        Assert.Equal(1608000, config.Options.MaxFrequencyKHz);
        Assert.Equal(2, config.Options.MinOnlineCores);
        Assert.Equal(3, config.Options.MaxOnlineCores);
        Assert.True(config.Options.AllowCpu0Offline);
        Assert.Equal(200, config.Options.SampleIntervalMs);
        Assert.Equal(80, config.Options.TargetUtilization);
        Assert.Equal(15, config.Options.IdleUtilization);
        Assert.Equal(1500, config.Options.DownHoldMs);
        Assert.Equal(800, config.Options.CoreUpHoldMs);
        Assert.Equal(20000, config.Options.CoreDownHoldMs);
        Assert.Equal(2500, config.Options.CoreCooldownMs);
        Assert.Equal(300, config.Options.PredictionHorizonMs);
        Assert.Equal(0.4, config.Options.EwmaAlpha);
        Assert.Equal(0.3, config.Options.TrendBeta);
        Assert.Equal(30, config.Options.SpikeThreshold);
        Assert.False(config.Options.SkipInefficientFrequencies);
        Assert.Equal("408000000:900000", config.Options.VoltageTableMicrovolts);
        Assert.Equal(1104000, config.Options.OnBatteryMaxFrequencyKHz);
        Assert.False(config.Options.ThermalEnabled);
        Assert.Equal("cpu-thermal", config.Options.ThermalZones);
        Assert.Equal(500, config.Options.ThermalIntervalMs);
        Assert.Equal("60:1416000;70:816000", config.Options.ThermalCurve);
        Assert.Equal("80:2", config.Options.ThermalCoreCurve);
        Assert.Equal(4, config.Options.ThermalHysteresisCelsius);
        Assert.Equal(85, config.Options.ThermalEmergencyCelsius);
        Assert.Equal(KernelThermalMode.Keep, config.Options.KernelThermal);
        Assert.Equal(88, config.Options.KernelPassiveTripCelsius);
    }

    [Fact]
    public void FromKeyFile_InvalidValues_FallBackAndWarn()
    {
        var text = """
            [Scheduler]
            SampleIntervalMs=fast
            CoreUpHoldMs=fast
            CoreDownHoldMs=2147483648
            EwmaAlpha=slow
            SkipInefficientFrequencies=maybe

            [Thermal]
            KernelThermal=user_space
            """;

        var config = CpuSchedulerConfig.FromKeyFile(KeyFile.Parse(text), "/etc/pcat-manager-cpu.conf");

        Assert.Equal(6, config.Warnings.Count);
        Assert.Equal(100, config.Options.SampleIntervalMs);
        Assert.Equal(500, config.Options.CoreUpHoldMs);
        Assert.Equal(15000, config.Options.CoreDownHoldMs);
        Assert.Equal(0.5, config.Options.EwmaAlpha);
        Assert.True(config.Options.SkipInefficientFrequencies);
        Assert.Equal(KernelThermalMode.Raise, config.Options.KernelThermal);
        Assert.Contains(config.Warnings, warning => warning.Contains("SampleIntervalMs", StringComparison.Ordinal));
        Assert.Contains(config.Warnings, warning => warning.Contains("CoreUpHoldMs", StringComparison.Ordinal));
        Assert.Contains(config.Warnings, warning => warning.Contains("CoreDownHoldMs", StringComparison.Ordinal));
        Assert.Contains(config.Warnings, warning => warning.Contains("/etc/pcat-manager-cpu.conf", StringComparison.Ordinal));
    }

    [Fact]
    public void ToKeyFile_RoundTripsTheOptions()
    {
        var options = new CpuSchedulerOptions
        {
            Enabled = true,
            MinFrequencyKHz = 600000,
            MaxFrequencyKHz = 1608000,
            MinOnlineCores = 2,
            MaxOnlineCores = 3,
            AllowCpu0Offline = true,
            CoreUpHoldMs = 0,
            CoreDownHoldMs = 60000,
            EwmaAlpha = 0.4,
            TrendBeta = 0.3,
            ThermalCurve = "60:1416000;70:816000",
            ThermalCoreCurve = "80:2",
            KernelThermal = KernelThermalMode.Keep,
        };

        var config = CpuSchedulerConfig.FromKeyFile(CpuSchedulerConfig.ToKeyFile(options));

        Assert.Empty(config.Warnings);
        Assert.Equal(options, config.Options);
    }

    [Fact]
    public void TrySave_WritesTheFileAndLoadReadsItBack()
    {
        var path = Path.Combine(AppContext.BaseDirectory, $"pcat-cpu-{Guid.NewGuid():N}.conf");

        try
        {
            var options = new CpuSchedulerOptions { Enabled = true, MaxFrequencyKHz = 1416000 };

            Assert.True(CpuSchedulerConfig.TrySave(path, options, out var error));
            Assert.Null(error);

            var config = CpuSchedulerConfig.Load(path);

            Assert.Empty(config.Warnings);
            Assert.True(config.Options.Enabled);
            Assert.Equal(1416000, config.Options.MaxFrequencyKHz);
            Assert.False(File.Exists(path + ".tmp"));
        }
        finally
        {
            File.Delete(path);
        }
    }

    [Fact]
    public void Load_MissingFile_ReturnsTheDefaultsWithAWarning()
    {
        var path = Path.Combine(AppContext.BaseDirectory, $"pcat-cpu-missing-{Guid.NewGuid():N}.conf");

        var config = CpuSchedulerConfig.Load(path);

        Assert.Single(config.Warnings);
        Assert.False(config.Options.Enabled);
    }
}
