using Microsoft.Extensions.Logging;
using Photonicat.OpenWrt.Config;
using Photonicat.OpenWrt.Pmu.Protocol;
using Photonicat.OpenWrt.Pmu.Transport;
using System;
using System.Collections.Generic;
using System.Globalization;
using System.Runtime.InteropServices;

namespace Photonicat.OpenWrt.Pmu;

/// <summary>
/// Owns the conversation with the PMU: start-up sequence, heartbeat, status handling, host state
/// mirrors, schedule evaluation and the shutdown and reboot handshakes.
/// </summary>
/// <remarks>
/// The manager never blocks. The host drives it with <see cref="Initialize"/> once and
/// <see cref="Tick"/> once per second, and reacts to the events it raises.
/// </remarks>
public sealed class PmuManager : IPmuManager, IDisposable
{
    /// <summary>Directory of the battery state namespace.</summary>
    public const string StateFsBatteryPath = "/run/state/namespaces/Battery";

    /// <summary>Device node the baseline daemon mirrors the battery state to.</summary>
    public const string FakeBatteryDevicePath = "/dev/fake_battery";

    private const string FactoryResetScript = "pcat-factory-reset.sh";
    private const long DateTimeSyncThrottleMicroseconds = 15_000_000;
    private const long DateTimeSyncToleranceSeconds = 60;
    private const byte InitialWatchdogIntervalSeconds = 5;
    private const byte RebootWatchdogIntervalSeconds = 60;

    private readonly IPmuLink _link;
    private readonly MainConfig _mainConfig;
    private readonly UserConfig _userConfig;
    private readonly IPmuHost _host;
    private readonly TimeProvider _timeProvider;
    private readonly ILogger<PmuManager> _logger;
    private readonly BatteryGauge _gauge;

    private bool _initialized;
    private bool _systemTimeSet;
    private long _pmuTimeSetTimestamp;
    private long _chargerOnAutoStartLastTimestamp;
    private bool _shutdownRequested;
    private bool _shutdownCompleted;
    private bool _rebootRequested;
    private bool _rebootCompleted;
    private bool _shutdownPlanned;
    private byte _powerOnEvent;
    private string? _firmwareVersion;
    private int _batteryVoltageMillivolts;
    private int _chargerVoltageMillivolts;
    private bool _onBattery;
    private int _boardTemperatureCelsius = -StatusReport.TemperatureOffset;

    /// <summary>
    /// Initializes a new instance of the <see cref="PmuManager"/> class.
    /// </summary>
    /// <param name="link">Link used to reach the PMU.</param>
    /// <param name="mainConfig">Main configuration.</param>
    /// <param name="userConfig">User configuration.</param>
    /// <param name="host">Host operations.</param>
    /// <param name="timeProvider">Clock used for protocol timing and wall clock reads.</param>
    /// <param name="logger">Logger used for diagnostics.</param>
    /// <exception cref="ArgumentNullException">Thrown when one of the arguments is <see langword="null"/>.</exception>
    public PmuManager(
        IPmuLink link,
        MainConfig mainConfig,
        UserConfig userConfig,
        IPmuHost host,
        TimeProvider timeProvider,
        ILogger<PmuManager> logger)
    {
        ArgumentNullException.ThrowIfNull(link);
        ArgumentNullException.ThrowIfNull(mainConfig);
        ArgumentNullException.ThrowIfNull(userConfig);
        ArgumentNullException.ThrowIfNull(host);
        ArgumentNullException.ThrowIfNull(timeProvider);
        ArgumentNullException.ThrowIfNull(logger);

        _link = link;
        _mainConfig = mainConfig;
        _userConfig = userConfig;
        _host = host;
        _timeProvider = timeProvider;
        _logger = logger;

        _gauge = new BatteryGauge(
            ResolveTable(mainConfig.BatteryChargeTable, BatteryTable.DefaultCharge),
            ResolveTable(mainConfig.BatteryDischargeTableNormal, BatteryTable.DefaultDischarge),
            ResolveTable(mainConfig.BatteryDischargeTable5G, BatteryTable.DefaultDischarge5G));
    }

