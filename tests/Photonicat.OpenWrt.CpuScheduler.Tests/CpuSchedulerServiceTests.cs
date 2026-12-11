using Microsoft.Extensions.Logging.Abstractions;
using Photonicat.OpenWrt.TestSupport;
using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using Xunit;

namespace Photonicat.OpenWrt.CpuScheduler.Tests;

/// <summary>
/// Tests for <see cref="CpuSchedulerService"/>.
/// </summary>
public sealed class CpuSchedulerServiceTests
{
    [Fact]
    public void TryEnable_SelectsTheUserspaceGovernorAndRaisesThePassiveTrips()
    {
        var fixture = new Fixture();

        Assert.True(fixture.Service.TryEnable(out var error));
        Assert.Null(error);
        Assert.True(fixture.Service.IsEnabled);
        Assert.Equal(["userspace"], fixture.Frequency.GovernorWrites);
        Assert.Contains(("cpu-thermal", 0, 90), fixture.Thermal.TripWrites);
        Assert.Contains(("cpu-thermal", 1, 90), fixture.Thermal.TripWrites);
        Assert.Contains(("gpu-thermal", 0, 90), fixture.Thermal.TripWrites);
        Assert.DoesNotContain(fixture.Thermal.TripWrites, write => write.Index == 2);
        Assert.True(File.Exists(fixture.StatePath));

        var status = fixture.Service.GetStatus();

        Assert.True(status.Enabled);
        Assert.Equal("userspace", status.Governor);
        Assert.True(status.KernelThermalRaised);
        Assert.Equal(1416000, status.SweetSpotFrequencyKHz);
        Assert.Equal([0, 1, 2, 3], status.OnlineCpus);
    }

    [Fact]
    public void TryEnable_WithoutTheUserspaceGovernor_Fails()
    {
        var fixture = new Fixture();
        fixture.Frequency.Capabilities = FakeCpuFrequencyControl.CreateCapabilities(["schedutil", "powersave"]);

        Assert.False(fixture.Service.TryEnable(out var error));
        Assert.Equal("the kernel does not offer the userspace governor", error);
        Assert.False(fixture.Service.IsEnabled);
        Assert.Empty(fixture.Frequency.GovernorWrites);
        Assert.False(File.Exists(fixture.StatePath));
    }

    [Fact]
    public void TryEnable_WhenTheGovernorCannotBeWritten_RestoresAndFails()
    {
        var fixture = new Fixture();
        fixture.Frequency.GovernorWritable = false;

        Assert.False(fixture.Service.TryEnable(out var error));
        Assert.Equal("the userspace governor could not be selected", error);
        Assert.False(fixture.Service.IsEnabled);
        Assert.False(File.Exists(fixture.StatePath));
    }

    [Fact]
    public void TryEnable_WhenATripCannotBeRaised_KeepsTheKernelThrottling()
    {
        var fixture = new Fixture();
        fixture.Thermal.FailingTripWrites.Add("cpu-thermal:0");

        Assert.True(fixture.Service.TryEnable(out _));
        Assert.False(fixture.Service.GetStatus().KernelThermalRaised);
        Assert.Contains(("cpu-thermal", 1, 90), fixture.Thermal.TripWrites);
    }

    [Fact]
    public void TryDisable_RestoresTheGovernorTheLimitsTheCoresAndTheTrips()
    {
        var fixture = new Fixture();

        Assert.True(fixture.Service.TryEnable(out _));
        Assert.True(fixture.Service.TryDisable(out var error));
        Assert.Null(error);

        Assert.Equal("schedutil", fixture.Frequency.Governor);
        Assert.Equal(408000, fixture.Frequency.MinimumFrequencyKHz);
        Assert.Equal(1992000, fixture.Frequency.MaximumFrequencyKHz);
        Assert.Equal([0, 1, 2, 3], fixture.Frequency.OnlineCpus);
        Assert.Contains(("cpu-thermal", 0, 70), fixture.Thermal.TripWrites);
        Assert.Contains(("cpu-thermal", 1, 75), fixture.Thermal.TripWrites);
        Assert.False(File.Exists(fixture.StatePath));
        Assert.False(fixture.Service.IsEnabled);
    }

