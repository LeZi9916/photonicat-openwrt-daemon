using System;
using System.Buffers;
using System.Collections.Generic;
using System.Text.Json;

namespace Photonicat.OpenWrt.Rpcd;

/// <summary>
/// Blob message type numbers used in rpcd plugin signatures.
/// </summary>
/// <remarks>
/// The numbers follow the libubox <c>blobmsg.h</c> enumeration and must be verified against the
/// rpcd version installed on the target before the plugin is deployed.
/// </remarks>
public static class BlobMessageTypes
{
    /// <summary>Array type.</summary>
    public const int Array = 1;

    /// <summary>Table type.</summary>
    public const int Table = 2;

    /// <summary>String type.</summary>
    public const int String = 3;

    /// <summary>Signed 64 bit integer type.</summary>
    public const int Int64 = 4;

    /// <summary>Signed 32 bit integer type.</summary>
    public const int Int32 = 5;

    /// <summary>Signed 16 bit integer type.</summary>
    public const int Int16 = 6;

    /// <summary>Signed 8 bit integer type.</summary>
    public const int Int8 = 7;

    /// <summary>Double type.</summary>
    public const int Double = 8;
}

/// <summary>
/// One argument of an rpcd method.
/// </summary>
/// <param name="UbusName">Argument name used by ubus and LuCI.</param>
/// <param name="SocketName">Argument name used by the control socket protocol.</param>
/// <param name="BlobType">Blob message type number of the argument.</param>
public readonly record struct RpcdArgument(string UbusName, string SocketName, int BlobType);

/// <summary>
/// One method exposed by the rpcd plugin.
/// </summary>
/// <param name="Name">Method name on the ubus object.</param>
/// <param name="Command">Control socket command the method maps to.</param>
/// <param name="Arguments">Arguments the method accepts.</param>
public sealed record RpcdMethod(string Name, string Command, IReadOnlyList<RpcdArgument> Arguments);

/// <summary>
/// Maps the ubus methods of the plugin to control socket commands.
/// </summary>
public static class RpcdMethodCatalog
{
    private static readonly Dictionary<string, string> s_scheduleElementNames = new(StringComparer.Ordinal)
    {
        ["enable_bits"] = "enable-bits",
        ["dow_bits"] = "dow-bits",
    };

    private static readonly IReadOnlyList<RpcdMethod> s_methods =
    [
        new RpcdMethod("pmu_status", "pmu-status", []),
        new RpcdMethod("pmu_fw_version_get", "pmu-fw-version-get", []),
        new RpcdMethod("schedule_power_event_get", "schedule-power-event-get", []),
        new RpcdMethod(
            "schedule_power_event_set",
            "schedule-power-event-set",
            [new RpcdArgument("event_list", "event-list", BlobMessageTypes.Array)]),
        new RpcdMethod("charger_on_auto_start_get", "charger-on-auto-start-get", []),
        new RpcdMethod(
            "charger_on_auto_start_set",
            "charger-on-auto-start-set",
            [
                new RpcdArgument("state", "state", BlobMessageTypes.Int32),
                new RpcdArgument("timeout", "timeout", BlobMessageTypes.Int32),
            ]),
        new RpcdMethod(
            "net_status_led_set",
            "net-status-led-set",
            [
                new RpcdArgument("on_time", "on-time", BlobMessageTypes.Int32),
                new RpcdArgument("off_time", "off-time", BlobMessageTypes.Int32),
                new RpcdArgument("repeat", "repeat", BlobMessageTypes.Int32),
            ]),
        new RpcdMethod("cpu_scheduler_status_get", "cpu-scheduler-status-get", []),
        new RpcdMethod("cpu_scheduler_config_get", "cpu-scheduler-config-get", []),
        new RpcdMethod(
            "cpu_scheduler_config_set",
            "cpu-scheduler-config-set",
            [
                new RpcdArgument("min_freq_khz", "min-freq-khz", BlobMessageTypes.Int32),
                new RpcdArgument("max_freq_khz", "max-freq-khz", BlobMessageTypes.Int32),
                new RpcdArgument("min_online_cores", "min-online-cores", BlobMessageTypes.Int32),
                new RpcdArgument("max_online_cores", "max-online-cores", BlobMessageTypes.Int32),
                new RpcdArgument("allow_cpu0_offline", "allow-cpu0-offline", BlobMessageTypes.Int32),
                new RpcdArgument("sample_interval_ms", "sample-interval-ms", BlobMessageTypes.Int32),
                new RpcdArgument("target_utilization", "target-utilization", BlobMessageTypes.Int32),
                new RpcdArgument("idle_utilization", "idle-utilization", BlobMessageTypes.Int32),
                new RpcdArgument("down_hold_ms", "down-hold-ms", BlobMessageTypes.Int32),
                new RpcdArgument("core_up_hold_ms", "core-up-hold-ms", BlobMessageTypes.Int32),
                new RpcdArgument("core_down_hold_ms", "core-down-hold-ms", BlobMessageTypes.Int32),
                new RpcdArgument("core_cooldown_ms", "core-cooldown-ms", BlobMessageTypes.Int32),
                new RpcdArgument("prediction_horizon_ms", "prediction-horizon-ms", BlobMessageTypes.Int32),
                new RpcdArgument("ewma_alpha", "ewma-alpha", BlobMessageTypes.Double),
                new RpcdArgument("trend_beta", "trend-beta", BlobMessageTypes.Double),
                new RpcdArgument("spike_threshold", "spike-threshold", BlobMessageTypes.Int32),
                new RpcdArgument("skip_inefficient_frequencies", "skip-inefficient-frequencies", BlobMessageTypes.Int32),
                new RpcdArgument("voltage_table_microvolts", "voltage-table-microvolts", BlobMessageTypes.String),
                new RpcdArgument("on_battery_max_freq_khz", "on-battery-max-freq-khz", BlobMessageTypes.Int32),
            ]),
        new RpcdMethod("cpu_thermal_config_get", "cpu-thermal-config-get", []),
        new RpcdMethod(
            "cpu_thermal_config_set",
            "cpu-thermal-config-set",
            [
                new RpcdArgument("thermal_enabled", "thermal-enabled", BlobMessageTypes.Int32),
                new RpcdArgument("thermal_zones", "thermal-zones", BlobMessageTypes.String),
                new RpcdArgument("thermal_interval_ms", "thermal-interval-ms", BlobMessageTypes.Int32),
                new RpcdArgument("thermal_curve", "thermal-curve", BlobMessageTypes.String),
                new RpcdArgument("thermal_core_curve", "thermal-core-curve", BlobMessageTypes.String),
                new RpcdArgument("thermal_hysteresis_celsius", "thermal-hysteresis-celsius", BlobMessageTypes.Int32),
                new RpcdArgument("thermal_emergency_celsius", "thermal-emergency-celsius", BlobMessageTypes.Int32),
                new RpcdArgument("kernel_thermal", "kernel-thermal", BlobMessageTypes.String),
                new RpcdArgument("kernel_passive_trip_celsius", "kernel-passive-trip-celsius", BlobMessageTypes.Int32),
            ]),
        new RpcdMethod(
            "cpu_scheduler_enable_set",
            "cpu-scheduler-enable-set",
            [new RpcdArgument("state", "state", BlobMessageTypes.Int32)]),
    ];

