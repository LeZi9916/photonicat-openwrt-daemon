using Microsoft.Extensions.Logging;
using Photonicat.OpenWrt.Config;
using Photonicat.OpenWrt.Pmu;
using Photonicat.OpenWrt.Pmu.Protocol;
using System;
using System.Collections.Generic;
using System.Text.Json;

namespace Photonicat.OpenWrt.Control;

/// <summary>
/// Implements the control commands of the baseline daemon plus the network status LED command.
/// </summary>
/// <remarks>
/// Every response starts with the echoed <c>command</c> and <c>code</c> fields; the handlers in
/// this class only add the command specific fields. Commands that change state return a deferred
/// action so that the response is written before the side effects run, like the baseline does.
/// </remarks>
public sealed class ControlCommandDispatcher : IControlCommandDispatcher
{
    private const int MaximumEventsPerAction = 6;

    private static readonly DateTimeOffset s_fallbackUtc = new(2000, 1, 1, 0, 0, 0, TimeSpan.Zero);

    private readonly IPmuManager _pmu;
    private readonly UserConfig _userConfig;
    private readonly string _userConfigPath;
    private readonly ILogger<ControlCommandDispatcher> _logger;
    private readonly Dictionary<string, ControlCommandHandler> _handlers;

    /// <summary>
    /// Initializes a new instance of the <see cref="ControlCommandDispatcher"/> class.
    /// </summary>
    /// <param name="pmu">PMU manager the commands operate on.</param>
    /// <param name="userConfig">User configuration the commands read and write.</param>
    /// <param name="userConfigPath">Path the user configuration is saved to.</param>
    /// <param name="logger">Logger used for diagnostics.</param>
    /// <exception cref="ArgumentNullException">Thrown when one of the arguments is <see langword="null"/>.</exception>
    public ControlCommandDispatcher(
        IPmuManager pmu,
        UserConfig userConfig,
        string userConfigPath,
        ILogger<ControlCommandDispatcher> logger)
    {
        ArgumentNullException.ThrowIfNull(pmu);
        ArgumentNullException.ThrowIfNull(userConfig);
        ArgumentNullException.ThrowIfNull(logger);

        _pmu = pmu;
        _userConfig = userConfig;
        _userConfigPath = userConfigPath;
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

    private void SaveUserConfig()
    {
        if (!_userConfig.Save(_userConfigPath))
        {
            _logger.LogWarning("Failed to save the user configuration to {Path}.", _userConfigPath);
        }
    }
}