    [Fact]
    public void TryDisable_WithoutAnEarlierEnable_DoesNothing()
    {
        var fixture = new Fixture();

        Assert.True(fixture.Service.TryDisable(out var error));
        Assert.Null(error);
        Assert.Empty(fixture.Frequency.GovernorWrites);
    }

    [Fact]
    public void Tick_HighLoad_EscalatesToTheMaximumFrequency()
    {
        var fixture = new Fixture();
        fixture.Service.TryEnable(out _);

        fixture.Sample(90, 10, iterations: 3);

        Assert.Equal(1992000, fixture.Frequency.SetSpeedWrites[^1]);
        Assert.Equal([0, 1, 2, 3], fixture.Frequency.OnlineCpus);
    }

    /// <summary>Corroborated queue pressure brings one additional core online without inflating reported work.</summary>
    [Theory]
    [InlineData(19, 11, 4, true)]
    [InlineData(18, 12, 4, false)]
    [InlineData(19, 11, 3, false)]
    public void Tick_SustainedQueueAtCapacity_RequiresNinetyFivePercentAndReportsMeasuredWork(
        int hotBusy, int otherBusy, int runnable, bool addsCore)
    {
        using var fixture = new Fixture(new CpuSchedulerOptions { MaxFrequencyKHz = 1416000 });
        fixture.Frequency.OnlineCpus.RemoveRange(2, 2);
        Assert.True(fixture.Service.TryEnable(out _));
        (long Busy, long Idle)[] load = [(hotBusy, 20 - hotBusy), (otherBusy, 20 - otherBusy)];

        for (var index = 0; index < 8; index++)
        {
            fixture.SamplePerCore(load, runnable: index % 3 == 0 ? 2 : runnable);
        }

        Assert.Equal([0, 1], fixture.Frequency.OnlineCpus);
        Assert.Equal(2124000.0, fixture.Service.GetStatus().MeasuredWorkRateKHz, precision: 4);
        Assert.Equal(2124000.0, fixture.Service.GetStatus().PredictedWorkRateKHz, precision: 4);

        fixture.SamplePerCore(load, runnable: runnable);

        Assert.Equal(addsCore ? [0, 1, 2] : [0, 1], fixture.Frequency.OnlineCpus);
        Assert.Equal(addsCore, fixture.Service.GetStatus().LastDecisionReason == "core-up");
        Assert.Equal(2124000.0, fixture.Service.GetStatus().MeasuredWorkRateKHz, precision: 4);
    }

    /// <summary>A single sampled jump in runnable count does not turn a hotspot into parallel demand.</summary>
    [Fact]
    public void Tick_MigratingHotspotAndTransientQueue_KeepsCoreCountAndFrequency()
    {
        using var fixture = new Fixture(new CpuSchedulerOptions
        {
            MaxFrequencyKHz = 1416000,
            VoltageTableMicrovolts = "408000000:850000;600000000:850000;816000000:850000;1104000000:900000;1416000000:1025000",
        });
        fixture.Frequency.OnlineCpus.Remove(3);
        fixture.Frequency.CurrentFrequencyKHz = 408000;
        Assert.True(fixture.Service.TryEnable(out _));
        (long Busy, long Idle)[] onCpu0 = [(10, 0), (0, 10), (0, 10)];
        (long Busy, long Idle)[] onCpu1 = [(0, 10), (9, 1), (0, 10)];

        for (var index = 0; index < 45; index++)
        {
            fixture.SamplePerCore(index % 2 == 0 ? onCpu0 : onCpu1, runnable: index % 5 == 0 ? 12 : 2);
        }

        Assert.Equal([0, 1, 2], fixture.Frequency.OnlineCpus);
        Assert.Equal(816000, fixture.Service.GetStatus().SweetSpotFrequencyKHz);
        Assert.Equal(1416000, fixture.Frequency.CurrentFrequencyKHz);
        var fastestWrite = fixture.Frequency.SetSpeedWrites.IndexOf(1416000);
        Assert.True(fastestWrite >= 0);
        Assert.All(fixture.Frequency.SetSpeedWrites.Skip(fastestWrite), frequency => Assert.Equal(1416000, frequency));
        Assert.Equal(1416000.0, fixture.Service.GetStatus().MeasuredWorkRateKHz);
    }

