using Microsoft.Extensions.Logging.Abstractions;
using Photonicat.OpenWrt.Config;
using Photonicat.OpenWrt.Control;
using Photonicat.OpenWrt.CpuScheduler;
using System;
using System.IO;
using System.Text;
using System.Text.Json;
using Xunit;

namespace Photonicat.OpenWrt.Control.Tests;

/// <summary>
/// Tests for the control commands of the CPU scheduler.
/// </summary>
public sealed class CpuSchedulerCommandTests
{
    [Fact]
    public void StatusGet_WritesTheSchedulerState()
    {
        var fixture = new Fixture();
        fixture.Scheduler.Status = new CpuSchedulerStatus(
            true,
            "userspace",
            KernelThermalMode.Raise,
            true,
            1416000,
            1416000,
            408000,
            1992000,
            1416000,
            [0, 1, 2],
            3,
            [12.5, 20.0, 31.5],
            123456.0,
            130000.0,
            61,
            1104000,
            2,
            false,
            "steady",
            null,
            42,
            DateTimeOffset.UnixEpoch);

        var response = fixture.Build("{\"command\":\"cpu-scheduler-status-get\"}");

        Assert.Equal("cpu-scheduler-status-get", response.GetProperty("command").GetString());
        Assert.Equal(0, response.GetProperty("code").GetInt32());
        Assert.Equal(1, response.GetProperty("enabled").GetInt32());
        Assert.Equal("userspace", response.GetProperty("governor").GetString());
        Assert.Equal("Raise", response.GetProperty("kernel-thermal").GetString());
        Assert.Equal(1, response.GetProperty("kernel-thermal-raised").GetInt32());
        Assert.Equal(1416000, response.GetProperty("current-freq-khz").GetInt32());
        Assert.Equal(1416000, response.GetProperty("sweet-spot-freq-khz").GetInt32());
        Assert.Equal(3, response.GetProperty("online-cpus").GetArrayLength());
        Assert.Equal(3, response.GetProperty("cpu-utilization").GetArrayLength());
        Assert.Equal(61, response.GetProperty("temperature-celsius").GetInt32());
        Assert.Equal(1104000, response.GetProperty("thermal-max-freq-khz").GetInt32());
        Assert.Equal(0, response.GetProperty("thermal-emergency").GetInt32());
        Assert.Equal("steady", response.GetProperty("last-decision").GetString());
        Assert.Equal(string.Empty, response.GetProperty("last-error").GetString());
        Assert.Equal(42, response.GetProperty("tick-count").GetInt32());
    }

    [Fact]
    public void ConfigGet_WritesTheOptionsAndTheCapabilities()
    {
        var fixture = new Fixture();
        fixture.Scheduler.Options = new CpuSchedulerOptions
        {
            MinFrequencyKHz = 600000,
            MaxFrequencyKHz = 1608000,
            CoreUpHoldMs = 750,
            CoreDownHoldMs = 21000,
        };
        fixture.Scheduler.Capabilities = new CpuCapabilities(
            [408000, 1416000, 1992000],
            ["schedutil", "userspace"],
            408000,
            1992000,
            149000,
            [0, 1, 2, 3],
            [new OpPoint(408000, 900000), new OpPoint(1416000, 900000), new OpPoint(1992000, 1150000)],
            1416000,
            true,
            true,
            true);

        var response = fixture.Build("{\"command\":\"cpu-scheduler-config-get\"}");

        Assert.Equal(600000, response.GetProperty("min-freq-khz").GetInt32());
        Assert.Equal(1608000, response.GetProperty("max-freq-khz").GetInt32());
        Assert.Equal(750, response.GetProperty("core-up-hold-ms").GetInt32());
        Assert.Equal(21000, response.GetProperty("core-down-hold-ms").GetInt32());
        Assert.Equal(3, response.GetProperty("available-frequencies-khz").GetArrayLength());
        Assert.Equal(2, response.GetProperty("available-governors").GetArrayLength());
        Assert.Equal(149000, response.GetProperty("transition-latency-ns").GetInt32());
        Assert.Equal(4, response.GetProperty("present-cpus").GetArrayLength());
        Assert.Equal(1416000, response.GetProperty("sweet-spot-freq-khz").GetInt32());
        Assert.Equal(1, response.GetProperty("can-set-speed").GetInt32());
        Assert.Equal(3, response.GetProperty("op-points").GetArrayLength());
        Assert.Equal(900000, response.GetProperty("op-points")[0].GetProperty("microvolts").GetInt32());
    }

