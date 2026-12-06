using System;
using System.Buffers.Binary;

namespace Photonicat.OpenWrt.Pmu.Protocol;

/// <summary>
/// Payload of the periodic status report sent by the PMU.
/// </summary>
/// <remarks>
/// All multi-byte fields are little endian. Payloads shorter than
/// <see cref="LengthWithExtendedFields"/> do not carry the RTC status and the board temperature.
/// The report never contains a state of charge, so the host derives the battery percentage from
/// the battery voltage.
/// </remarks>
public readonly struct StatusReport
{
    /// <summary>Minimum payload length of a status report.</summary>
    public const int MinimumLength = 16;

    /// <summary>Payload length from which the RTC status and board temperature are present.</summary>
    public const int LengthWithExtendedFields = 18;

    /// <summary>Offset subtracted from the raw board temperature to obtain degrees Celsius.</summary>
    public const int TemperatureOffset = 40;

    private StatusReport(
        ushort batteryVoltageMillivolts,
        ushort chargerVoltageMillivolts,
        ushort gpioInput,
        ushort gpioOutput,
        ushort year,
        byte month,
        byte day,
        byte hour,
        byte minute,
        byte second,
        bool hasExtendedFields,
        byte rtcStatus,
        byte boardTemperatureRaw)
    {
        BatteryVoltageMillivolts = batteryVoltageMillivolts;
        ChargerVoltageMillivolts = chargerVoltageMillivolts;
        GpioInput = gpioInput;
        GpioOutput = gpioOutput;
        Year = year;
        Month = month;
        Day = day;
        Hour = hour;
        Minute = minute;
        Second = second;
        HasExtendedFields = hasExtendedFields;
        RtcStatus = rtcStatus;
        BoardTemperatureRaw = boardTemperatureRaw;
    }

    /// <summary>Gets the battery voltage in millivolts.</summary>
    public ushort BatteryVoltageMillivolts { get; }

    /// <summary>Gets the charger voltage in millivolts.</summary>
    public ushort ChargerVoltageMillivolts { get; }

    /// <summary>Gets the raw GPIO input state reported by the PMU.</summary>
    public ushort GpioInput { get; }

    /// <summary>Gets the raw GPIO output state reported by the PMU.</summary>
    public ushort GpioOutput { get; }

    /// <summary>Gets the year of the PMU wall clock.</summary>
    public ushort Year { get; }

    /// <summary>Gets the month of the PMU wall clock.</summary>
    public byte Month { get; }

    /// <summary>Gets the day of month of the PMU wall clock.</summary>
    public byte Day { get; }

    /// <summary>Gets the hour of the PMU wall clock.</summary>
    public byte Hour { get; }

    /// <summary>Gets the minute of the PMU wall clock.</summary>
    public byte Minute { get; }

    /// <summary>Gets the second of the PMU wall clock.</summary>
    public byte Second { get; }

    /// <summary>Gets a value indicating whether the RTC status and board temperature are present.</summary>
    public bool HasExtendedFields { get; }

    /// <summary>Gets the RTC status byte; only meaningful when <see cref="HasExtendedFields"/> is set.</summary>
    public byte RtcStatus { get; }

    /// <summary>Gets the raw board temperature; only meaningful when <see cref="HasExtendedFields"/> is set.</summary>
    public byte BoardTemperatureRaw { get; }

    /// <summary>Gets the board temperature in degrees Celsius.</summary>
    public int BoardTemperatureCelsius => BoardTemperatureRaw - TemperatureOffset;

    /// <summary>
    /// Parses a status report payload.
    /// </summary>
    /// <param name="payload">Payload bytes of the status report frame.</param>
    /// <param name="report">Receives the parsed report when parsing succeeds.</param>
    /// <returns><see langword="true"/> when the payload is long enough to be a status report.</returns>
    public static bool TryParse(ReadOnlySpan<byte> payload, out StatusReport report)
    {
        report = default;

        if (payload.Length < MinimumLength)
        {
            return false;
        }

        var hasExtendedFields = payload.Length >= LengthWithExtendedFields;

        report = new StatusReport(
            BinaryPrimitives.ReadUInt16LittleEndian(payload[..2]),
            BinaryPrimitives.ReadUInt16LittleEndian(payload.Slice(2, 2)),
            BinaryPrimitives.ReadUInt16LittleEndian(payload.Slice(4, 2)),
            BinaryPrimitives.ReadUInt16LittleEndian(payload.Slice(6, 2)),
            BinaryPrimitives.ReadUInt16LittleEndian(payload.Slice(8, 2)),
            payload[10],
            payload[11],
            payload[12],
            payload[13],
            payload[14],
            hasExtendedFields,
            hasExtendedFields ? payload[16] : (byte)0,
            hasExtendedFields ? payload[17] : (byte)0);

        return true;
    }
}
