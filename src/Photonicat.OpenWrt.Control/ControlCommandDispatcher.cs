using Microsoft.Extensions.Logging;
using Photonicat.OpenWrt.Config;
using Photonicat.OpenWrt.CpuScheduler;
using Photonicat.OpenWrt.Pmu;
using Photonicat.OpenWrt.Pmu.Protocol;
using System;
using System.Collections.Generic;
using System.Text.Json;

namespace Photonicat.OpenWrt.Control;

/// <summary>
/// Implements the control commands of the baseline daemon, the network status LED command and the
/// commands of the CPU scheduler.
/// </summary>
/// <remarks>
/// Every response starts with the echoed <c>command</c> and <c>code</c> fields; the handlers in
/// this class only add the command specific fields. The baseline commands that change state return
/// a deferred action so that the response is written before the side effects run. The scheduler
/// commands validate and apply before they answer, because their whole point is to report whether
/// the change was accepted.
/// </remarks>
public sealed class ControlCommandDispatcher : IControlCommandDispatcher
{
    private const int MaximumEventsPerAction = 6;

    private static readonly DateTimeOffset s_fallbackUtc = new(2000, 1, 1, 0, 0, 0, TimeSpan.Zero);

    private readonly IPmuManager _pmu;
    private readonly UserConfig _userConfig;
    private readonly string _userConfigPath;
    private readonly ICpuScheduler _scheduler;
    private readonly ILogger<ControlCommandDispatcher> _logger;
    private readonly Dictionary<string, ControlCommandHandler> _handlers;

    /// <summary>
    /// Initializes a new instance of the <see cref="ControlCommandDispatcher"/> class.
    /// </summary>
    /// <param name="pmu">PMU manager the commands operate on.</param>
    /// <param name="userConfig">User configuration the commands read and write.</param>
    /// <param name="userConfigPath">Path the user configuration is saved to.</param>
    /// <param name="scheduler">CPU scheduler the scheduler commands operate on.</param>
    /// <param name="logger">Logger used for diagnostics.</param>
    /// <exception cref="ArgumentNullException">Thrown when one of the arguments is <see langword="null"/>.</exception>
    public ControlCommandDispatcher(
        IPmuManager pmu,
        UserConfig userConfig,
        string userConfigPath,
        ICpuScheduler scheduler,
        ILogger<ControlCommandDispatcher> logger)
    {
        ArgumentNullException.ThrowIfNull(pmu);
        ArgumentNullException.ThrowIfNull(userConfig);
        ArgumentNullException.ThrowIfNull(scheduler);
        ArgumentNullException.ThrowIfNull(logger);

        _pmu = pmu;
        _userConfig = userConfig;
        _userConfigPath = userConfigPath;
        _scheduler = scheduler;
        _logger = logger;

        _handlers = new Dictionary<string, ControlCommandHandler>(StringComparer.Ordinal)
        {
            ["pmu-status"] = HandlePmuStatus,
            ["pmu-fw-version-get"] = HandleFirmwareVersionGet,
            ["schedule-power-event-set"] = HandleScheduleSet,
            ["schedule-power-event-get"] = HandleScheduleGet,
            ["charger-on-auto-start-set"] = HandleChargerOnAutoStartSet,
            ["charger-on-auto-start-get"] = HandleChargerOnAutoStartGet,
            ["net-status-led-set"] = HandleNetStatusLedSet,
            ["cpu-scheduler-status-get"] = HandleCpuSchedulerStatusGet,
            ["cpu-scheduler-config-get"] = HandleCpuSchedulerConfigGet,
            ["cpu-scheduler-config-set"] = HandleCpuSchedulerConfigSet,
            ["cpu-thermal-config-get"] = HandleCpuThermalConfigGet,
            ["cpu-thermal-config-set"] = HandleCpuThermalConfigSet,
            ["cpu-scheduler-enable-set"] = HandleCpuSchedulerEnableSet,
        };
    }

    /// <inheritdoc />
    public bool TryGetHandler(string command, out ControlCommandHandler handler)
    {
        return _handlers.TryGetValue(command, out handler!);
    }

    private static int ReadInt32(JsonElement element, string name, int fallback = 0)
    {
        if (element.ValueKind == JsonValueKind.Object &&
            element.TryGetProperty(name, out var value) &&
            value.ValueKind == JsonValueKind.Number &&
            value.TryGetInt32(out var parsed))
        {
            return parsed;
        }

        return fallback;
    }