    [Fact]
    public void ConfigSet_AppliesOnlyTheSuppliedFields()
    {
        var fixture = new Fixture();
        fixture.Scheduler.Options = new CpuSchedulerOptions { MinFrequencyKHz = 408000, MaxFrequencyKHz = 1992000 };

        var response = fixture.Build(
            """
            {
                "command":"cpu-scheduler-config-set","min-freq-khz":600000,"target-utilization":80,"ewma-alpha":0.4,
                "skip-inefficient-frequencies":0,"core-up-hold-ms":0,"core-down-hold-ms":60000
            }
            """);

        Assert.Equal(1, response.GetProperty("ok").GetInt32());
        Assert.Single(fixture.Scheduler.AppliedOptions);

        var applied = fixture.Scheduler.AppliedOptions[0];

        Assert.Equal(600000, applied.MinFrequencyKHz);
        Assert.Equal(1992000, applied.MaxFrequencyKHz);
        Assert.Equal(80, applied.TargetUtilization);
        Assert.Equal(0.4, applied.EwmaAlpha);
        Assert.False(applied.SkipInefficientFrequencies);
        Assert.Equal(0, applied.CoreUpHoldMs);
        Assert.Equal(60000, applied.CoreDownHoldMs);
        Assert.Equal(2000, applied.DownHoldMs);
        Assert.Equal(3000, applied.CoreCooldownMs);
    }

    /// <summary>Verifies that an absent or malformed hold field keeps the current setting.</summary>
    [Fact]
    public void ConfigSet_MissingOrInvalidHoldTimes_KeepsCurrentValues()
    {
        var fixture = new Fixture();
        fixture.Scheduler.Options = new CpuSchedulerOptions
        {
            CoreUpHoldMs = 750,
            CoreDownHoldMs = 21000,
        };

        var response = fixture.Build("""{"command":"cpu-scheduler-config-set","core-up-hold-ms":"0","target-utilization":80}""");

        Assert.Equal(1, response.GetProperty("ok").GetInt32());
        var applied = Assert.Single(fixture.Scheduler.AppliedOptions);
        Assert.Equal(750, applied.CoreUpHoldMs);
        Assert.Equal(21000, applied.CoreDownHoldMs);
        Assert.Equal(80, applied.TargetUtilization);
    }

    [Fact]
    public void ConfigSet_ReportsTheRejectionOfTheScheduler()
    {
        var fixture = new Fixture();
        fixture.Scheduler.ApplyResult = false;
        fixture.Scheduler.ApplyError = "MinFreqKHz is higher than MaxFreqKHz";

        var response = fixture.Build("{\"command\":\"cpu-scheduler-config-set\",\"min-freq-khz\":1992000,\"max-freq-khz\":408000}");

        Assert.Equal(0, response.GetProperty("ok").GetInt32());
        Assert.Equal("MinFreqKHz is higher than MaxFreqKHz", response.GetProperty("error").GetString());
    }

    [Fact]
    public void ThermalConfigGet_WritesTheThermalOptionsAndCapabilities()
    {
        var fixture = new Fixture();
        fixture.Scheduler.Options = new CpuSchedulerOptions { ThermalCurve = "60:1416000;70:816000" };
        fixture.Scheduler.ThermalCapabilities = new ThermalCapabilities(
            ["cpu-thermal", "gpu-thermal"],
            ["step_wise", "power_allocator"],
            true,
            95);

        var response = fixture.Build("{\"command\":\"cpu-thermal-config-get\"}");

        Assert.Equal("60:1416000;70:816000", response.GetProperty("thermal-curve").GetString());
        Assert.Equal("Raise", response.GetProperty("kernel-thermal").GetString());
        Assert.Equal(2, response.GetProperty("thermal-zone-types").GetArrayLength());
        Assert.Equal(1, response.GetProperty("can-write-trip-temperatures").GetInt32());
        Assert.Equal(95, response.GetProperty("critical-trip-celsius").GetInt32());
    }