    /// <summary>Gets the methods the plugin exposes.</summary>
    public static IReadOnlyList<RpcdMethod> Methods => s_methods;

    /// <summary>
    /// Renders the method signatures that rpcd reads from the <c>list</c> invocation.
    /// </summary>
    /// <returns>The signature document as JSON text.</returns>
    public static string CreateSignatureJson()
    {
        var buffer = new ArrayBufferWriter<byte>();

        using (var writer = new Utf8JsonWriter(buffer))
        {
            writer.WriteStartObject();

            foreach (var method in s_methods)
            {
                writer.WriteStartObject(method.Name);

                foreach (var argument in method.Arguments)
                {
                    writer.WriteNumber(argument.UbusName, argument.BlobType);
                }

                writer.WriteEndObject();
            }

            writer.WriteEndObject();
        }

        return System.Text.Encoding.UTF8.GetString(buffer.WrittenSpan);
    }

    /// <summary>
    /// Builds the control socket request for a method call.
    /// </summary>
    /// <param name="methodName">Method name passed by rpcd.</param>
    /// <param name="arguments">Arguments rpcd wrote to standard input; may be undefined.</param>
    /// <param name="request">Receives the UTF-8 encoded request without the terminator.</param>
    /// <returns><see langword="true"/> when the method is known.</returns>
    public static bool TryBuildRequest(string methodName, JsonElement arguments, out byte[] request)
    {
        request = [];

        RpcdMethod? method = null;

        foreach (var candidate in s_methods)
        {
            if (string.Equals(candidate.Name, methodName, StringComparison.Ordinal))
            {
                method = candidate;
                break;
            }
        }

        if (method is null)
        {
            return false;
        }

        var buffer = new ArrayBufferWriter<byte>();

        using (var writer = new Utf8JsonWriter(buffer))
        {
            writer.WriteStartObject();
            writer.WriteString("command", method.Command);

            foreach (var argument in method.Arguments)
            {
                if (arguments.ValueKind != JsonValueKind.Object ||
                    !arguments.TryGetProperty(argument.UbusName, out var value))
                {
                    continue;
                }

                if (argument.BlobType == BlobMessageTypes.Array)
                {
                    writer.WriteStartArray(argument.SocketName);

                    if (value.ValueKind == JsonValueKind.Array)
                    {
                        foreach (var element in value.EnumerateArray())
                        {
                            WriteScheduleElement(writer, element);
                        }
                    }

                    writer.WriteEndArray();
                    continue;
                }

                writer.WritePropertyName(argument.SocketName);
                value.WriteTo(writer);
            }

            writer.WriteEndObject();
        }

        request = buffer.WrittenSpan.ToArray();
        return true;
    }

    private static void WriteScheduleElement(Utf8JsonWriter writer, JsonElement element)
    {
        writer.WriteStartObject();

        if (element.ValueKind == JsonValueKind.Object)
        {
            foreach (var property in element.EnumerateObject())
            {
                var name = s_scheduleElementNames.TryGetValue(property.Name, out var mapped) ? mapped : property.Name;
                writer.WritePropertyName(name);
                property.Value.WriteTo(writer);
            }
        }

        writer.WriteEndObject();
    }
}