    /// <summary>Quantized 90% samples add one spare core and keep it while a hotspot persists.</summary>
    [Fact]
    public void Tick_OneOnlineCoreAtNinetyPercent_AddsOneAndKeepsItWhileHot()
    {
        using var fixture = new Fixture(new CpuSchedulerOptions
        {
            MaxFrequencyKHz = 1416000,
            TargetUtilization = 95,
            CoreDownHoldMs = 500,
        });
        fixture.Frequency.OnlineCpus.RemoveRange(1, 3);
        fixture.Frequency.CurrentFrequencyKHz = 408000;
        Assert.True(fixture.Service.TryEnable(out _));
        (long Busy, long Idle)[] load = [(9, 1), (0, 10), (0, 10), (0, 10)];

        for (var index = 0; index < 8; index++)
        {
            fixture.SamplePerCore(load, runnable: 2);
        }

        Assert.Equal([0], fixture.Frequency.OnlineCpus);
        fixture.SamplePerCore(load, runnable: 2);
        Assert.Equal([0, 1], fixture.Frequency.OnlineCpus);

        for (var index = 0; index < 40; index++)
        {
            fixture.SamplePerCore(load, runnable: 2);
        }

        Assert.Equal([0, 1], fixture.Frequency.OnlineCpus);
        Assert.Equal([(1, true)], fixture.Frequency.OnlineWrites);
    }

    /// <summary>A telemetry gap discards both the ready load window and its pending core-up time.</summary>
    [Fact]
    public void Tick_SampleGap_RestartsCoreUpEvidence()
    {
        using var fixture = new Fixture(new CpuSchedulerOptions { MaxFrequencyKHz = 1416000 });
        fixture.Frequency.OnlineCpus.RemoveRange(1, 3);
        Assert.True(fixture.Service.TryEnable(out _));

        fixture.Sample(100, 0, iterations: 8);
        Assert.Equal([0], fixture.Frequency.OnlineCpus);
        fixture.Clock.Advance(300_000);

        fixture.Sample(100, 0, iterations: 8);
        Assert.Equal([0], fixture.Frequency.OnlineCpus);

        fixture.Sample(100, 0);
        Assert.Equal([0, 1], fixture.Frequency.OnlineCpus);
    }

    [Fact]
    public void Tick_SaturatedCoresWithoutQueuedProcesses_KeepsTheMeasuredDemand()
    {
        var fixture = new Fixture(new CpuSchedulerOptions { MinOnlineCores = 1, MaxOnlineCores = 4 });
        fixture.Frequency.OnlineCpus.Remove(3);
        fixture.Frequency.OnlineCpus.Remove(2);
        fixture.Service.TryEnable(out _);

        fixture.Sample(100, 0, runnable: 2, iterations: 2);
        Assert.Equal([0, 1], fixture.Frequency.OnlineCpus);
        Assert.Equal(1992000, fixture.Frequency.CurrentFrequencyKHz);

        fixture.Sample(100, 0, runnable: 2, iterations: 6);
        Assert.Equal([0, 1], fixture.Frequency.OnlineCpus);

        fixture.Sample(100, 0, runnable: 2);
        Assert.Equal([0, 1, 2], fixture.Frequency.OnlineCpus);
    }

    [Fact]
    public void Tick_LowLoad_DowngradesAfterTheHoldTime()
    {
        var fixture = new Fixture();
        fixture.Service.TryEnable(out _);

        fixture.Sample(5, 95, iterations: 153);
        Assert.Equal(4, fixture.Frequency.OnlineCpus.Count);
        Assert.Equal(408000, fixture.Frequency.CurrentFrequencyKHz);

        fixture.Sample(5, 95);

        Assert.Equal([0, 1, 2], fixture.Frequency.OnlineCpus);
        Assert.Contains((3, false), fixture.Frequency.OnlineWrites);
    }

