using System;

namespace Photonicat.OpenWrt.Pmu.Protocol;

/// <summary>
/// CRC-16/MODBUS checksum used by the PMU protocol.
/// </summary>
/// <remarks>
/// The algorithm starts at <c>0xFFFF</c> and shifts the reflected polynomial <c>0xA001</c>
/// into the register for every set least significant bit.
/// </remarks>
public static class Crc16
{
    /// <summary>Initial value of the CRC register.</summary>
    public const ushort InitialValue = 0xFFFF;

    /// <summary>Reflected polynomial applied by the algorithm.</summary>
    public const ushort Polynomial = 0xA001;

    /// <summary>
    /// Computes the CRC-16/MODBUS checksum over the supplied bytes.
    /// </summary>
    /// <param name="data">Bytes to checksum.</param>
    /// <returns>The checksum of <paramref name="data"/>.</returns>
    public static ushort Compute(ReadOnlySpan<byte> data)
    {
        var crc = InitialValue;

        foreach (var value in data)
        {
            crc ^= value;

            for (var bit = 0; bit < 8; bit++)
            {
                if ((crc & 0x0001) != 0)
                {
                    crc = (ushort)((crc >> 1) ^ Polynomial);
                }
                else
                {
                    crc >>= 1;
                }
            }
        }

        return crc;
    }
}
