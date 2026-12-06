using System;

namespace Photonicat.OpenWrt.Pmu.Protocol;

/// <summary>
/// Builds the payload of the scheduled power-on command.
/// </summary>
public static class ScheduleStartupPayload
{
    /// <summary>Maximum number of records the PMU accepts.</summary>
    public const int MaximumRecords = 6;

    /// <summary>Maximum payload length in bytes.</summary>
    public const int MaximumLength = MaximumRecords * ScheduleRecord.EncodedLength;

    /// <summary>
    /// Encodes up to <see cref="MaximumRecords"/> records into the supplied buffer.
    /// </summary>
    /// <param name="destination">Buffer that receives the encoded payload.</param>
    /// <param name="records">Records to encode; surplus records are ignored.</param>
    /// <returns>
    /// The number of bytes written. A return value of zero produces an empty payload, which the
    /// PMU interprets as "clear the schedule".
    /// </returns>
    /// <exception cref="ArgumentException">Thrown when <paramref name="destination"/> is too small.</exception>
    public static int Encode(Span<byte> destination, ReadOnlySpan<ScheduleRecord> records)
    {
        if (destination.Length < MaximumLength)
        {
            throw new ArgumentException("The destination buffer must hold the maximum payload length.", nameof(destination));
        }

        var written = 0;
        var count = Math.Min(records.Length, MaximumRecords);

        for (var index = 0; index < count; index++)
        {
            if (!records[index].TryEncode(destination[written..], out var recordLength))
            {
                break;
            }

            written += recordLength;
        }

        return written;
    }
}