    [Fact]
    public void Tick_IdleLoad_OfflinesTheHighestCoresFirstAndKeepsCpu0()
    {
        var fixture = new Fixture(new CpuSchedulerOptions { MinOnlineCores = 1, MaxOnlineCores = 4 });
        fixture.Service.TryEnable(out _);

        fixture.Sample(1, 99, iterations: 480);

        Assert.Equal([0], fixture.Frequency.OnlineCpus);
        Assert.Equal([3, 2, 1], fixture.Frequency.OnlineWrites.Where(write => !write.Online).Select(write => write.Cpu));
        Assert.DoesNotContain(fixture.Frequency.OnlineWrites, write => write.Cpu == 0 && !write.Online);
        Assert.Equal(408000, fixture.Frequency.SetSpeedWrites[^1]);
    }

    [Fact]
    public void Tick_ThermalEmergency_RestoresTheKernelTripsAndDropsToTheLowestStep()
    {
        var fixture = new Fixture();
        fixture.Service.TryEnable(out _);

        fixture.Thermal.Temperatures["cpu-thermal"] = 90;
        fixture.Clock.Advance(2_000_000);
        fixture.Metrics.Enqueue(10, 90);
        fixture.Service.Tick();

        var status = fixture.Service.GetStatus();

        Assert.True(status.ThermalEmergency);
        Assert.False(status.KernelThermalRaised);
        Assert.Equal(408000, fixture.Frequency.SetSpeedWrites[^1]);
        Assert.Equal([0], fixture.Frequency.OnlineCpus);
        Assert.Contains(("cpu-thermal", 0, 70), fixture.Thermal.TripWrites);
        Assert.DoesNotContain(fixture.Thermal.TripWrites, write => write.Index == 2);
    }

    [Fact]
    public void Tick_AfterCoolingDown_RaisesTheKernelTripsAgain()
    {
        var fixture = new Fixture();
        fixture.Service.TryEnable(out _);

        fixture.Thermal.Temperatures["cpu-thermal"] = 90;
        fixture.Clock.Advance(2_000_000);
        fixture.Metrics.Enqueue(10, 90);
        fixture.Service.Tick();

        fixture.Thermal.Temperatures["cpu-thermal"] = 60;
        fixture.Clock.Advance(2_000_000);
        fixture.Metrics.Enqueue(10, 90);
        fixture.Service.Tick();

        var lastCpuTrip = fixture.Thermal.TripWrites
            .Where(write => write.Zone == "cpu-thermal" && write.Index == 0)
            .Last();

        Assert.Equal(90, lastCpuTrip.Celsius);
        Assert.True(fixture.Service.GetStatus().KernelThermalRaised);
        Assert.False(fixture.Service.GetStatus().ThermalEmergency);
    }

    [Fact]
    public void Tick_OnBattery_CapsTheFrequency()
    {
        var fixture = new Fixture(new CpuSchedulerOptions { OnBatteryMaxFrequencyKHz = 1104000 });
        fixture.Service.TryEnable(out _);
        fixture.Service.SetOnBattery(true);

        fixture.Metrics.Enqueue(90, 10);
        fixture.Metrics.Enqueue(90, 10);

        fixture.Service.Tick();
        fixture.Service.Tick();

        Assert.Equal(1104000, fixture.Frequency.SetSpeedWrites[^1]);
        Assert.DoesNotContain(fixture.Frequency.SetSpeedWrites.Skip(1), frequency => frequency > 1104000);
    }

    [Fact]
    public void Tick_WithoutASample_ReportsTheFailureAndKeepsRunning()
    {
        var fixture = new Fixture();
        fixture.Service.TryEnable(out _);

        fixture.Service.Tick();

        Assert.Equal("the counter source returned no CPU", fixture.Service.GetStatus().LastError);
        Assert.True(fixture.Service.IsEnabled);
    }

    [Fact]
    public void TryApplyOptions_WhileRunning_UpdatesTheLimitsAndTheKernelMode()
    {
        var fixture = new Fixture();
        fixture.Service.TryEnable(out _);

        var candidate = fixture.Service.GetOptions() with
        {
            MaxFrequencyKHz = 1104000,
            KernelThermal = KernelThermalMode.Keep,
        };

        Assert.True(fixture.Service.TryApplyOptions(candidate, out var error));
        Assert.Null(error);
        Assert.Equal(1104000, fixture.Frequency.MaximumWrites[^1]);
        Assert.Equal(1104000, fixture.Service.GetOptions().MaxFrequencyKHz);

        var lastCpuTrip = fixture.Thermal.TripWrites
            .Where(write => write.Zone == "cpu-thermal" && write.Index == 0)
            .Last();

        Assert.Equal(70, lastCpuTrip.Celsius);
    }

