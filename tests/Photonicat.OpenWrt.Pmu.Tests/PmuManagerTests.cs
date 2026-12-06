using Microsoft.Extensions.Logging.Abstractions;
using Photonicat.OpenWrt.Config;
using Photonicat.OpenWrt.Pmu.Protocol;
using Photonicat.OpenWrt.TestSupport;
using System;
using System.Buffers.Binary;
using System.Collections.Generic;
using System.Linq;
using Xunit;

namespace Photonicat.OpenWrt.Pmu.Tests;

/// <summary>
/// Tests for <see cref="PmuManager"/>.
/// </summary>
public sealed class PmuManagerTests
{
    private const string DefaultMainConfig = """
        [PowerManager]
        SerialDevice=/dev/ttyS4
        SerialBaud=115200
        AutoShutdownVoltageGeneral=3400
        BatteryFullThreshold=4100
        """;

    private static readonly DateTimeOffset s_defaultNow = new(2026, 12, 24, 13, 45, 0, TimeSpan.Zero);

    [Fact]
    public void Initialize_QueuesTheBaselineStartUpSequence()
    {
        var fixture = new Fixture();

        fixture.Manager.Initialize();

        Assert.Equal(
            [
                PmuCommand.ScheduleStartupTimeSet,
                PmuCommand.ChargerOnAutoStart,
                PmuCommand.VoltageThresholdSet,
                PmuCommand.PmuFirmwareVersionGet,
                PmuCommand.PowerOnEventGet,
                PmuCommand.WatchdogTimeoutSet,
            ],
            fixture.Link.Queued.Select(command => command.Command).ToArray());

        Assert.All(fixture.Link.Queued, command => Assert.True(command.NeedsAck));
        Assert.Equal([60, 60, 5], fixture.Link.Queued[^1].Payload);
        Assert.Equal([PmuManager.StateFsBatteryPath], fixture.Host.Directories);
        Assert.Equal(1, fixture.Link.OpenAttempts);
    }

    [Fact]
    public void Initialize_CalledTwice_QueuesTheSequenceOnce()
    {
        var fixture = new Fixture();

        fixture.Manager.Initialize();
        fixture.Manager.Initialize();

        Assert.Equal(6, fixture.Link.Queued.Count);
    }

    [Fact]
    public void GetStatus_BeforeAnyReport_ReturnsDefaults()
    {
        var fixture = new Fixture();
        fixture.Manager.Initialize();

        var status = fixture.Manager.GetStatus();

        Assert.Equal(0, status.BatteryVoltageMillivolts);
        Assert.Equal(0, status.ChargerVoltageMillivolts);
        Assert.False(status.OnBattery);
        Assert.Equal(0, status.ScaledChargePercentage);
        Assert.Equal(-StatusReport.TemperatureOffset, status.BoardTemperatureCelsius);
    }

    [Fact]
    public void StatusReport_UpdatesTheStatusAndTheHostMirrors()
    {
        var fixture = new Fixture();
        fixture.Manager.Initialize();

        fixture.Link.InjectFrame(CreateFrame(
            PmuCommand.StatusReport,
            CreateStatusPayload(batteryVoltage: 4000, chargerVoltage: 5000)));

        var status = fixture.Manager.GetStatus();

        Assert.Equal(4000, status.BatteryVoltageMillivolts);
        Assert.Equal(5000, status.ChargerVoltageMillivolts);
        Assert.False(status.OnBattery);
        Assert.Equal(6000, status.ScaledChargePercentage);
        Assert.Equal(35, status.BoardTemperatureCelsius);

        Assert.Equal(["60.000000\n"], fixture.Host.WritesFor(PmuManager.StateFsBatteryPath + "/ChargePercentage"));
        Assert.Equal(["4000000\n"], fixture.Host.WritesFor(PmuManager.StateFsBatteryPath + "/Voltage"));
        Assert.Equal(["0\n"], fixture.Host.WritesFor(PmuManager.StateFsBatteryPath + "/OnBattery"));
        Assert.Equal(
            ["charging = 1\n", "capacity0 = 60\n"],
            fixture.Host.WritesFor(PmuManager.FakeBatteryDevicePath));
    }

