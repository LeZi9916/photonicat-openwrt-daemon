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
        Assert.Equal(408000, fixture.Frequency.MinimumWrites[^1]);
        Assert.Equal(1992000, fixture.Frequency.MaximumWrites[^1]);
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

        fixture.Metrics.Enqueue(90, 10);
        fixture.Metrics.Enqueue(90, 10);

        fixture.Service.Tick();
        fixture.Service.Tick();

        Assert.Equal(1992000, fixture.Frequency.SetSpeedWrites[^1]);
        Assert.Equal([0, 1, 2, 3], fixture.Frequency.OnlineCpus);
    }

    [Fact]
    public void Tick_SaturatedCoresWithQueuedProcesses_EscalatesBeyondTheMeasuredUtilization()
    {
        var fixture = new Fixture(new CpuSchedulerOptions { MinOnlineCores = 1, MaxOnlineCores = 4 });
        fixture.Frequency.OnlineCpus.Remove(3);
        fixture.Frequency.OnlineCpus.Remove(2);
        fixture.Service.TryEnable(out _);

        fixture.Metrics.Enqueue(100, 0, 4);
        fixture.Metrics.Enqueue(100, 0, 4);

        fixture.Service.Tick();
        fixture.Service.Tick();

        Assert.Equal([0, 1, 2, 3], fixture.Frequency.OnlineCpus);
        Assert.Equal(1992000, fixture.Frequency.SetSpeedWrites[^1]);
    }

    [Fact]
    public void Tick_SaturatedCoresWithoutQueuedProcesses_KeepsTheMeasuredDemand()
    {
        var fixture = new Fixture(new CpuSchedulerOptions { MinOnlineCores = 1, MaxOnlineCores = 4 });
        fixture.Frequency.OnlineCpus.Remove(3);
        fixture.Frequency.OnlineCpus.Remove(2);
        fixture.Service.TryEnable(out _);

        fixture.Metrics.Enqueue(100, 0, 2);
        fixture.Metrics.Enqueue(100, 0, 2);

        fixture.Service.Tick();
        fixture.Service.Tick();

        Assert.Equal(3, fixture.Frequency.OnlineCpus.Count);
        Assert.Equal(1416000, fixture.Frequency.SetSpeedWrites[^1]);
    }

    [Fact]
    public void Tick_LowLoad_DowngradesAfterTheHoldTime()
    {
        var fixture = new Fixture();
        fixture.Service.TryEnable(out _);

        fixture.Metrics.Enqueue(5, 95);
        fixture.Metrics.Enqueue(5, 95);

        fixture.Service.Tick();
        fixture.Service.Tick();

        Assert.Equal(4, fixture.Frequency.OnlineCpus.Count);

        fixture.Clock.Advance(2_500_000);
        fixture.Metrics.Enqueue(5, 95);
        fixture.Service.Tick();

        Assert.Equal([0, 1, 2], fixture.Frequency.OnlineCpus);
        Assert.Contains((3, false), fixture.Frequency.OnlineWrites);
    }

    [Fact]
    public void Tick_IdleLoad_OfflinesTheHighestCoresFirstAndKeepsCpu0()
    {
        var fixture = new Fixture(new CpuSchedulerOptions { MinOnlineCores = 1, MaxOnlineCores = 4 });
        fixture.Service.TryEnable(out _);

        for (var iteration = 0; iteration < 24; iteration++)
        {
            fixture.Metrics.Enqueue(1, 99);
            fixture.Service.Tick();
            fixture.Clock.Advance(2_500_000);
        }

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

        Assert.Equal(408000, fixture.Frequency.SetSpeedWrites[^1]);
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