    private static bool TryReadInt32(JsonElement element, string name, out int parsed)
    {
        parsed = 0;

        return element.ValueKind == JsonValueKind.Object &&
            element.TryGetProperty(name, out var value) &&
            value.ValueKind == JsonValueKind.Number &&
            value.TryGetInt32(out parsed);
    }

    private static bool TryReadDouble(JsonElement element, string name, out double parsed)
    {
        parsed = 0.0;

        return element.ValueKind == JsonValueKind.Object &&
            element.TryGetProperty(name, out var value) &&
            value.ValueKind == JsonValueKind.Number &&
            value.TryGetDouble(out parsed);
    }

    private static bool TryReadBoolean(JsonElement element, string name, out bool parsed)
    {
        parsed = false;

        if (element.ValueKind != JsonValueKind.Object || !element.TryGetProperty(name, out var value))
        {
            return false;
        }

        if (value.ValueKind == JsonValueKind.Number && value.TryGetInt32(out var number))
        {
            parsed = number != 0;
            return true;
        }

        if (value.ValueKind is JsonValueKind.True or JsonValueKind.False)
        {
            parsed = value.GetBoolean();
            return true;
        }

        return false;
    }

    private static bool TryReadString(JsonElement element, string name, out string parsed)
    {
        parsed = string.Empty;

        if (element.ValueKind != JsonValueKind.Object ||
            !element.TryGetProperty(name, out var value) ||
            value.ValueKind != JsonValueKind.String)
        {
            return false;
        }

        parsed = value.GetString() ?? string.Empty;
        return true;
    }

    private static bool TryConvertLocalToUtc(int year, int month, int day, int hour, int minute, out DateTimeOffset utc)
    {
        utc = s_fallbackUtc;

        try
        {
            var local = new DateTime(year, month, day, hour, minute, 0, DateTimeKind.Local);
            utc = new DateTimeOffset(local).ToUniversalTime();
            return true;
        }
        catch (ArgumentOutOfRangeException)
        {
            return false;
        }
    }

    private static DateTimeOffset ConvertUtcToLocal(short year, byte month, byte day, byte hour, byte minute)
    {
        try
        {
            return new DateTimeOffset(year, month, day, hour, minute, 0, TimeSpan.Zero).ToLocalTime();
        }
        catch (ArgumentOutOfRangeException)
        {
            return s_fallbackUtc.ToLocalTime();
        }
    }

    private static void WriteIntegerArray(Utf8JsonWriter writer, string name, IReadOnlyList<int> values)
    {
        writer.WriteStartArray(name);

        foreach (var value in values)
        {
            writer.WriteNumberValue(value);
        }

        writer.WriteEndArray();
    }

    private static void WriteStringArray(Utf8JsonWriter writer, string name, IReadOnlyList<string> values)
    {
        writer.WriteStartArray(name);

        foreach (var value in values)
        {
            writer.WriteStringValue(value);
        }

        writer.WriteEndArray();
    }

    private static void WriteResult(Utf8JsonWriter writer, bool ok, string? error)
    {
        writer.WriteNumber("ok", ok ? 1 : 0);

        if (!ok)
        {
            writer.WriteString("error", error ?? "the request was rejected");
        }
    }

    private Action? HandlePmuStatus(JsonElement request, Utf8JsonWriter writer)
    {
        var status = _pmu.GetStatus();

        writer.WriteNumber("battery-voltage", status.BatteryVoltageMillivolts);
        writer.WriteNumber("charger-voltage", status.ChargerVoltageMillivolts);
        writer.WriteNumber("on-battery", status.OnBattery ? 1 : 0);
        writer.WriteNumber("charge-percentage", status.ScaledChargePercentage);
        writer.WriteNumber("board-temperature", status.BoardTemperatureCelsius);

        return null;
    }

    private Action? HandleFirmwareVersionGet(JsonElement request, Utf8JsonWriter writer)
    {
        writer.WriteString("version", _pmu.FirmwareVersion ?? string.Empty);
        return null;
    }

