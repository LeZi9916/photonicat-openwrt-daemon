using System;
using System.Buffers.Binary;

namespace Photonicat.OpenWrt.Pmu.Protocol;

/// <summary>
/// Voltage thresholds configured in the PMU.
/// </summary>
/// <remarks>
/// The payload is nine little endian 16-bit values in the order below. A value of zero means
/// "leave the PMU setting alone".
/// </remarks>
public readonly struct VoltageThresholds
{
    /// <summary>Encoded length of the payload in bytes.</summary>
    public const int EncodedLength = 18;

    /// <summary>
    /// Initializes a new instance of the <see cref="VoltageThresholds"/> struct.
    /// </summary>
    /// <param name="ledHighVoltage">Battery voltage above which the LED shows the high level.</param>
    /// <param name="ledMediumVoltage">Battery voltage above which the LED shows the medium level.</param>
    /// <param name="ledLowVoltage">Battery voltage above which the LED shows the low level.</param>
    /// <param name="startupVoltage">Minimum battery voltage required to start the host.</param>
    /// <param name="chargerLimitVoltage">Charger input voltage limit.</param>
    /// <param name="shutdownVoltage">Battery voltage below which the PMU shuts the host down.</param>
    /// <param name="ledWorkLowVoltage">Battery voltage below which the LED shows the working low level.</param>
    /// <param name="chargerFastVoltage">Charger voltage above which fast charging is used.</param>
    /// <param name="batteryFullThreshold">Battery voltage treated as a full battery.</param>
    public VoltageThresholds(
        ushort ledHighVoltage,
        ushort ledMediumVoltage,
        ushort ledLowVoltage,
        ushort startupVoltage,
        ushort chargerLimitVoltage,
        ushort shutdownVoltage,
        ushort ledWorkLowVoltage,
        ushort chargerFastVoltage,
        ushort batteryFullThreshold)
    {
        LedHighVoltage = ledHighVoltage;
        LedMediumVoltage = ledMediumVoltage;
        LedLowVoltage = ledLowVoltage;
        StartupVoltage = startupVoltage;
        ChargerLimitVoltage = chargerLimitVoltage;
        ShutdownVoltage = shutdownVoltage;
        LedWorkLowVoltage = ledWorkLowVoltage;
        ChargerFastVoltage = chargerFastVoltage;
        BatteryFullThreshold = batteryFullThreshold;
    }

    /// <summary>Gets the battery voltage above which the LED shows the high level.</summary>
    public ushort LedHighVoltage { get; }

    /// <summary>Gets the battery voltage above which the LED shows the medium level.</summary>
    public ushort LedMediumVoltage { get; }

    /// <summary>Gets the battery voltage above which the LED shows the low level.</summary>
    public ushort LedLowVoltage { get; }

    /// <summary>Gets the minimum battery voltage required to start the host.</summary>
    public ushort StartupVoltage { get; }

    /// <summary>Gets the charger input voltage limit.</summary>
    public ushort ChargerLimitVoltage { get; }

    /// <summary>Gets the battery voltage below which the PMU shuts the host down.</summary>
    public ushort ShutdownVoltage { get; }

    /// <summary>Gets the battery voltage below which the LED shows the working low level.</summary>
    public ushort LedWorkLowVoltage { get; }

    /// <summary>Gets the charger voltage above which fast charging is used.</summary>
    public ushort ChargerFastVoltage { get; }

    /// <summary>Gets the battery voltage treated as a full battery.</summary>
    public ushort BatteryFullThreshold { get; }

    /// <summary>
    /// Encodes the thresholds into the supplied destination buffer.
    /// </summary>
    /// <param name="destination">Buffer that receives the encoded payload.</param>
    /// <param name="written">Receives the number of bytes written when encoding succeeds.</param>
    /// <returns><see langword="true"/> when the payload was encoded.</returns>
    public bool TryEncode(Span<byte> destination, out int written)
    {
        written = 0;

        if (destination.Length < EncodedLength)
        {
            return false;
        }

        BinaryPrimitives.WriteUInt16LittleEndian(destination[..2], LedHighVoltage);
        BinaryPrimitives.WriteUInt16LittleEndian(destination.Slice(2, 2), LedMediumVoltage);
        BinaryPrimitives.WriteUInt16LittleEndian(destination.Slice(4, 2), LedLowVoltage);
        BinaryPrimitives.WriteUInt16LittleEndian(destination.Slice(6, 2), StartupVoltage);
        BinaryPrimitives.WriteUInt16LittleEndian(destination.Slice(8, 2), ChargerLimitVoltage);
        BinaryPrimitives.WriteUInt16LittleEndian(destination.Slice(10, 2), ShutdownVoltage);
        BinaryPrimitives.WriteUInt16LittleEndian(destination.Slice(12, 2), LedWorkLowVoltage);
        BinaryPrimitives.WriteUInt16LittleEndian(destination.Slice(14, 2), ChargerFastVoltage);
        BinaryPrimitives.WriteUInt16LittleEndian(destination.Slice(16, 2), BatteryFullThreshold);

        written = EncodedLength;
        return true;
    }

    /// <summary>
    /// Decodes the thresholds from the supplied source buffer.
    /// </summary>
    /// <param name="source">Buffer holding the encoded payload.</param>
    /// <param name="thresholds">Receives the decoded thresholds when decoding succeeds.</param>
    /// <returns><see langword="true"/> when the buffer holds a complete payload.</returns>
    public static bool TryDecode(ReadOnlySpan<byte> source, out VoltageThresholds thresholds)
    {
        thresholds = default;

        if (source.Length < EncodedLength)
        {
            return false;
        }

        thresholds = new VoltageThresholds(
            BinaryPrimitives.ReadUInt16LittleEndian(source[..2]),
            BinaryPrimitives.ReadUInt16LittleEndian(source.Slice(2, 2)),
            BinaryPrimitives.ReadUInt16LittleEndian(source.Slice(4, 2)),
            BinaryPrimitives.ReadUInt16LittleEndian(source.Slice(6, 2)),
            BinaryPrimitives.ReadUInt16LittleEndian(source.Slice(8, 2)),
            BinaryPrimitives.ReadUInt16LittleEndian(source.Slice(10, 2)),
            BinaryPrimitives.ReadUInt16LittleEndian(source.Slice(12, 2)),
            BinaryPrimitives.ReadUInt16LittleEndian(source.Slice(14, 2)),
            BinaryPrimitives.ReadUInt16LittleEndian(source.Slice(16, 2)));

        return true;
    }
}