    [Fact]
    public void StatusReport_OnBattery_SelectsTheDischargeCurve()
    {
        var fixture = new Fixture();
        fixture.Manager.Initialize();

        fixture.Link.InjectFrame(CreateFrame(
            PmuCommand.StatusReport,
            CreateStatusPayload(batteryVoltage: 4000, chargerVoltage: 4000)));

        var status = fixture.Manager.GetStatus();

        Assert.True(status.OnBattery);
        Assert.Equal(8250, status.ScaledChargePercentage);
        Assert.Equal(["charging = 0\n", "capacity0 = 82\n"], fixture.Host.WritesFor(PmuManager.FakeBatteryDevicePath));
    }

    [Fact]
    public void StatusReport_WithAcknowledgementRequest_QueuesAnAcknowledgement()
    {
        var fixture = new Fixture();
        fixture.Manager.Initialize();

        fixture.Link.InjectFrame(CreateFrame(
            PmuCommand.StatusReport,
            CreateStatusPayload(4000, 5000),
            needsAck: true,
            frameNumber: 21));

        var acknowledgement = Assert.Single(fixture.Link.Queued, command => command.FrameNumber is not null);
        Assert.Equal(PmuCommand.StatusReportAck, acknowledgement.Command);
        Assert.Equal((ushort)21, acknowledgement.FrameNumber);
        Assert.Empty(acknowledgement.Payload);
    }

    [Fact]
    public void StatusReport_WithoutAcknowledgementRequest_DoesNotQueueAnAcknowledgement()
    {
        var fixture = new Fixture();
        fixture.Manager.Initialize();

        fixture.Link.InjectFrame(CreateFrame(PmuCommand.StatusReport, CreateStatusPayload(4000, 5000)));

        Assert.DoesNotContain(fixture.Link.Queued, command => command.FrameNumber is not null);
    }

    [Fact]
    public void StatusReport_ShortPayload_IsIgnoredButStillAcknowledged()
    {
        var fixture = new Fixture();
        fixture.Manager.Initialize();

        fixture.Link.InjectFrame(CreateFrame(PmuCommand.StatusReport, new byte[10], needsAck: true));

        Assert.Equal(0, fixture.Manager.GetStatus().BatteryVoltageMillivolts);
        Assert.Single(fixture.Link.Queued, command => command.FrameNumber is not null);
    }

    [Fact]
    public void FirmwareVersionAck_SetsTheVersion()
    {
        var fixture = new Fixture();
        fixture.Manager.Initialize();

        fixture.Link.InjectFrame(CreateFrame(PmuCommand.PmuFirmwareVersionGetAck, "RA2E1260715004"u8.ToArray()));

        Assert.Equal("RA2E1260715004", fixture.Manager.FirmwareVersion);
    }

    [Fact]
    public void FirmwareVersionAck_ShortPayload_IsIgnored()
    {
        var fixture = new Fixture();
        fixture.Manager.Initialize();

        fixture.Link.InjectFrame(CreateFrame(PmuCommand.PmuFirmwareVersionGetAck, new byte[13]));

        Assert.Null(fixture.Manager.FirmwareVersion);
    }

    [Fact]
    public void PowerOnEventAck_SetsTheEvent()
    {
        var fixture = new Fixture();
        fixture.Manager.Initialize();

        fixture.Link.InjectFrame(CreateFrame(PmuCommand.PowerOnEventGetAck, [3]));

        Assert.Equal(3, fixture.Manager.PowerOnEvent);
    }

    [Fact]
    public void PmuRequestShutdown_RaisesTheEventAndAcknowledges()
    {
        var fixture = new Fixture();
        fixture.Manager.Initialize();
        var shutdowns = new List<bool>();
        fixture.Manager.ShutdownRequested += shutdowns.Add;

        fixture.Link.InjectFrame(CreateFrame(PmuCommand.PmuRequestShutdown, needsAck: true, frameNumber: 9));

        Assert.Equal([false], shutdowns);
        var acknowledgement = Assert.Single(fixture.Link.Queued, command => command.FrameNumber is not null);
        Assert.Equal(PmuCommand.PmuRequestShutdownAck, acknowledgement.Command);
    }