    [Fact]
    public void TryApplyOptions_InvalidRequest_IsRejectedAndNotStored()
    {
        var fixture = new Fixture();

        var candidate = new CpuSchedulerOptions { MinFrequencyKHz = 1992000, MaxFrequencyKHz = 408000 };

        Assert.False(fixture.Service.TryApplyOptions(candidate, out var error));
        Assert.Equal("MinFreqKHz is higher than MaxFreqKHz", error);
        Assert.False(File.Exists(fixture.ConfigPath));
    }

    [Fact]
    public void TryApplyOptions_PreservesTheEnabledFlag()
    {
        var fixture = new Fixture();
        fixture.Service.TrySetEnabled(true, out _);

        var candidate = new CpuSchedulerOptions { Enabled = false, MaxFrequencyKHz = 1104000 };

        Assert.True(fixture.Service.TryApplyOptions(candidate, out _));
        Assert.True(fixture.Service.GetOptions().Enabled);
        Assert.True(fixture.Service.IsEnabled);
    }

    [Fact]
    public void TrySetEnabled_DisablesAndStoresTheChoice()
    {
        var fixture = new Fixture();

        Assert.True(fixture.Service.TrySetEnabled(true, out _));
        Assert.True(fixture.Service.IsEnabled);

        Assert.True(fixture.Service.TrySetEnabled(false, out var error));
        Assert.Null(error);
        Assert.False(fixture.Service.IsEnabled);

        var config = CpuSchedulerConfig.Load(fixture.ConfigPath);

        Assert.False(config.Options.Enabled);
    }

    [Fact]
    public void TrySetEnabled_WhenTheTakeoverFails_KeepsTheSchedulerDisabled()
    {
        var fixture = new Fixture();
        fixture.Frequency.Capabilities = FakeCpuFrequencyControl.CreateCapabilities(["schedutil"]);

        Assert.False(fixture.Service.TrySetEnabled(true, out var error));
        Assert.Equal("the kernel does not offer the userspace governor", error);
        Assert.False(fixture.Service.IsEnabled);
        Assert.False(fixture.Service.GetOptions().Enabled);
    }

    [Fact]
    public async Task StartAsync_RestoresTheStateOfAnUncleanShutdown()
    {
        var fixture = new Fixture();
        var point = new CpuSchedulerRestorePoint(
            "performance",
            600000,
            1800000,
            [0, 1],
            [new ThermalTripRestore("cpu-thermal", 0, 70)]);

        Assert.True(CpuSchedulerStateFile.TryWrite(fixture.StatePath, point, out _));
        Assert.True(fixture.Thermal.TryWriteTripTemperatureCelsius("cpu-thermal", 0, 90));

        await fixture.Service.StartAsync(CancellationToken.None);

        Assert.Equal("performance", fixture.Frequency.Governor);
        Assert.Equal(600000, fixture.Frequency.MinimumWrites[^1]);
        Assert.Equal(1800000, fixture.Frequency.MaximumWrites[^1]);
        Assert.Contains((2, false), fixture.Frequency.OnlineWrites);
        Assert.Contains((3, false), fixture.Frequency.OnlineWrites);
        Assert.Contains(("cpu-thermal", 0, 70), fixture.Thermal.TripWrites);
        Assert.False(File.Exists(fixture.StatePath));
        Assert.False(fixture.Service.IsEnabled);

        await fixture.Service.StopAsync();
    }

    [Fact]
    public async Task StartAsync_WithTheSchedulerEnabled_TakesOverAndStopRestores()
    {
        var fixture = new Fixture(new CpuSchedulerOptions { Enabled = true });

        await fixture.Service.StartAsync(CancellationToken.None);

        Assert.True(fixture.Service.IsEnabled);
        Assert.Equal("userspace", fixture.Frequency.Governor);

        await fixture.Service.StopAsync();

        Assert.False(fixture.Service.IsEnabled);
        Assert.Equal("schedutil", fixture.Frequency.Governor);
    }