    /// <summary>
    /// Raised when the host must shut down.
    /// </summary>
    /// <remarks>
    /// The argument tells whether the PMU has to be asked for a controlled shutdown first. The
    /// host is expected to start <c>poweroff</c>; the init system then sends SIGTERM and the
    /// daemon performs the PMU handshake.
    /// </remarks>
    public event Action<bool>? ShutdownRequested;

    /// <summary>Gets the PMU firmware version, or <see langword="null"/> while it is unknown.</summary>
    public string? FirmwareVersion => _firmwareVersion;

    /// <summary>Gets the last power-on event reported by the PMU.</summary>
    public byte PowerOnEvent => _powerOnEvent;

    /// <summary>Gets a value indicating whether the PMU acknowledged a host shutdown request.</summary>
    public bool IsShutdownCompleted => _shutdownCompleted;

    /// <summary>Gets a value indicating whether the PMU acknowledged a reboot request.</summary>
    public bool IsRebootCompleted => _rebootCompleted;

    /// <inheritdoc />
    public TimeSpan ChargerOnAutoStartElapsed => TimeSpan.FromMicroseconds(
        ElapsedMicroseconds(_timeProvider.GetTimestamp(), _chargerOnAutoStartLastTimestamp));

    /// <summary>
    /// Opens the serial port and queues the start-up sequence.
    /// </summary>
    public void Initialize()
    {
        if (_initialized)
        {
            return;
        }

        _chargerOnAutoStartLastTimestamp = _timeProvider.GetTimestamp();
        _host.EnsureDirectory(StateFsBatteryPath);
        _link.FrameReceived += OnFrameReceived;

        OpenSerialPort();
        _initialized = true;

        UpdateSchedule();
        SendChargerOnAutoStart(_userConfig.ChargerOnAutoStart);
        SendVoltageThresholds();
        _link.Enqueue(PmuCommand.PmuFirmwareVersionGet, ReadOnlyMemory<byte>.Empty, needsAck: true);
        _link.Enqueue(PmuCommand.PowerOnEventGet, ReadOnlyMemory<byte>.Empty, needsAck: true);
        SetWatchdogTimeout(InitialWatchdogIntervalSeconds);
    }

    /// <summary>
    /// Runs the once-per-second work: port recovery, heartbeat and shutdown evaluation.
    /// </summary>
    public void Tick()
    {
        if (!_initialized)
        {
            return;
        }

        if (!_link.IsOpen)
        {
            OpenSerialPort();
            return;
        }

        var now = _timeProvider.GetTimestamp();

        if (_chargerVoltageMillivolts >= _mainConfig.EffectiveChargeDetectionThreshold)
        {
            _chargerOnAutoStartLastTimestamp = now;
        }

        if (_shutdownRequested || _rebootRequested)
        {
            return;
        }

        _link.Enqueue(PmuCommand.Heartbeat, ReadOnlyMemory<byte>.Empty, needsAck: false);
        EvaluateShutdown(now);
    }

    /// <inheritdoc />
    public PmuStatus GetStatus()
    {
        return new PmuStatus(
            _batteryVoltageMillivolts,
            _chargerVoltageMillivolts,
            _onBattery,
            _gauge.ScaledPercentage,
            _boardTemperatureCelsius);
    }

    /// <inheritdoc />
    public void UpdateSchedule()
    {
        var records = new List<ScheduleRecord>();

        foreach (var entry in _userConfig.Schedule)
        {
            if (!entry.Enabled || !entry.Action)
            {
                continue;
            }

            records.Add(new ScheduleRecord(
                unchecked((ushort)entry.Year),
                entry.Month,
                entry.Day,
                entry.Hour,
                entry.Minute,
                entry.DayOfWeekBits,
                (byte)entry.EnableBits));
        }

        var payload = new byte[ScheduleStartupPayload.MaximumLength];
        var length = ScheduleStartupPayload.Encode(payload, CollectionsMarshal.AsSpan(records));

        _link.Enqueue(PmuCommand.ScheduleStartupTimeSet, payload.AsMemory(0, length), needsAck: true);

        if (length > 0)
        {
            _logger.LogInformation("Updated PMU schedule startup data.");
        }
        else
        {
            _logger.LogInformation("Cleared PMU schedule startup data.");
        }
    }

    /// <inheritdoc />
    public void SetChargerOnAutoStart(bool state)
    {
        SendChargerOnAutoStart(state);
    }