    [Fact]
    public void PmuRequestFactoryReset_StartsTheScriptAndAcknowledges()
    {
        var fixture = new Fixture();
        fixture.Manager.Initialize();

        fixture.Link.InjectFrame(CreateFrame(PmuCommand.PmuRequestFactoryReset, needsAck: true, frameNumber: 4));

        Assert.Equal(["pcat-factory-reset.sh"], fixture.Host.StartedProcesses);
        var acknowledgement = Assert.Single(fixture.Link.Queued, command => command.FrameNumber is not null);
        Assert.Equal(PmuCommand.PmuRequestFactoryResetAck, acknowledgement.Command);
        Assert.Equal([0], acknowledgement.Payload);
    }

    [Fact]
    public void HostRequestShutdownAck_CompletesOnlyAfterAShutdownRequest()
    {
        var fixture = new Fixture();
        fixture.Manager.Initialize();

        fixture.Link.InjectFrame(CreateFrame(PmuCommand.HostRequestShutdownAck));
        Assert.False(fixture.Manager.IsShutdownCompleted);

        fixture.Manager.RequestShutdown();
        fixture.Link.InjectFrame(CreateFrame(PmuCommand.HostRequestShutdownAck));

        Assert.True(fixture.Manager.IsShutdownCompleted);
    }

    [Fact]
    public void WatchdogAck_CompletesOnlyAfterARebootRequest()
    {
        var fixture = new Fixture();
        fixture.Manager.Initialize();

        fixture.Link.InjectFrame(CreateFrame(PmuCommand.WatchdogTimeoutSetAck));
        Assert.False(fixture.Manager.IsRebootCompleted);

        fixture.Manager.RequestReboot();
        fixture.Link.InjectFrame(CreateFrame(PmuCommand.WatchdogTimeoutSetAck));

        Assert.True(fixture.Manager.IsRebootCompleted);
    }

    [Fact]
    public void UnknownCommand_IsNotAcknowledged()
    {
        var fixture = new Fixture();
        fixture.Manager.Initialize();

        fixture.Link.InjectFrame(CreateFrame(PmuCommand.HeartbeatAck, needsAck: true));

        Assert.DoesNotContain(fixture.Link.Queued, command => command.FrameNumber is not null);
    }

    [Fact]
    public void Tick_SendsAHeartbeat()
    {
        var fixture = new Fixture();
        fixture.Manager.Initialize();
        fixture.Link.Queued.Clear();

        fixture.Manager.Tick();

        var heartbeat = Assert.Single(fixture.Link.Queued);
        Assert.Equal(PmuCommand.Heartbeat, heartbeat.Command);
        Assert.False(heartbeat.NeedsAck);
        Assert.Empty(heartbeat.Payload);
    }

    [Fact]
    public void Tick_AfterAShutdownRequest_DoesNotSendAHeartbeat()
    {
        var fixture = new Fixture();
        fixture.Manager.Initialize();
        fixture.Manager.RequestShutdown();
        fixture.Link.Queued.Clear();

        fixture.Manager.Tick();

        Assert.Empty(fixture.Link.Queued);
    }

    [Fact]
    public void Tick_ClosedPort_ReopensThePortAndSkipsTheHeartbeat()
    {
        var fixture = new Fixture();
        fixture.Manager.Initialize();
        fixture.Link.Close();
        fixture.Link.Queued.Clear();

        fixture.Manager.Tick();

        Assert.Equal(2, fixture.Link.OpenAttempts);
        Assert.Empty(fixture.Link.Queued);
    }

    [Fact]
    public void Tick_ChargerAutoStartTimeout_RaisesAShutdownOnce()
    {
        var userConfig = CreateUserConfig(chargerOnAutoStart: true, timeout: 10);
        var fixture = new Fixture(userConfig);
        fixture.Manager.Initialize();
        fixture.Link.InjectFrame(CreateFrame(PmuCommand.PowerOnEventGetAck, [3]));
        fixture.Link.InjectFrame(CreateFrame(PmuCommand.StatusReport, CreateStatusPayload(4000, 5000)));
        var shutdowns = new List<bool>();
        fixture.Manager.ShutdownRequested += shutdowns.Add;

        fixture.Manager.Tick();
        fixture.Link.InjectFrame(CreateFrame(PmuCommand.StatusReport, CreateStatusPayload(4000, 4000)));
        fixture.Time.Advance(11_000_000);
        fixture.Manager.Tick();
        fixture.Time.Advance(11_000_000);
        fixture.Manager.Tick();

        Assert.Equal([true], shutdowns);
    }