    private Action? HandleScheduleSet(JsonElement request, Utf8JsonWriter writer)
    {
        var entries = new List<PowerScheduleEntry>();
        var countOn = 0;
        var countOff = 0;

        if (request.ValueKind == JsonValueKind.Object &&
            request.TryGetProperty("event-list", out var list) &&
            list.ValueKind == JsonValueKind.Array)
        {
            foreach (var element in list.EnumerateArray())
            {
                var action = ReadInt32(element, "action") != 0;

                if (action)
                {
                    if (countOn >= MaximumEventsPerAction)
                    {
                        continue;
                    }

                    countOn++;
                }
                else
                {
                    if (countOff >= MaximumEventsPerAction)
                    {
                        continue;
                    }

                    countOff++;
                }

                var enabled = ReadInt32(element, "enabled") != 0;
                var enableBits = enabled ? (int)ScheduleEnableBits.Minute : 0;

                if (element.ValueKind == JsonValueKind.Object && element.TryGetProperty("enable-bits", out _))
                {
                    enableBits |= ReadInt32(element, "enable-bits") & 0xFF;
                }

                TryConvertLocalToUtc(
                    ReadInt32(element, "year", 2000),
                    ReadInt32(element, "month", 1),
                    ReadInt32(element, "day", 1),
                    ReadInt32(element, "hour", 0),
                    ReadInt32(element, "minute", 0),
                    out var utc);

                entries.Add(new PowerScheduleEntry
                {
                    Enabled = enabled,
                    Action = action,
                    EnableBits = (ScheduleEnableBits)enableBits,
                    Year = unchecked((short)utc.Year),
                    Month = (byte)utc.Month,
                    Day = (byte)utc.Day,
                    Hour = (byte)utc.Hour,
                    Minute = (byte)utc.Minute,
                    DayOfWeekBits = (byte)(ReadInt32(element, "dow-bits") & 0xFF),
                });
            }
        }

        return () =>
        {
            _userConfig.ReplaceSchedule(entries);
            SaveUserConfig();
            _pmu.UpdateSchedule();
        };
    }

    private Action? HandleScheduleGet(JsonElement request, Utf8JsonWriter writer)
    {
        writer.WriteStartArray("event-list");

        foreach (var entry in _userConfig.Schedule)
        {
            var local = ConvertUtcToLocal(entry.Year, entry.Month, entry.Day, entry.Hour, entry.Minute);

            writer.WriteStartObject();
            writer.WriteNumber("enabled", entry.Enabled ? 1 : 0);
            writer.WriteNumber("enable-bits", (int)entry.EnableBits);
            writer.WriteNumber("action", entry.Action ? 1 : 0);
            writer.WriteNumber("year", local.Year);
            writer.WriteNumber("month", local.Month);
            writer.WriteNumber("day", local.Day);
            writer.WriteNumber("hour", local.Hour);
            writer.WriteNumber("minute", local.Minute);
            writer.WriteNumber("dow-bits", entry.DayOfWeekBits);
            writer.WriteEndObject();
        }

        writer.WriteEndArray();
        return null;
    }

    private Action? HandleChargerOnAutoStartSet(JsonElement request, Utf8JsonWriter writer)
    {
        var state = _userConfig.ChargerOnAutoStart;
        var timeout = _userConfig.ChargerOnAutoStartTimeout;

        if (request.ValueKind == JsonValueKind.Object && request.TryGetProperty("state", out _))
        {
            state = ReadInt32(request, "state") != 0;
        }

        if (request.ValueKind == JsonValueKind.Object && request.TryGetProperty("timeout", out _))
        {
            timeout = ReadInt32(request, "timeout");
        }

        return () =>
        {
            _pmu.SetChargerOnAutoStart(state);
            _userConfig.SetChargerOnAutoStart(state);
            _userConfig.SetChargerOnAutoStartTimeout(timeout);
            SaveUserConfig();
        };
    }

    private Action? HandleChargerOnAutoStartGet(JsonElement request, Utf8JsonWriter writer)
    {
        writer.WriteNumber("state", _userConfig.ChargerOnAutoStart ? 1 : 0);
        writer.WriteNumber("timeout", _userConfig.ChargerOnAutoStartTimeout);
        writer.WriteNumber(
            "countdown",
            _userConfig.ChargerOnAutoStartTimeout - (int)_pmu.ChargerOnAutoStartElapsed.TotalSeconds);

        return null;
    }

    private Action? HandleNetStatusLedSet(JsonElement request, Utf8JsonWriter writer)
    {
        var pattern = new NetStatusLedPattern(
            unchecked((ushort)ReadInt32(request, "on-time")),
            unchecked((ushort)ReadInt32(request, "off-time")),
            unchecked((ushort)ReadInt32(request, "repeat")));

        return () => _pmu.SetNetStatusLed(pattern);
    }

