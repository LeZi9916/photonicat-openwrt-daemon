using Microsoft.Extensions.Logging.Abstractions;
using Photonicat.OpenWrt.Config;
using Photonicat.OpenWrt.Control;
using Photonicat.OpenWrt.Pmu.Protocol;
using System;
using System.Collections.Generic;
using System.IO;
using System.Text;
using System.Text.Json;
using Xunit;

namespace Photonicat.OpenWrt.Control.Tests;

/// <summary>
/// Tests for <see cref="ControlResponseBuilder"/> and <see cref="ControlCommandDispatcher"/>.
/// </summary>
public sealed class ControlResponseBuilderTests
{
    [Fact]
    public void TryBuild_PmuStatus_WritesTheBaselineFields()
    {
        var fixture = new Fixture();

        var response = fixture.Build("{\"command\":\"pmu-status\"}");

        Assert.Equal("pmu-status", response.GetProperty("command").GetString());
        Assert.Equal(0, response.GetProperty("code").GetInt32());
        Assert.Equal(4200, response.GetProperty("battery-voltage").GetInt32());
        Assert.Equal(5000, response.GetProperty("charger-voltage").GetInt32());
        Assert.Equal(0, response.GetProperty("on-battery").GetInt32());
        Assert.Equal(8500, response.GetProperty("charge-percentage").GetInt32());
        Assert.Equal(35, response.GetProperty("board-temperature").GetInt32());
    }

    [Fact]
    public void TryBuild_PmuStatus_ReportsOnBatteryAsOne()
    {
        var fixture = new Fixture();
        fixture.Pmu.Status = new Pmu.PmuStatus(4000, 4000, true, 8200, 30);

        var response = fixture.Build("{\"command\":\"pmu-status\"}");

        Assert.Equal(1, response.GetProperty("on-battery").GetInt32());
    }

    [Fact]
    public void TryBuild_FirmwareVersion_WritesTheVersion()
    {
        var fixture = new Fixture();

        var response = fixture.Build("{\"command\":\"pmu-fw-version-get\"}");

        Assert.Equal("RA2E1260715004", response.GetProperty("version").GetString());
    }

    [Fact]
    public void TryBuild_FirmwareVersionUnknown_WritesAnEmptyString()
    {
        var fixture = new Fixture();
        fixture.Pmu.FirmwareVersion = null;

        var response = fixture.Build("{\"command\":\"pmu-fw-version-get\"}");

        Assert.Equal(string.Empty, response.GetProperty("version").GetString());
    }

    [Fact]
    public void TryBuild_ScheduleSet_AppliesTheScheduleAfterTheResponse()
    {
        var fixture = new Fixture();
        var request = """
            {"command":"schedule-power-event-set","event-list":[
              {"action":1,"enabled":1,"enable-bits":16,"year":2026,"month":12,"day":24,"hour":6,"minute":30,"dow-bits":65},
              {"action":0,"enabled":1,"enable-bits":16,"year":2026,"month":12,"day":24,"hour":13,"minute":45,"dow-bits":0}
            ]}
            """;

        var deferred = fixture.BuildWithDeferred(request);

        Assert.Empty(fixture.UserConfig.Schedule);

        deferred();

        Assert.Equal(2, fixture.UserConfig.Schedule.Count);
        Assert.Equal(1, fixture.Pmu.UpdateScheduleCalls);

        var powerOn = fixture.UserConfig.Schedule[0];
        Assert.True(powerOn.Enabled);
        Assert.True(powerOn.Action);
        Assert.Equal(ScheduleEnableBits.Minute, powerOn.EnableBits);
        Assert.Equal(65, powerOn.DayOfWeekBits);

        var expected = new DateTimeOffset(new DateTime(2026, 12, 24, 6, 30, 0, DateTimeKind.Local)).ToUniversalTime();
        Assert.Equal(expected.Year, powerOn.Year);
        Assert.Equal(expected.Month, powerOn.Month);
        Assert.Equal(expected.Day, powerOn.Day);
        Assert.Equal(expected.Hour, powerOn.Hour);
        Assert.Equal(expected.Minute, powerOn.Minute);
    }