    [Fact]
    public void Tick_ChargerAutoStartTimeout_UnknownPowerOnEvent_DoesNotRaise()
    {
        var userConfig = CreateUserConfig(chargerOnAutoStart: true, timeout: 10);
        var fixture = new Fixture(userConfig);
        fixture.Manager.Initialize();
        fixture.Link.InjectFrame(CreateFrame(PmuCommand.PowerOnEventGetAck, [1]));
        fixture.Link.InjectFrame(CreateFrame(PmuCommand.StatusReport, CreateStatusPayload(4000, 5000)));
        var shutdowns = new List<bool>();
        fixture.Manager.ShutdownRequested += shutdowns.Add;

        fixture.Manager.Tick();
        fixture.Time.Advance(11_000_000);
        fixture.Manager.Tick();

        Assert.Empty(shutdowns);
    }

    [Fact]
    public void Tick_ScheduleShutdown_MatchesTheConfiguredMinute()
    {
        var userConfig = CreateUserConfig();
        userConfig.ReplaceSchedule([CreateShutdownEntry(ScheduleEnableBits.Minute, hour: 13, minute: 45)]);
        var fixture = new Fixture(userConfig);
        fixture.Manager.Initialize();
        var shutdowns = new List<bool>();
        fixture.Manager.ShutdownRequested += shutdowns.Add;

        fixture.Manager.Tick();

        Assert.Equal([true], shutdowns);
    }

    [Fact]
    public void Tick_ScheduleShutdown_DifferentMinute_DoesNotMatch()
    {
        var userConfig = CreateUserConfig();
        userConfig.ReplaceSchedule([CreateShutdownEntry(ScheduleEnableBits.Minute, hour: 13, minute: 46)]);
        var fixture = new Fixture(userConfig);
        fixture.Manager.Initialize();
        var shutdowns = new List<bool>();
        fixture.Manager.ShutdownRequested += shutdowns.Add;

        fixture.Manager.Tick();

        Assert.Empty(shutdowns);
    }

    [Fact]
    public void Tick_ScheduleShutdown_DayOfWeekBitIsHonoured()
    {
        var userConfig = CreateUserConfig();
        userConfig.ReplaceSchedule([CreateShutdownEntry(
            ScheduleEnableBits.Minute | ScheduleEnableBits.DayOfWeek,
            hour: 13,
            minute: 45,
            dayOfWeekBits: (byte)(1 << (int)s_defaultNow.DayOfWeek))]);
        var fixture = new Fixture(userConfig);
        fixture.Manager.Initialize();
        var shutdowns = new List<bool>();
        fixture.Manager.ShutdownRequested += shutdowns.Add;

        fixture.Manager.Tick();

        Assert.Equal([true], shutdowns);
    }

    [Fact]
    public void Tick_ScheduleShutdown_PowerOnEntryIsIgnored()
    {
        var userConfig = CreateUserConfig();
        userConfig.ReplaceSchedule([new PowerScheduleEntry
        {
            Enabled = true,
            Action = true,
            EnableBits = ScheduleEnableBits.Minute,
            Hour = 13,
            Minute = 45,
        }]);
        var fixture = new Fixture(userConfig);
        fixture.Manager.Initialize();
        var shutdowns = new List<bool>();
        fixture.Manager.ShutdownRequested += shutdowns.Add;

        fixture.Manager.Tick();

        Assert.Empty(shutdowns);
    }

    [Fact]
    public void Tick_ChargerAutoStartEnabled_SkipsTheSchedule()
    {
        var userConfig = CreateUserConfig(chargerOnAutoStart: true, timeout: 3600);
        userConfig.ReplaceSchedule([CreateShutdownEntry(ScheduleEnableBits.Minute, hour: 13, minute: 45)]);
        var fixture = new Fixture(userConfig);
        fixture.Manager.Initialize();
        var shutdowns = new List<bool>();
        fixture.Manager.ShutdownRequested += shutdowns.Add;

        fixture.Manager.Tick();

        Assert.Empty(shutdowns);
    }

