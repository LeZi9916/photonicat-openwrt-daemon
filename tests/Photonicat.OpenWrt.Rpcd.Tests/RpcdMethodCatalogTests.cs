using Photonicat.OpenWrt.Rpcd;
using System;
using System.Linq;
using System.Text.Json;
using Xunit;

namespace Photonicat.OpenWrt.Rpcd.Tests;

/// <summary>
/// Tests for <see cref="RpcdMethodCatalog"/>.
/// </summary>
public sealed class RpcdMethodCatalogTests
{
    [Fact]
    public void Methods_CoverEveryControlCommand()
    {
        Assert.Equal(13, RpcdMethodCatalog.Methods.Count);
        Assert.Contains(RpcdMethodCatalog.Methods, method => method.Command == "pmu-status");
        Assert.Contains(RpcdMethodCatalog.Methods, method => method.Command == "net-status-led-set");
        Assert.Contains(RpcdMethodCatalog.Methods, method => method.Command == "cpu-scheduler-status-get");
        Assert.Contains(RpcdMethodCatalog.Methods, method => method.Command == "cpu-scheduler-config-set");
        Assert.Contains(RpcdMethodCatalog.Methods, method => method.Command == "cpu-thermal-config-set");
        Assert.Contains(RpcdMethodCatalog.Methods, method => method.Command == "cpu-scheduler-enable-set");
    }

    [Fact]
    public void CreateSignatureJson_DescribesEveryMethodAndArgument()
    {
        using var document = JsonDocument.Parse(RpcdMethodCatalog.CreateSignatureJson());
        var root = document.RootElement;

        Assert.Equal(JsonValueKind.Object, root.ValueKind);
        Assert.Empty(root.GetProperty("pmu_status").EnumerateObject());
        Assert.Equal(BlobMessageTypes.Array, root.GetProperty("schedule_power_event_set").GetProperty("event_list").GetInt32());
        Assert.Equal(BlobMessageTypes.Int32, root.GetProperty("charger_on_auto_start_set").GetProperty("state").GetInt32());
        Assert.Equal(BlobMessageTypes.Int32, root.GetProperty("charger_on_auto_start_set").GetProperty("timeout").GetInt32());
        Assert.Equal(BlobMessageTypes.Int32, root.GetProperty("net_status_led_set").GetProperty("on_time").GetInt32());
        Assert.Equal(BlobMessageTypes.Int32, root.GetProperty("net_status_led_set").GetProperty("off_time").GetInt32());
        Assert.Equal(BlobMessageTypes.Int32, root.GetProperty("net_status_led_set").GetProperty("repeat").GetInt32());
    }

    [Fact]
    public void TryBuildRequest_MethodWithoutArguments_WritesTheCommandOnly()
    {
        Assert.True(RpcdMethodCatalog.TryBuildRequest("pmu_status", default, out var request));

        using var document = JsonDocument.Parse(request);
        Assert.Equal("pmu-status", document.RootElement.GetProperty("command").GetString());
        Assert.Single(document.RootElement.EnumerateObject());
    }

    [Fact]
    public void TryBuildRequest_ScheduleSet_TranslatesTheElementKeys()
    {
        using var arguments = JsonDocument.Parse(
            """
            {"event_list":[{"action":1,"enabled":1,"enable_bits":16,"dow_bits":65,"hour":6,"minute":30}]}
            """);

        Assert.True(RpcdMethodCatalog.TryBuildRequest("schedule_power_event_set", arguments.RootElement, out var request));

        using var document = JsonDocument.Parse(request);
        var element = document.RootElement.GetProperty("event-list")[0];

        Assert.Equal("schedule-power-event-set", document.RootElement.GetProperty("command").GetString());
        Assert.Equal(1, element.GetProperty("action").GetInt32());
        Assert.Equal(16, element.GetProperty("enable-bits").GetInt32());
        Assert.Equal(65, element.GetProperty("dow-bits").GetInt32());
        Assert.False(element.TryGetProperty("enable_bits", out _));
    }

    [Fact]
    public void TryBuildRequest_ChargerOnAutoStartSet_MapsTheArguments()
    {
        using var arguments = JsonDocument.Parse("""{"state":1,"timeout":120}""");

        Assert.True(RpcdMethodCatalog.TryBuildRequest("charger_on_auto_start_set", arguments.RootElement, out var request));

        using var document = JsonDocument.Parse(request);
        Assert.Equal("charger-on-auto-start-set", document.RootElement.GetProperty("command").GetString());
        Assert.Equal(1, document.RootElement.GetProperty("state").GetInt32());
        Assert.Equal(120, document.RootElement.GetProperty("timeout").GetInt32());
    }

    [Fact]
    public void TryBuildRequest_NetStatusLedSet_MapsTheArgumentNames()
    {
        using var arguments = JsonDocument.Parse("""{"on_time":20,"off_time":380,"repeat":0}""");

        Assert.True(RpcdMethodCatalog.TryBuildRequest("net_status_led_set", arguments.RootElement, out var request));

        using var document = JsonDocument.Parse(request);
        Assert.Equal("net-status-led-set", document.RootElement.GetProperty("command").GetString());
        Assert.Equal(20, document.RootElement.GetProperty("on-time").GetInt32());
        Assert.Equal(380, document.RootElement.GetProperty("off-time").GetInt32());
        Assert.Equal(0, document.RootElement.GetProperty("repeat").GetInt32());
    }