    private Action? HandleCpuSchedulerStatusGet(JsonElement request, Utf8JsonWriter writer)
    {
        var status = _scheduler.GetStatus();

        writer.WriteNumber("enabled", status.Enabled ? 1 : 0);
        writer.WriteString("governor", status.Governor);
        writer.WriteString("kernel-thermal", status.KernelThermal == KernelThermalMode.Raise ? "Raise" : "Keep");
        writer.WriteNumber("kernel-thermal-raised", status.KernelThermalRaised ? 1 : 0);
        writer.WriteNumber("current-freq-khz", status.CurrentFrequencyKHz);
        writer.WriteNumber("target-freq-khz", status.TargetFrequencyKHz);
        writer.WriteNumber("min-freq-khz", status.MinimumFrequencyKHz);
        writer.WriteNumber("max-freq-khz", status.MaximumFrequencyKHz);
        writer.WriteNumber("sweet-spot-freq-khz", status.SweetSpotFrequencyKHz);
        WriteIntegerArray(writer, "online-cpus", status.OnlineCpus);
        writer.WriteNumber("target-online-cores", status.TargetOnlineCores);

        writer.WriteStartArray("cpu-utilization");

        foreach (var value in status.CpuUtilizationPercent)
        {
            writer.WriteNumberValue(value);
        }

        writer.WriteEndArray();

        writer.WriteNumber("measured-work-rate-khz", status.MeasuredWorkRateKHz);
        writer.WriteNumber("predicted-work-rate-khz", status.PredictedWorkRateKHz);
        writer.WriteNumber("temperature-celsius", status.TemperatureCelsius);
        writer.WriteNumber("thermal-max-freq-khz", status.ThermalMaxFrequencyKHz);
        writer.WriteNumber("thermal-max-online-cores", status.ThermalMaxOnlineCores);
        writer.WriteNumber("thermal-emergency", status.ThermalEmergency ? 1 : 0);
        writer.WriteString("last-decision", status.LastDecisionReason);
        writer.WriteString("last-error", status.LastError ?? string.Empty);
        writer.WriteNumber("tick-count", status.TickCount);
        writer.WriteNumber("updated-at-unix-ms", status.UpdatedAt.ToUnixTimeMilliseconds());

        return null;
    }

    private Action? HandleCpuSchedulerConfigGet(JsonElement request, Utf8JsonWriter writer)
    {
        var options = _scheduler.GetOptions();
        var capabilities = _scheduler.GetCpuCapabilities();

        WriteSchedulerOptions(writer, options);

        WriteIntegerArray(writer, "available-frequencies-khz", capabilities.AvailableFrequenciesKHz);
        WriteStringArray(writer, "available-governors", capabilities.AvailableGovernors);
        writer.WriteNumber("device-min-freq-khz", capabilities.MinimumFrequencyKHz);
        writer.WriteNumber("device-max-freq-khz", capabilities.MaximumFrequencyKHz);
        writer.WriteNumber("transition-latency-ns", capabilities.TransitionLatencyNanoseconds);
        WriteIntegerArray(writer, "present-cpus", capabilities.PresentCpus);
        writer.WriteNumber("sweet-spot-freq-khz", capabilities.SweetSpotFrequencyKHz);
        writer.WriteNumber("can-change-governor", capabilities.CanChangeGovernor ? 1 : 0);
        writer.WriteNumber("can-set-speed", capabilities.CanSetSpeed ? 1 : 0);
        writer.WriteNumber("can-hotplug", capabilities.CanHotplug ? 1 : 0);

        writer.WriteStartArray("op-points");

        foreach (var point in capabilities.OpPoints)
        {
            writer.WriteStartObject();
            writer.WriteNumber("freq-khz", point.FrequencyKHz);
            writer.WriteNumber("microvolts", point.VoltageMicrovolts);
            writer.WriteEndObject();
        }

        writer.WriteEndArray();

        return null;
    }