    /// <inheritdoc />
    public void SetNetStatusLed(NetStatusLedPattern pattern)
    {
        var payload = new byte[NetStatusLedPattern.EncodedLength];

        if (!pattern.TryEncode(payload, out _))
        {
            return;
        }

        _link.Enqueue(PmuCommand.NetStatusLedSetup, payload, needsAck: true);
    }

    /// <summary>
    /// Asks the PMU for a controlled host shutdown.
    /// </summary>
    public void RequestShutdown()
    {
        _shutdownRequested = true;
        _link.Enqueue(PmuCommand.HostRequestShutdown, ReadOnlyMemory<byte>.Empty, needsAck: true);
    }

    /// <summary>
    /// Asks the PMU to reset the host through its watchdog.
    /// </summary>
    public void RequestReboot()
    {
        _rebootRequested = true;
        SetWatchdogTimeout(RebootWatchdogIntervalSeconds);
    }

    /// <summary>
    /// Configures the PMU watchdog interval.
    /// </summary>
    /// <param name="intervalSeconds">Interval in seconds; zero disables the watchdog.</param>
    public void SetWatchdogTimeout(byte intervalSeconds)
    {
        var payload = new byte[WatchdogTimeouts.EncodedLength];

        if (!WatchdogTimeouts.TryEncode(payload, intervalSeconds, out _))
        {
            return;
        }

        _link.Enqueue(PmuCommand.WatchdogTimeoutSet, payload, needsAck: true);
    }

    /// <summary>
    /// Detaches the manager from the link.
    /// </summary>
    public void Dispose()
    {
        _link.FrameReceived -= OnFrameReceived;
    }

    private static BatteryTable ResolveTable(IReadOnlyList<int>? values, BatteryTable fallback)
    {
        if (values is null || values.Count < BatteryTable.EntryCount)
        {
            return fallback;
        }

        var entries = new ushort[values.Count];

        for (var index = 0; index < values.Count; index++)
        {
            entries[index] = unchecked((ushort)values[index]);
        }

        return BatteryTable.TryCreate(entries, out var table) ? table : fallback;
    }

    private static bool RequiresAcknowledgement(PmuCommand command)
    {
        return command is PmuCommand.StatusReport
            or PmuCommand.PmuRequestShutdown
            or PmuCommand.PmuRequestFactoryReset;
    }

    private static bool TryCreateUtc(StatusReport report, out DateTimeOffset timestamp)
    {
        timestamp = default;

        try
        {
            timestamp = new DateTimeOffset(
                report.Year,
                report.Month,
                report.Day,
                report.Hour,
                report.Minute,
                report.Second,
                TimeSpan.Zero);
            return true;
        }
        catch (ArgumentOutOfRangeException)
        {
            return false;
        }
    }

    private void OpenSerialPort()
    {
        if (_mainConfig.SerialDevice is null)
        {
            _logger.LogWarning("No PMU serial device is configured.");
            return;
        }

        _link.TryOpen(_mainConfig.SerialDevice, _mainConfig.SerialBaud);
    }

    private void OnFrameReceived(PmuFrame frame)
    {
        switch (frame.Command)
        {
            case PmuCommand.PmuFirmwareVersionGetAck:
                if (PmuTextPayload.TryDecodeText(frame.Payload.Span, out var version))
                {
                    _firmwareVersion = version;
                    _logger.LogInformation("PMU firmware version {Version}.", version);
                }

                break;

            case PmuCommand.StatusReport:
                HandleStatusReport(frame);
                break;

            case PmuCommand.PmuRequestShutdown:
                _logger.LogInformation("PMU requested a host shutdown.");
                ShutdownRequested?.Invoke(false);
                break;

            case PmuCommand.HostRequestShutdownAck:
                if (_shutdownRequested)
                {
                    _shutdownCompleted = true;
                    _logger.LogInformation("PMU accepted the shutdown request.");
                }

                break;

            case PmuCommand.PmuRequestFactoryReset:
                _logger.LogInformation("PMU requested a factory reset.");
                _host.StartProcess(FactoryResetScript);
                break;

            case PmuCommand.WatchdogTimeoutSetAck:
                if (_rebootRequested)
                {
                    _rebootCompleted = true;
                    _logger.LogInformation("PMU accepted the reboot request.");
                }

                break;

            case PmuCommand.PowerOnEventGetAck:
                if (!frame.Payload.IsEmpty)
                {
                    _powerOnEvent = frame.Payload.Span[0];
                }

                break;

            default:
                break;
        }

        if (frame.NeedsAck && RequiresAcknowledgement(frame.Command))
        {
            SendAcknowledgement(frame);
        }
    }