    [Fact]
    public void TryBuildRequest_MissingArguments_WritesTheCommandOnly()
    {
        using var arguments = JsonDocument.Parse("{}");

        Assert.True(RpcdMethodCatalog.TryBuildRequest("net_status_led_set", arguments.RootElement, out var request));

        using var document = JsonDocument.Parse(request);
        Assert.Single(document.RootElement.EnumerateObject());
    }

    [Fact]
    public void CreateSignatureJson_DescribesTheSchedulerMethods()
    {
        using var document = JsonDocument.Parse(RpcdMethodCatalog.CreateSignatureJson());
        var root = document.RootElement;

        Assert.Empty(root.GetProperty("cpu_scheduler_status_get").EnumerateObject());
        Assert.Empty(root.GetProperty("cpu_scheduler_config_get").EnumerateObject());
        Assert.Empty(root.GetProperty("cpu_thermal_config_get").EnumerateObject());
        var schedulerConfigSet = root.GetProperty("cpu_scheduler_config_set");
        Assert.Equal(BlobMessageTypes.Int32, schedulerConfigSet.GetProperty("min_freq_khz").GetInt32());
        Assert.Equal(BlobMessageTypes.Int32, schedulerConfigSet.GetProperty("core_up_hold_ms").GetInt32());
        Assert.Equal(BlobMessageTypes.Int32, schedulerConfigSet.GetProperty("core_down_hold_ms").GetInt32());
        Assert.Equal(BlobMessageTypes.Double, schedulerConfigSet.GetProperty("ewma_alpha").GetInt32());
        Assert.Equal(BlobMessageTypes.String, schedulerConfigSet.GetProperty("voltage_table_microvolts").GetInt32());
        Assert.Equal(BlobMessageTypes.String, root.GetProperty("cpu_thermal_config_set").GetProperty("thermal_curve").GetInt32());
        Assert.Equal(BlobMessageTypes.Int32, root.GetProperty("cpu_scheduler_enable_set").GetProperty("state").GetInt32());
    }

    [Fact]
    public void TryBuildRequest_CpuSchedulerConfigSet_MapsTheArgumentNames()
    {
        using var arguments = JsonDocument.Parse(
            """
            {
              "min_freq_khz":600000,"max_freq_khz":1608000,"core_up_hold_ms":0,"core_down_hold_ms":60000,
              "ewma_alpha":0.4,"voltage_table_microvolts":"408000000:900000"
            }
            """);

        Assert.True(RpcdMethodCatalog.TryBuildRequest("cpu_scheduler_config_set", arguments.RootElement, out var request));

        using var document = JsonDocument.Parse(request);

        Assert.Equal("cpu-scheduler-config-set", document.RootElement.GetProperty("command").GetString());
        Assert.Equal(600000, document.RootElement.GetProperty("min-freq-khz").GetInt32());
        Assert.Equal(1608000, document.RootElement.GetProperty("max-freq-khz").GetInt32());
        Assert.Equal(0, document.RootElement.GetProperty("core-up-hold-ms").GetInt32());
        Assert.Equal(60000, document.RootElement.GetProperty("core-down-hold-ms").GetInt32());
        Assert.Equal(0.4, document.RootElement.GetProperty("ewma-alpha").GetDouble());
        Assert.Equal("408000000:900000", document.RootElement.GetProperty("voltage-table-microvolts").GetString());
    }

    [Fact]
    public void TryBuildRequest_CpuThermalConfigSet_MapsTheCurveArguments()
    {
        using var arguments = JsonDocument.Parse(
            """
            {"thermal_curve":"60:1416000;70:816000","kernel_thermal":"Keep","thermal_hysteresis_celsius":5}
            """);

        Assert.True(RpcdMethodCatalog.TryBuildRequest("cpu_thermal_config_set", arguments.RootElement, out var request));

        using var document = JsonDocument.Parse(request);

        Assert.Equal("cpu-thermal-config-set", document.RootElement.GetProperty("command").GetString());
        Assert.Equal("60:1416000;70:816000", document.RootElement.GetProperty("thermal-curve").GetString());
        Assert.Equal("Keep", document.RootElement.GetProperty("kernel-thermal").GetString());
        Assert.Equal(5, document.RootElement.GetProperty("thermal-hysteresis-celsius").GetInt32());
    }

    [Fact]
    public void TryBuildRequest_CpuSchedulerEnableSet_MapsTheState()
    {
        using var arguments = JsonDocument.Parse("""{"state":1}""");

        Assert.True(RpcdMethodCatalog.TryBuildRequest("cpu_scheduler_enable_set", arguments.RootElement, out var request));

        using var document = JsonDocument.Parse(request);

        Assert.Equal("cpu-scheduler-enable-set", document.RootElement.GetProperty("command").GetString());
        Assert.Equal(1, document.RootElement.GetProperty("state").GetInt32());
    }

    [Fact]
    public void TryBuildRequest_UnknownMethod_ReturnsFalse()
    {
        Assert.False(RpcdMethodCatalog.TryBuildRequest("does_not_exist", default, out var request));
        Assert.Empty(request);
    }
}