    private Action? HandleCpuSchedulerConfigSet(JsonElement request, Utf8JsonWriter writer)
    {
        var candidate = _scheduler.GetOptions();

        if (TryReadInt32(request, "min-freq-khz", out var minFrequency))
        {
            candidate = candidate with { MinFrequencyKHz = minFrequency };
        }

        if (TryReadInt32(request, "max-freq-khz", out var maxFrequency))
        {
            candidate = candidate with { MaxFrequencyKHz = maxFrequency };
        }

        if (TryReadInt32(request, "min-online-cores", out var minCores))
        {
            candidate = candidate with { MinOnlineCores = minCores };
        }

        if (TryReadInt32(request, "max-online-cores", out var maxCores))
        {
            candidate = candidate with { MaxOnlineCores = maxCores };
        }

        if (TryReadBoolean(request, "allow-cpu0-offline", out var allowCpu0Offline))
        {
            candidate = candidate with { AllowCpu0Offline = allowCpu0Offline };
        }

        if (TryReadInt32(request, "sample-interval-ms", out var sampleInterval))
        {
            candidate = candidate with { SampleIntervalMs = sampleInterval };
        }

        if (TryReadInt32(request, "target-utilization", out var targetUtilization))
        {
            candidate = candidate with { TargetUtilization = targetUtilization };
        }

        if (TryReadInt32(request, "idle-utilization", out var idleUtilization))
        {
            candidate = candidate with { IdleUtilization = idleUtilization };
        }

        if (TryReadInt32(request, "down-hold-ms", out var downHold))
        {
            candidate = candidate with { DownHoldMs = downHold };
        }

        if (TryReadInt32(request, "core-up-hold-ms", out var coreUpHold))
        {
            candidate = candidate with { CoreUpHoldMs = coreUpHold };
        }

        if (TryReadInt32(request, "core-down-hold-ms", out var coreDownHold))
        {
            candidate = candidate with { CoreDownHoldMs = coreDownHold };
        }

        if (TryReadInt32(request, "core-cooldown-ms", out var coreCooldown))
        {
            candidate = candidate with { CoreCooldownMs = coreCooldown };
        }

        if (TryReadInt32(request, "prediction-horizon-ms", out var predictionHorizon))
        {
            candidate = candidate with { PredictionHorizonMs = predictionHorizon };
        }

        if (TryReadDouble(request, "ewma-alpha", out var ewmaAlpha))
        {
            candidate = candidate with { EwmaAlpha = ewmaAlpha };
        }

        if (TryReadDouble(request, "trend-beta", out var trendBeta))
        {
            candidate = candidate with { TrendBeta = trendBeta };
        }

        if (TryReadInt32(request, "spike-threshold", out var spikeThreshold))
        {
            candidate = candidate with { SpikeThreshold = spikeThreshold };
        }

        if (TryReadBoolean(request, "skip-inefficient-frequencies", out var skipInefficient))
        {
            candidate = candidate with { SkipInefficientFrequencies = skipInefficient };
        }

        if (TryReadString(request, "voltage-table-microvolts", out var voltageTable))
        {
            candidate = candidate with { VoltageTableMicrovolts = voltageTable };
        }

        if (TryReadInt32(request, "on-battery-max-freq-khz", out var onBatteryMaximum))
        {
            candidate = candidate with { OnBatteryMaxFrequencyKHz = onBatteryMaximum };
        }

        var applied = _scheduler.TryApplyOptions(candidate, out var error);
        WriteResult(writer, applied, error);

        return null;
    }

    private Action? HandleCpuThermalConfigGet(JsonElement request, Utf8JsonWriter writer)
    {
        var options = _scheduler.GetOptions();
        var capabilities = _scheduler.GetThermalCapabilities();

        WriteThermalOptions(writer, options);

        WriteStringArray(writer, "thermal-zone-types", capabilities.ZoneTypes);
        WriteStringArray(writer, "thermal-policies", capabilities.AvailablePolicies);
        writer.WriteNumber("can-write-trip-temperatures", capabilities.CanWriteTripTemperatures ? 1 : 0);
        writer.WriteNumber("critical-trip-celsius", capabilities.CriticalTripCelsius ?? -1);

        return null;
    }