    [Fact]
    public void StatusReport_FirstReport_AppliesThePmuWallClock()
    {
        var fixture = new Fixture();
        fixture.Manager.Initialize();

        fixture.Link.InjectFrame(CreateFrame(PmuCommand.StatusReport, CreateStatusPayload(4000, 5000)));

        var applied = Assert.Single(fixture.Host.SystemTimes);
        Assert.Equal(new DateTimeOffset(2026, 12, 24, 13, 45, 59, TimeSpan.Zero), applied);
    }

    [Fact]
    public void StatusReport_DriftBeyondTolerance_SendsATimeSync()
    {
        var fixture = new Fixture();
        fixture.Manager.Initialize();
        fixture.Link.InjectFrame(CreateFrame(PmuCommand.StatusReport, CreateStatusPayload(4000, 5000)));
        fixture.Link.Queued.Clear();

        fixture.Time.Advance(16_000_000);
        fixture.Link.InjectFrame(CreateFrame(PmuCommand.StatusReport, CreateStatusPayload(4000, 5000, hour: 16)));

        Assert.Contains(fixture.Link.Queued, command => command.Command == PmuCommand.DateTimeSync);
    }

    [Fact]
    public void StatusReport_DriftWithinTheThrottle_DoesNotSendATimeSync()
    {
        var fixture = new Fixture();
        fixture.Manager.Initialize();
        fixture.Link.InjectFrame(CreateFrame(PmuCommand.StatusReport, CreateStatusPayload(4000, 5000)));
        fixture.Link.Queued.Clear();

        fixture.Time.Advance(5_000_000);
        fixture.Link.InjectFrame(CreateFrame(PmuCommand.StatusReport, CreateStatusPayload(4000, 5000, hour: 16)));

        Assert.DoesNotContain(fixture.Link.Queued, command => command.Command == PmuCommand.DateTimeSync);
    }

    [Fact]
    public void UpdateSchedule_SendsOnlyEnabledPowerOnEntries()
    {
        var userConfig = CreateUserConfig();
        userConfig.ReplaceSchedule(
        [
            new PowerScheduleEntry
            {
                Enabled = true,
                Action = true,
                EnableBits = ScheduleEnableBits.Minute,
                Year = 2026,
                Month = 12,
                Day = 24,
                Hour = 6,
                Minute = 30,
                DayOfWeekBits = 0x7F,
            },
            CreateShutdownEntry(ScheduleEnableBits.Minute, hour: 13, minute: 45),
            new PowerScheduleEntry
            {
                Enabled = false,
                Action = true,
                EnableBits = ScheduleEnableBits.Minute,
                Hour = 7,
                Minute = 0,
            },
        ]);
        var fixture = new Fixture(userConfig);
        fixture.Manager.Initialize();
        fixture.Link.Queued.Clear();

        fixture.Manager.UpdateSchedule();

        var schedule = Assert.Single(fixture.Link.Queued);
        Assert.Equal(PmuCommand.ScheduleStartupTimeSet, schedule.Command);
        Assert.Equal(ScheduleRecord.EncodedLength, schedule.Payload.Length);
        Assert.True(ScheduleRecord.TryDecode(schedule.Payload, out var record));
        Assert.Equal(2026, record.Year);
        Assert.Equal(6, record.Hour);
        Assert.Equal(30, record.Minute);
        Assert.Equal(0x7F, record.DayOfWeekBits);
    }

    [Fact]
    public void UpdateSchedule_WithoutPowerOnEntries_ClearsThePmuSchedule()
    {
        var fixture = new Fixture();
        fixture.Manager.Initialize();
        fixture.Link.Queued.Clear();

        fixture.Manager.UpdateSchedule();

        var schedule = Assert.Single(fixture.Link.Queued);
        Assert.Empty(schedule.Payload);
    }

    [Fact]
    public void SetNetStatusLed_QueuesThePattern()
    {
        var fixture = new Fixture();
        fixture.Manager.Initialize();
        fixture.Link.Queued.Clear();

        fixture.Manager.SetNetStatusLed(new NetStatusLedPattern(20, 380, 0));

        var command = Assert.Single(fixture.Link.Queued);
        Assert.Equal(PmuCommand.NetStatusLedSetup, command.Command);
        Assert.Equal(NetStatusLedPattern.EncodedLength, command.Payload.Length);
    }