    [Fact]
    public void TryBuild_ScheduleSet_KeepsAtMostSixEventsPerAction()
    {
        var fixture = new Fixture();
        var entries = new List<string>();

        for (var index = 0; index < 8; index++)
        {
            entries.Add($"{{\"action\":1,\"enabled\":1,\"enable-bits\":16,\"hour\":{index},\"minute\":0}}");
        }

        var request = "{\"command\":\"schedule-power-event-set\",\"event-list\":[" + string.Join(",", entries) + "]}";

        fixture.BuildWithDeferred(request)();

        Assert.Equal(6, fixture.UserConfig.Schedule.Count);
    }

    [Fact]
    public void TryBuild_ScheduleSetWithoutEventList_ClearsTheSchedule()
    {
        var fixture = new Fixture();
        fixture.UserConfig.ReplaceSchedule([new PowerScheduleEntry { Enabled = true, Action = true }]);

        fixture.BuildWithDeferred("{\"command\":\"schedule-power-event-set\"}")();

        Assert.Empty(fixture.UserConfig.Schedule);
        Assert.Equal(1, fixture.Pmu.UpdateScheduleCalls);
    }

    [Fact]
    public void TryBuild_ScheduleGet_ReturnsTheStoredSchedule()
    {
        var fixture = new Fixture();
        fixture.UserConfig.ReplaceSchedule(
        [
            new PowerScheduleEntry
            {
                Enabled = true,
                Action = true,
                EnableBits = ScheduleEnableBits.Minute | ScheduleEnableBits.Hour,
                Year = 2026,
                Month = 12,
                Day = 24,
                Hour = 6,
                Minute = 30,
                DayOfWeekBits = 0x41,
            },
        ]);

        var response = fixture.Build("{\"command\":\"schedule-power-event-get\"}");
        var list = response.GetProperty("event-list");

        Assert.Equal(1, list.GetArrayLength());

        var entry = list[0];
        Assert.Equal(1, entry.GetProperty("enabled").GetInt32());
        Assert.Equal(24, entry.GetProperty("enable-bits").GetInt32());
        Assert.Equal(1, entry.GetProperty("action").GetInt32());
        Assert.Equal(0x41, entry.GetProperty("dow-bits").GetInt32());
    }

    [Fact]
    public void TryBuild_ScheduleGet_EmptySchedule_WritesAnEmptyArray()
    {
        var fixture = new Fixture();

        var response = fixture.Build("{\"command\":\"schedule-power-event-get\"}");

        Assert.Equal(0, response.GetProperty("event-list").GetArrayLength());
    }

    [Fact]
    public void TryBuild_ChargerOnAutoStartSet_AppliesTheStateAfterTheResponse()
    {
        var fixture = new Fixture();

        var deferred = fixture.BuildWithDeferred("{\"command\":\"charger-on-auto-start-set\",\"state\":1,\"timeout\":120}");

        Assert.Empty(fixture.Pmu.ChargerOnAutoStartCalls);

        deferred();

        Assert.Equal([true], fixture.Pmu.ChargerOnAutoStartCalls);
        Assert.True(fixture.UserConfig.ChargerOnAutoStart);
        Assert.Equal(120, fixture.UserConfig.ChargerOnAutoStartTimeout);
        Assert.True(File.Exists(fixture.UserConfigPath));
    }

    [Fact]
    public void TryBuild_ChargerOnAutoStartGet_WritesTheCountdown()
    {
        var fixture = new Fixture();
        fixture.UserConfig.SetChargerOnAutoStart(true);
        fixture.UserConfig.SetChargerOnAutoStartTimeout(60);
        fixture.Pmu.ChargerOnAutoStartElapsed = TimeSpan.FromSeconds(25);

        var response = fixture.Build("{\"command\":\"charger-on-auto-start-get\"}");

        Assert.Equal(1, response.GetProperty("state").GetInt32());
        Assert.Equal(60, response.GetProperty("timeout").GetInt32());
        Assert.Equal(35, response.GetProperty("countdown").GetInt32());
    }