    private void HandleStatusReport(PmuFrame frame)
    {
        if (!StatusReport.TryParse(frame.Payload.Span, out var report))
        {
            return;
        }

        _batteryVoltageMillivolts = report.BatteryVoltageMillivolts;
        _chargerVoltageMillivolts = report.ChargerVoltageMillivolts;
        _onBattery = report.ChargerVoltageMillivolts < _mainConfig.EffectiveChargeDetectionThreshold;
        _boardTemperatureCelsius = report.HasExtendedFields
            ? report.BoardTemperatureCelsius
            : -StatusReport.TemperatureOffset;

        var percentage = _gauge.Update(report.BatteryVoltageMillivolts, _onBattery, _mainConfig.ModemPowerClass);

        SynchronizeTime(report);
        WriteMirrors(percentage);
    }

    private void SynchronizeTime(StatusReport report)
    {
        var now = _timeProvider.GetTimestamp();
        var hasPmuTime = TryCreateUtc(report, out var pmuTime);

        if (!_systemTimeSet)
        {
            if (hasPmuTime)
            {
                _host.SetSystemTime(pmuTime);
                _logger.LogInformation("Read system time from PMU: {Timestamp}.", pmuTime);
            }
            else
            {
                _logger.LogWarning(
                    "Invalid system time from PMU: {Year}-{Month}-{Day} {Hour}:{Minute}:{Second}.",
                    report.Year,
                    report.Month,
                    report.Day,
                    report.Hour,
                    report.Minute,
                    report.Second);
            }

            _pmuTimeSetTimestamp = now;
            _systemTimeSet = true;
            return;
        }

        if (!hasPmuTime || ElapsedMicroseconds(now, _pmuTimeSetTimestamp) <= DateTimeSyncThrottleMicroseconds)
        {
            return;
        }

        var pmuUnix = pmuTime.ToUnixTimeSeconds();
        var hostUnix = _timeProvider.GetUtcNow().ToUnixTimeSeconds();

        if (pmuUnix > hostUnix + DateTimeSyncToleranceSeconds ||
            hostUnix > pmuUnix + DateTimeSyncToleranceSeconds)
        {
            _logger.LogInformation("PMU time out of sync; sending a time sync command.");
            _pmuTimeSetTimestamp = now;
            SendDateTimeSync();
        }
    }

    private void WriteMirrors(double percentage)
    {
        _host.WriteAllText(
            StateFsBatteryPath + "/ChargePercentage",
            percentage.ToString("0.000000", CultureInfo.InvariantCulture) + "\n");
        _host.WriteAllText(
            StateFsBatteryPath + "/Voltage",
            (_batteryVoltageMillivolts * 1000).ToString(CultureInfo.InvariantCulture) + "\n");
        _host.WriteAllText(StateFsBatteryPath + "/OnBattery", _onBattery ? "1\n" : "0\n");
        _host.WriteAllText(FakeBatteryDevicePath, _onBattery ? "charging = 0\n" : "charging = 1\n");
        _host.WriteAllText(
            FakeBatteryDevicePath,
            "capacity0 = " + (_gauge.ScaledPercentage / BatteryGauge.ScaleFactor).ToString(CultureInfo.InvariantCulture) + "\n");
    }

    private void SendChargerOnAutoStart(bool state)
    {
        _link.Enqueue(PmuCommand.ChargerOnAutoStart, new byte[] { state ? (byte)1 : (byte)0 }, needsAck: true);
    }