    [Fact]
    public void Initialize_VoltageThresholdsUseTheConfiguredModemPowerClass()
    {
        var mainConfig = MainConfig.FromKeyFile(KeyFile.Parse("""
            [PowerManager]
            SerialDevice=/dev/ttyS4
            SerialBaud=115200
            AutoShutdownVoltageGeneral=3400
            AutoShutdownVoltage5G=3600
            ModemPowerClass=2
            """));
        var fixture = new Fixture(mainConfig: mainConfig);

        fixture.Manager.Initialize();

        var thresholds = Assert.Single(fixture.Link.Queued, command => command.Command == PmuCommand.VoltageThresholdSet);
        Assert.True(VoltageThresholds.TryDecode(thresholds.Payload, out var decoded));
        Assert.Equal(3600, decoded.ShutdownVoltage);
    }

    [Fact]
    public void ChargerOnAutoStartElapsed_FollowsTheClock()
    {
        var fixture = new Fixture();
        fixture.Manager.Initialize();

        fixture.Time.Advance(2_500_000);

        Assert.Equal(TimeSpan.FromMilliseconds(2500), fixture.Manager.ChargerOnAutoStartElapsed);
    }

    private static PmuFrame CreateFrame(
        PmuCommand command,
        ReadOnlySpan<byte> payload = default,
        bool needsAck = false,
        ushort frameNumber = 7)
    {
        var buffer = new byte[PmuProtocolConstants.MinimumFrameLength + payload.Length];
        Assert.True(PmuFrame.TryEncodeFrame(buffer, 0x81, 0x01, command, payload, frameNumber, needsAck, out var written));
        Assert.Equal(PmuFrameDecodeResult.Success, PmuFrame.TryDecode(buffer.AsSpan(0, written), out var frame, out _));
        return frame;
    }

    private static byte[] CreateStatusPayload(
        ushort batteryVoltage,
        ushort chargerVoltage,
        ushort year = 2026,
        byte month = 12,
        byte day = 24,
        byte hour = 13,
        byte minute = 45,
        byte second = 59,
        byte temperature = 75)
    {
        var payload = new byte[StatusReport.LengthWithExtendedFields];
        BinaryPrimitives.WriteUInt16LittleEndian(payload.AsSpan(0, 2), batteryVoltage);
        BinaryPrimitives.WriteUInt16LittleEndian(payload.AsSpan(2, 2), chargerVoltage);
        BinaryPrimitives.WriteUInt16LittleEndian(payload.AsSpan(8, 2), year);
        payload[10] = month;
        payload[11] = day;
        payload[12] = hour;
        payload[13] = minute;
        payload[14] = second;
        payload[16] = 0;
        payload[17] = temperature;
        return payload;
    }

    private static UserConfig CreateUserConfig(bool chargerOnAutoStart = false, int timeout = 0)
    {
        var config = UserConfig.FromKeyFile(KeyFile.Parse(string.Empty));
        config.SetChargerOnAutoStart(chargerOnAutoStart);
        config.SetChargerOnAutoStartTimeout(timeout);
        return config;
    }

    private static PowerScheduleEntry CreateShutdownEntry(
        ScheduleEnableBits enableBits,
        int hour,
        int minute,
        byte dayOfWeekBits = 0)
    {
        return new PowerScheduleEntry
        {
            Enabled = true,
            Action = false,
            EnableBits = enableBits,
            Year = 2026,
            Month = 12,
            Day = 24,
            Hour = (byte)hour,
            Minute = (byte)minute,
            DayOfWeekBits = dayOfWeekBits,
        };
    }

    private sealed class Fixture
    {
        public Fixture(UserConfig? userConfig = null, MainConfig? mainConfig = null)
        {
            Link = new FakePmuLink();
            Host = new FakePmuHost();
            Time = new FakeTimeProvider();
            Time.SetUtcNow(s_defaultNow);
            MainConfig = mainConfig ?? MainConfig.FromKeyFile(KeyFile.Parse(DefaultMainConfig));
            UserConfig = userConfig ?? UserConfig.FromKeyFile(KeyFile.Parse(string.Empty));
            Manager = new PmuManager(Link, MainConfig, UserConfig, Host, Time, NullLogger<PmuManager>.Instance);
        }

        public FakePmuLink Link { get; }

        public FakePmuHost Host { get; }

        public FakeTimeProvider Time { get; }

        public MainConfig MainConfig { get; }

        public UserConfig UserConfig { get; }

        public PmuManager Manager { get; }
    }
}