    private Action? HandleCpuThermalConfigSet(JsonElement request, Utf8JsonWriter writer)
    {
        var candidate = _scheduler.GetOptions();

        if (TryReadBoolean(request, "thermal-enabled", out var thermalEnabled))
        {
            candidate = candidate with { ThermalEnabled = thermalEnabled };
        }

        if (TryReadString(request, "thermal-zones", out var zones))
        {
            candidate = candidate with { ThermalZones = zones };
        }

        if (TryReadInt32(request, "thermal-interval-ms", out var interval))
        {
            candidate = candidate with { ThermalIntervalMs = interval };
        }

        if (TryReadString(request, "thermal-curve", out var curve))
        {
            candidate = candidate with { ThermalCurve = curve };
        }

        if (TryReadString(request, "thermal-core-curve", out var coreCurve))
        {
            candidate = candidate with { ThermalCoreCurve = coreCurve };
        }

        if (TryReadInt32(request, "thermal-hysteresis-celsius", out var hysteresis))
        {
            candidate = candidate with { ThermalHysteresisCelsius = hysteresis };
        }

        if (TryReadInt32(request, "thermal-emergency-celsius", out var emergency))
        {
            candidate = candidate with { ThermalEmergencyCelsius = emergency };
        }

        if (TryReadString(request, "kernel-thermal", out var kernelThermal))
        {
            if (string.Equals(kernelThermal, "Raise", StringComparison.OrdinalIgnoreCase))
            {
                candidate = candidate with { KernelThermal = KernelThermalMode.Raise };
            }
            else if (string.Equals(kernelThermal, "Keep", StringComparison.OrdinalIgnoreCase))
            {
                candidate = candidate with { KernelThermal = KernelThermalMode.Keep };
            }
            else
            {
                WriteResult(writer, false, "kernel-thermal must be Raise or Keep");
                return null;
            }
        }

        if (TryReadInt32(request, "kernel-passive-trip-celsius", out var passiveTrip))
        {
            candidate = candidate with { KernelPassiveTripCelsius = passiveTrip };
        }

        var applied = _scheduler.TryApplyOptions(candidate, out var error);
        WriteResult(writer, applied, error);

        return null;
    }

    private Action? HandleCpuSchedulerEnableSet(JsonElement request, Utf8JsonWriter writer)
    {
        if (!TryReadBoolean(request, "state", out var state))
        {
            WriteResult(writer, false, "state must be 0 or 1");
            return null;
        }

        var applied = _scheduler.TrySetEnabled(state, out var error);
        WriteResult(writer, applied, error);

        return null;
    }

    private static void WriteSchedulerOptions(Utf8JsonWriter writer, CpuSchedulerOptions options)
    {
        writer.WriteNumber("enable", options.Enabled ? 1 : 0);
        writer.WriteNumber("min-freq-khz", options.MinFrequencyKHz);
        writer.WriteNumber("max-freq-khz", options.MaxFrequencyKHz);
        writer.WriteNumber("min-online-cores", options.MinOnlineCores);
        writer.WriteNumber("max-online-cores", options.MaxOnlineCores);
        writer.WriteNumber("allow-cpu0-offline", options.AllowCpu0Offline ? 1 : 0);
        writer.WriteNumber("sample-interval-ms", options.SampleIntervalMs);
        writer.WriteNumber("target-utilization", options.TargetUtilization);
        writer.WriteNumber("idle-utilization", options.IdleUtilization);
        writer.WriteNumber("down-hold-ms", options.DownHoldMs);
        writer.WriteNumber("core-up-hold-ms", options.CoreUpHoldMs);
        writer.WriteNumber("core-down-hold-ms", options.CoreDownHoldMs);
        writer.WriteNumber("core-cooldown-ms", options.CoreCooldownMs);
        writer.WriteNumber("prediction-horizon-ms", options.PredictionHorizonMs);
        writer.WriteNumber("ewma-alpha", options.EwmaAlpha);
        writer.WriteNumber("trend-beta", options.TrendBeta);
        writer.WriteNumber("spike-threshold", options.SpikeThreshold);
        writer.WriteNumber("skip-inefficient-frequencies", options.SkipInefficientFrequencies ? 1 : 0);
        writer.WriteString("voltage-table-microvolts", options.VoltageTableMicrovolts);
        writer.WriteNumber("on-battery-max-freq-khz", options.OnBatteryMaxFrequencyKHz);
    }

    private static void WriteThermalOptions(Utf8JsonWriter writer, CpuSchedulerOptions options)
    {
        writer.WriteNumber("thermal-enabled", options.ThermalEnabled ? 1 : 0);
        writer.WriteString("thermal-zones", options.ThermalZones);
        writer.WriteNumber("thermal-interval-ms", options.ThermalIntervalMs);
        writer.WriteString("thermal-curve", options.ThermalCurve);
        writer.WriteString("thermal-core-curve", options.ThermalCoreCurve);
        writer.WriteNumber("thermal-hysteresis-celsius", options.ThermalHysteresisCelsius);
        writer.WriteNumber("thermal-emergency-celsius", options.ThermalEmergencyCelsius);
        writer.WriteString("kernel-thermal", options.KernelThermal == KernelThermalMode.Raise ? "Raise" : "Keep");
        writer.WriteNumber("kernel-passive-trip-celsius", options.KernelPassiveTripCelsius);
    }

    private void SaveUserConfig()
    {
        if (!_userConfig.Save(_userConfigPath))
        {
            _logger.LogWarning("Failed to save the user configuration to {Path}.", _userConfigPath);
        }
    }
}