    /// <summary>Verifies that a failed initial speed request leaves thermal trips and governor safe.</summary>
    [Fact]
    public void TryEnable_WhenTheInitialFrequencyFails_RestoresTheGovernor()
    {
        using var fixture = new Fixture();
        fixture.Frequency.SetSpeedWritable = false;

        Assert.False(fixture.Service.TryEnable(out var error));
        Assert.Contains("initial frequency", error);
        Assert.Equal("schedutil", fixture.Frequency.Governor);
        Assert.DoesNotContain(fixture.Thermal.TripWrites, write => write.Celsius == 90);
        Assert.False(File.Exists(fixture.StatePath));
        Assert.False(File.Exists(fixture.HeartbeatPath));
    }

    /// <summary>Verifies that taking over requires a recoverable state file.</summary>
    [Fact]
    public void TryEnable_WhenTheRestorePointCannotBePublished_LeavesTheGovernorAlone()
    {
        using var fixture = new Fixture();
        Directory.CreateDirectory(fixture.StatePath);

        Assert.False(fixture.Service.TryEnable(out var error));
        Assert.Contains("restore point", error);
        Assert.Empty(fixture.Frequency.GovernorWrites);
        Assert.False(File.Exists(fixture.HeartbeatPath));
    }

    /// <summary>Verifies that losing the governor stops normal policy and preserves an external choice.</summary>
    [Fact]
    public void Tick_ExternalGovernorIsPreservedAfterARecoveryFailure()
    {
        using var fixture = new Fixture();
        Assert.True(fixture.Service.TryEnable(out _));
        fixture.Frequency.Governor = "performance";
        fixture.Thermal.FailingTripWrites.Add("cpu-thermal:0");

        fixture.Service.Tick();

        var status = fixture.Service.GetStatus();
        Assert.False(status.Enabled);
        Assert.Equal("control-lost", status.LastDecisionReason);
        Assert.Equal("performance", status.Governor);
        Assert.Single(fixture.Frequency.SetSpeedWrites);
        Assert.Empty(fixture.Frequency.OnlineWrites);
        Assert.True(File.Exists(fixture.StatePath));
        Assert.NotNull(CpuSchedulerStateFile.TryRead(fixture.StatePath));
        Assert.Equal(string.Empty, CpuSchedulerStateFile.TryRead(fixture.StatePath)!.Governor);
        Assert.Contains("could not be restored completely", status.LastError);
        Assert.False(fixture.Service.TryEnable(out _));

        fixture.Thermal.FailingTripWrites.Clear();
        Assert.True(fixture.Service.TryDisable(out _));
        Assert.Equal("performance", fixture.Frequency.Governor);
        Assert.False(File.Exists(fixture.StatePath));
    }

    /// <summary>Verifies that the service uses its in-memory copy if the restore point disappears.</summary>
    [Fact]
    public void Tick_MissingRestorePoint_ReturnsControlToTheKernel()
    {
        using var fixture = new Fixture();
        Assert.True(fixture.Service.TryEnable(out _));
        File.Delete(fixture.StatePath);

        fixture.Service.Tick();

        Assert.False(fixture.Service.IsEnabled);
        Assert.Equal("schedutil", fixture.Frequency.Governor);
        Assert.Equal("the CPU scheduler restore point is missing", fixture.Service.GetStatus().LastError);
        Assert.Equal(70, fixture.Thermal.Trips["cpu-thermal"][0].TemperatureCelsius);
    }