    [Fact]
    public void TryBuild_ChargerOnAutoStartGet_CountdownMayBeNegative()
    {
        var fixture = new Fixture();
        fixture.UserConfig.SetChargerOnAutoStartTimeout(10);
        fixture.Pmu.ChargerOnAutoStartElapsed = TimeSpan.FromSeconds(30);

        var response = fixture.Build("{\"command\":\"charger-on-auto-start-get\"}");

        Assert.Equal(-20, response.GetProperty("countdown").GetInt32());
    }

    [Fact]
    public void TryBuild_NetStatusLedSet_AppliesThePatternAfterTheResponse()
    {
        var fixture = new Fixture();

        var deferred = fixture.BuildWithDeferred("{\"command\":\"net-status-led-set\",\"on-time\":20,\"off-time\":380,\"repeat\":0}");

        Assert.Empty(fixture.Pmu.LedPatterns);

        deferred();

        var pattern = Assert.Single(fixture.Pmu.LedPatterns);
        Assert.Equal(20, pattern.OnTime);
        Assert.Equal(380, pattern.OffTime);
        Assert.Equal(0, pattern.Repeat);
    }

    [Fact]
    public void TryBuild_ResponseEndsWithTheTerminator()
    {
        var fixture = new Fixture();

        Assert.True(fixture.Builder.TryBuild(Encoding.UTF8.GetBytes("{\"command\":\"pmu-status\"}"), out var response, out _));
        Assert.Equal(ControlProtocol.MessageTerminator, response[^1]);
    }

    [Theory]
    [InlineData("{\"command\":\"unknown-command\"}")]
    [InlineData("{\"no-command\":1}")]
    [InlineData("{\"command\":42}")]
    [InlineData("[]")]
    [InlineData("not json")]
    public void TryBuild_InvalidOrUnknownRequest_ProducesNoResponse(string request)
    {
        var fixture = new Fixture();

        Assert.False(fixture.Builder.TryBuild(Encoding.UTF8.GetBytes(request), out var response, out var deferred));
        Assert.Empty(response);
        Assert.Null(deferred);
    }

    private sealed class Fixture
    {
        public Fixture()
        {
            Pmu = new FakePmuManager();
            Scheduler = new FakeCpuScheduler();
            UserConfig = UserConfig.FromKeyFile(KeyFile.Parse(string.Empty));
            UserConfigPath = Path.Combine(AppContext.BaseDirectory, $"pcat-user-{Guid.NewGuid():N}.conf");
            var dispatcher = new ControlCommandDispatcher(
                Pmu,
                UserConfig,
                UserConfigPath,
                Scheduler,
                NullLogger<ControlCommandDispatcher>.Instance);
            Builder = new ControlResponseBuilder(dispatcher, NullLogger.Instance);
        }

        public FakePmuManager Pmu { get; }

        public FakeCpuScheduler Scheduler { get; }

        public UserConfig UserConfig { get; }

        public string UserConfigPath { get; }

        public ControlResponseBuilder Builder { get; }

        public JsonElement Build(string request)
        {
            Assert.True(Builder.TryBuild(Encoding.UTF8.GetBytes(request), out var response, out _));
            return Parse(response);
        }

        public Action BuildWithDeferred(string request)
        {
            Assert.True(Builder.TryBuild(Encoding.UTF8.GetBytes(request), out var response, out var deferred));
            _ = Parse(response);
            return deferred ?? (() => { });
        }

        private static JsonElement Parse(byte[] response)
        {
            var json = Encoding.UTF8.GetString(response, 0, response.Length - 1);
            using var document = JsonDocument.Parse(json);
            return document.RootElement.Clone();
        }
    }
}