    [Fact]
    public void ThermalConfigSet_AppliesTheCurveAndTheKernelMode()
    {
        var fixture = new Fixture();

        var response = fixture.Build(
            """
            {"command":"cpu-thermal-config-set","thermal-curve":"60:1416000;70:816000","kernel-thermal":"Keep","thermal-hysteresis-celsius":5}
            """);

        Assert.Equal(1, response.GetProperty("ok").GetInt32());
        Assert.Single(fixture.Scheduler.AppliedOptions);

        var applied = fixture.Scheduler.AppliedOptions[0];

        Assert.Equal("60:1416000;70:816000", applied.ThermalCurve);
        Assert.Equal(KernelThermalMode.Keep, applied.KernelThermal);
        Assert.Equal(5, applied.ThermalHysteresisCelsius);
    }

    [Fact]
    public void ThermalConfigSet_RejectsAnUnknownKernelMode()
    {
        var fixture = new Fixture();

        var response = fixture.Build("{\"command\":\"cpu-thermal-config-set\",\"kernel-thermal\":\"user_space\"}");

        Assert.Equal(0, response.GetProperty("ok").GetInt32());
        Assert.Equal("kernel-thermal must be Raise or Keep", response.GetProperty("error").GetString());
        Assert.Empty(fixture.Scheduler.AppliedOptions);
    }

    [Fact]
    public void EnableSet_SwitchesTheScheduler()
    {
        var fixture = new Fixture();

        var response = fixture.Build("{\"command\":\"cpu-scheduler-enable-set\",\"state\":1}");

        Assert.Equal(1, response.GetProperty("ok").GetInt32());
        Assert.Equal([true], fixture.Scheduler.EnableCalls);
        Assert.True(fixture.Scheduler.IsEnabled);
    }

    [Fact]
    public void EnableSet_WithoutState_ReportsAnError()
    {
        var fixture = new Fixture();

        var response = fixture.Build("{\"command\":\"cpu-scheduler-enable-set\"}");

        Assert.Equal(0, response.GetProperty("ok").GetInt32());
        Assert.Equal("state must be 0 or 1", response.GetProperty("error").GetString());
        Assert.Empty(fixture.Scheduler.EnableCalls);
    }

    [Fact]
    public void EnableSet_ReportsTheFailureOfTheScheduler()
    {
        var fixture = new Fixture();
        fixture.Scheduler.EnableResult = false;
        fixture.Scheduler.EnableError = "the kernel does not offer the userspace governor";

        var response = fixture.Build("{\"command\":\"cpu-scheduler-enable-set\",\"state\":1}");

        Assert.Equal(0, response.GetProperty("ok").GetInt32());
        Assert.Equal("the kernel does not offer the userspace governor", response.GetProperty("error").GetString());
    }

    private sealed class Fixture
    {
        public Fixture()
        {
            Scheduler = new FakeCpuScheduler();

            var userConfig = UserConfig.FromKeyFile(KeyFile.Parse(string.Empty));
            var path = Path.Combine(AppContext.BaseDirectory, $"pcat-cpu-{Guid.NewGuid():N}.conf");
            var dispatcher = new ControlCommandDispatcher(
                new FakePmuManager(),
                userConfig,
                path,
                Scheduler,
                NullLogger<ControlCommandDispatcher>.Instance);

            Builder = new ControlResponseBuilder(dispatcher, NullLogger.Instance);
        }

        public FakeCpuScheduler Scheduler { get; }

        public ControlResponseBuilder Builder { get; }

        public JsonElement Build(string request)
        {
            Assert.True(Builder.TryBuild(Encoding.UTF8.GetBytes(request), out var response, out _));

            var json = Encoding.UTF8.GetString(response, 0, response.Length - 1);
            using var document = JsonDocument.Parse(json);
            return document.RootElement.Clone();
        }
    }
}
