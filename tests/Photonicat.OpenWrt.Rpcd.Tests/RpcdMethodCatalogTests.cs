using System;
using System.Linq;
using System.Text.Json;
using Photonicat.OpenWrt.Rpcd;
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
        Assert.Equal(7, RpcdMethodCatalog.Methods.Count);
        Assert.Contains(RpcdMethodCatalog.Methods, method => method.Command == "pmu-status");
        Assert.Contains(RpcdMethodCatalog.Methods, method => method.Command == "net-status-led-set");
    }

    [Fact]
    public void CreateSignatureJson_DescribesEveryMethodAndArgument()
    {
        using var document = JsonDocument.Parse(RpcdMethodCatalog.CreateSignatureJson());
        var root = document.RootElement;

        Assert.Equal(JsonValueKind.Object, root.ValueKind);
        Assert.Equal(0, root.GetProperty("pmu_status").EnumerateObject().Count());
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
        Assert.Equal(1, document.RootElement.EnumerateObject().Count());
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
        Assert.Equal(1, document.RootElement.EnumerateObject().Count());
    }

    [Fact]
    public void TryBuildRequest_UnknownMethod_ReturnsFalse()
    {
        Assert.False(RpcdMethodCatalog.TryBuildRequest("does_not_exist", default, out var request));
        Assert.Empty(request);
    }
}