    private void SendVoltageThresholds()
    {
        var shutdownVoltage = _mainConfig.ModemPowerClass switch
        {
            2 => _mainConfig.AutoShutdownVoltage5G,
            1 => _mainConfig.AutoShutdownVoltageLte,
            _ => _mainConfig.AutoShutdownVoltageGeneral,
        };

        var thresholds = new VoltageThresholds(
            unchecked((ushort)_mainConfig.LedHighVoltage),
            unchecked((ushort)_mainConfig.LedMediumVoltage),
            unchecked((ushort)_mainConfig.LedLowVoltage),
            unchecked((ushort)_mainConfig.StartupVoltage),
            unchecked((ushort)_mainConfig.ChargerLimitVoltage),
            unchecked((ushort)shutdownVoltage),
            unchecked((ushort)_mainConfig.LedWorkLowVoltage),
            unchecked((ushort)_mainConfig.ChargerFastVoltage),
            unchecked((ushort)_mainConfig.BatteryFullThreshold));

        var payload = new byte[VoltageThresholds.EncodedLength];

        if (!thresholds.TryEncode(payload, out _))
        {
            return;
        }

        _link.Enqueue(PmuCommand.VoltageThresholdSet, payload, needsAck: true);
    }

    private void SendDateTimeSync()
    {
        var payload = new byte[DateTimeSyncPayload.EncodedLength];

        if (!DateTimeSyncPayload.TryEncode(payload, _timeProvider.GetUtcNow(), out _))
        {
            return;
        }

        _link.Enqueue(PmuCommand.DateTimeSync, payload, needsAck: true);
    }

    private void SendAcknowledgement(PmuFrame frame)
    {
        var command = (PmuCommand)((ushort)frame.Command + 1);
        var payload = frame.Command == PmuCommand.PmuRequestFactoryReset
            ? new byte[] { 0 }
            : ReadOnlyMemory<byte>.Empty;

        _link.EnqueueAcknowledgement(command, frame.FrameNumber, payload);
    }

    private void EvaluateShutdown(long now)
    {
        if (_shutdownPlanned)
        {
            return;
        }

        if (_userConfig.ChargerOnAutoStart)
        {
            var elapsed = ElapsedMicroseconds(now, _chargerOnAutoStartLastTimestamp);
            var timeout = _userConfig.ChargerOnAutoStartTimeout * 1_000_000L;

            if (_powerOnEvent is 3 or 4 && elapsed > timeout)
            {
                _shutdownPlanned = true;
                ShutdownRequested?.Invoke(true);
            }

            return;
        }

        var utcNow = _timeProvider.GetUtcNow();

        foreach (var entry in _userConfig.Schedule)
        {
            if (!entry.Enabled || entry.Action)
            {
                continue;
            }

            if ((entry.EnableBits & ScheduleEnableBits.Minute) == 0)
            {
                continue;
            }

            if (!Matches(entry, utcNow))
            {
                continue;
            }

            _shutdownPlanned = true;
            ShutdownRequested?.Invoke(true);
            return;
        }
    }

    private static bool Matches(PowerScheduleEntry entry, DateTimeOffset utcNow)
    {
        if ((entry.EnableBits & ScheduleEnableBits.Year) != 0)
        {
            return entry.Year == utcNow.Year &&
                entry.Month == utcNow.Month &&
                entry.Day == utcNow.Day &&
                entry.Hour == utcNow.Hour &&
                entry.Minute == utcNow.Minute;
        }

        if ((entry.EnableBits & ScheduleEnableBits.Month) != 0)
        {
            return entry.Month == utcNow.Month &&
                entry.Day == utcNow.Day &&
                entry.Hour == utcNow.Hour &&
                entry.Minute == utcNow.Minute;
        }

        if ((entry.EnableBits & ScheduleEnableBits.Day) != 0)
        {
            return entry.Day == utcNow.Day &&
                entry.Hour == utcNow.Hour &&
                entry.Minute == utcNow.Minute;
        }

        if ((entry.EnableBits & ScheduleEnableBits.DayOfWeek) != 0)
        {
            var dayOfWeek = (int)utcNow.DayOfWeek;
            var matches = ((entry.DayOfWeekBits >> dayOfWeek) & 1) != 0;

            return matches && entry.Hour == utcNow.Hour && entry.Minute == utcNow.Minute;
        }

        if ((entry.EnableBits & ScheduleEnableBits.Hour) != 0)
        {
            return entry.Hour == utcNow.Hour && entry.Minute == utcNow.Minute;
        }

        return entry.Minute == utcNow.Minute;
    }

    private long ElapsedMicroseconds(long now, long start)
    {
        var ticks = now - start;
        return ticks * 1_000_000L / _timeProvider.TimestampFrequency;
    }
}