    /// <summary>Verifies that a partial core change starts cooldown that survives reconfiguration.</summary>
    [Fact]
    public void Tick_PartialCoreUp_UsesObservedMaskAndKeepsCooldownOnHotUpdate()
    {
        using var fixture = new Fixture(new CpuSchedulerOptions { CoreUpHoldMs = 0, TargetUtilization = 30 });
        fixture.Frequency.OnlineCpus.RemoveRange(1, 3);
        fixture.Frequency.CurrentFrequencyKHz = 1992000;
        fixture.Frequency.FailingCpus.Add(1);
        Assert.True(fixture.Service.TryEnable(out _));

        fixture.Sample(100, 0, runnable: 4, iterations: 4);

        Assert.Equal([0, 2, 3], fixture.Service.GetStatus().OnlineCpus);
        Assert.Equal(4, fixture.Service.GetStatus().TargetOnlineCores);
        fixture.Frequency.FailingCpus.Clear();
        Assert.True(fixture.Service.TryApplyOptions(fixture.Service.GetOptions(), out _));

        fixture.Sample(100, 0, runnable: 4, iterations: 29);
        Assert.Equal([0, 2, 3], fixture.Frequency.OnlineCpus);

        fixture.Sample(100, 0, runnable: 4);
        Assert.Equal([0, 1, 2, 3], fixture.Frequency.OnlineCpus);
    }

    /// <summary>Verifies that transient set-speed failures are retried at most once a second.</summary>
    [Fact]
    public void Tick_ThreeConsecutiveSpeedFailures_StopControl()
    {
        using var fixture = new Fixture();
        Assert.True(fixture.Service.TryEnable(out _));
        fixture.Frequency.SetSpeedWritable = false;

        fixture.Sample(100, 0, iterations: 21);
        Assert.True(fixture.Service.IsEnabled);

        fixture.Sample(100, 0);
        Assert.False(fixture.Service.IsEnabled);
        Assert.Equal("control-lost", fixture.Service.GetStatus().LastDecisionReason);
        Assert.Equal("schedutil", fixture.Frequency.Governor);
    }

    /// <summary>Verifies that missing telemetry suspends load decisions and restores the passive trips.</summary>
    [Fact]
    public void Tick_MissingTemperature_RestoresKernelTripsAndPreservesTheMask()
    {
        using var fixture = new Fixture(new CpuSchedulerOptions { CoreDownHoldMs = 0 });
        Assert.True(fixture.Service.TryEnable(out _));
        fixture.Thermal.Temperatures.Clear();
        fixture.Clock.Advance(1_000_000);

        fixture.Sample(1, 99, iterations: 5);

        Assert.Equal([0, 1, 2, 3], fixture.Frequency.OnlineCpus);
        Assert.Equal(70, fixture.Thermal.Trips["cpu-thermal"][0].TemperatureCelsius);
        Assert.False(fixture.Service.GetStatus().KernelThermalRaised);
        Assert.Equal("invalid-metrics", fixture.Service.GetStatus().LastDecisionReason);
    }

    /// <summary>Verifies that missing CPU counters cannot block hard thermal limits.</summary>
    [Fact]
    public void Tick_ThermalEmergencyWithoutCpuCounters_StillAppliesHardLimits()
    {
        using var fixture = new Fixture();
        Assert.True(fixture.Service.TryEnable(out _));
        fixture.Thermal.Temperatures["cpu-thermal"] = 90;
        fixture.Clock.Advance(1_000_000);

        fixture.Service.Tick();

        Assert.Equal([0], fixture.Frequency.OnlineCpus);
        Assert.Equal(408000, fixture.Frequency.CurrentFrequencyKHz);
        Assert.Equal("thermal-emergency", fixture.Service.GetStatus().LastDecisionReason);
        Assert.False(fixture.Service.GetStatus().KernelThermalRaised);
    }

    /// <summary>Verifies that changing thermal zones updates both actual thresholds and their restore point.</summary>
    [Fact]
    public void TryApplyOptions_ChangingThermalZones_RestoresThePreviousZoneAndSavesTheNewOne()
    {
        using var fixture = new Fixture(new CpuSchedulerOptions { ThermalZones = "cpu-thermal" });
        Assert.True(fixture.Service.TryEnable(out _));
        Assert.Equal(90, fixture.Thermal.Trips["cpu-thermal"][0].TemperatureCelsius);
        Assert.Equal(70, fixture.Thermal.Trips["gpu-thermal"][0].TemperatureCelsius);
        var options = fixture.Service.GetOptions() with { ThermalZones = "gpu-thermal" };

        Assert.True(fixture.Service.TryApplyOptions(options, out _));

        Assert.Equal(70, fixture.Thermal.Trips["cpu-thermal"][0].TemperatureCelsius);
        Assert.Equal(90, fixture.Thermal.Trips["gpu-thermal"][0].TemperatureCelsius);
        var point = CpuSchedulerStateFile.TryRead(fixture.StatePath);
        Assert.NotNull(point);
        Assert.Contains(new ThermalTripRestore("gpu-thermal", 0, 70), point.Trips);
        Assert.True(fixture.Service.TryDisable(out _));
        Assert.Equal(70, fixture.Thermal.Trips["gpu-thermal"][0].TemperatureCelsius);
    }

    /// <summary>Verifies that heartbeat failures receive a bounded retry period.</summary>
    [Fact]
    public void Tick_PersistentHeartbeatFailure_StopsBeforeTheWatchdogTimeout()
    {
        using var fixture = new Fixture();
        Assert.True(fixture.Service.TryEnable(out _));
        File.Delete(fixture.HeartbeatPath);
        Directory.CreateDirectory(fixture.HeartbeatPath);

        fixture.Sample(1, 99, iterations: 50);
        Assert.True(fixture.Service.IsEnabled);

        fixture.Sample(1, 99);
        var status = fixture.Service.GetStatus();
        Assert.False(status.Enabled);
        Assert.Equal("control-lost", status.LastDecisionReason);
        Assert.Contains("five seconds", status.LastError);
        Assert.Equal("schedutil", fixture.Frequency.Governor);
    }

    private sealed class Fixture : IDisposable
    {
        private readonly string _directory;

        public Fixture(CpuSchedulerOptions? options = null)
        {
            Frequency = new FakeCpuFrequencyControl();
            Thermal = new FakeThermalControl();
            Metrics = new FakeMetricsSource();
            Clock = new FakeTimeProvider();

            _directory = Path.Combine(AppContext.BaseDirectory, $"pcat-cpu-test-{Guid.NewGuid():N}");
            Directory.CreateDirectory(_directory);

            ConfigPath = Path.Combine(_directory, "pcat-manager-cpu.conf");
            StatePath = Path.Combine(_directory, "state.json");
            HeartbeatPath = Path.Combine(_directory, "heartbeat");

            Service = new CpuSchedulerService(
                Frequency,
                Thermal,
                Metrics,
                options ?? new CpuSchedulerOptions(),
                ConfigPath,
                Clock,
                NullLogger<CpuSchedulerService>.Instance,
                StatePath,
                HeartbeatPath);
        }

        public FakeCpuFrequencyControl Frequency { get; }

        public FakeThermalControl Thermal { get; }

        public FakeMetricsSource Metrics { get; }

        public FakeTimeProvider Clock { get; }

        public string ConfigPath { get; }

        public string StatePath { get; }

        public string HeartbeatPath { get; }

        public CpuSchedulerService Service { get; }

        /// <summary>Feeds consecutive counter samples to the scheduler at 100 ms intervals.</summary>
        /// <param name="busy">Busy ticks gained per core.</param>
        /// <param name="idle">Idle ticks gained per core.</param>
        /// <param name="runnable">Runnable process count reported with the sample.</param>
        /// <param name="iterations">Number of samples to feed.</param>
        public void Sample(long busy, long idle, int runnable = 1, int iterations = 1)
        {
            for (var index = 0; index < iterations; index++)
            {
                Metrics.Enqueue(busy, idle, runnable);
                Service.Tick();
                Clock.Advance(100_000);
            }
        }

        /// <summary>Feeds a differential sample with independent per-core counters.</summary>
        /// <param name="deltas">Busy and idle ticks gained by each CPU.</param>
        /// <param name="runnable">Number of runnable processes reported with the sample.</param>
        public void SamplePerCore(IReadOnlyList<(long Busy, long Idle)> deltas, int runnable = 1)
        {
            Metrics.Enqueue(deltas, runnable);
            Service.Tick();
            Clock.Advance(100_000);
        }

        public void Dispose()
        {
            try
            {
                Directory.Delete(_directory, true);
            }
            catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
            {
                // A leftover temporary directory does not affect the test result.
            }
        }
    }
}
