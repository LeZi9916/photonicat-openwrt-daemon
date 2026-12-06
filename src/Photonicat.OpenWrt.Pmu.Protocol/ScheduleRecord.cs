using System;
using System.Buffers.Binary;

namespace Photonicat.OpenWrt.Pmu.Protocol;

/// <summary>
/// A single scheduled power-on record of the PMU schedule payload.
/// </summary>
/// <remarks>
/// The record occupies eight bytes: a little endian year, then month, day, hour, minute,
/// day-of-week bits and enable bits. Times are expressed in UTC.
/// </remarks>
public readonly struct ScheduleRecord
{
    /// <summary>Encoded length of a single record in bytes.</summary>
    public const int EncodedLength = 8;

    /// <summary>
    /// Initializes a new instance of the <see cref="ScheduleRecord"/> struct.
    /// </summary>
    /// <param name="year">Year of the event.</param>
    /// <param name="month">Month of the event.</param>
    /// <param name="day">Day of month of the event.</param>
    /// <param name="hour">Hour of the event.</param>
    /// <param name="minute">Minute of the event.</param>
    /// <param name="dayOfWeekBits">Bit mask of weekdays, bit 0 is Sunday.</param>
    /// <param name="enableBits">Bit mask of the fields that take part in the comparison.</param>
    public ScheduleRecord(ushort year, byte month, byte day, byte hour, byte minute, byte dayOfWeekBits, byte enableBits)
    {
        Year = year;
        Month = month;
        Day = day;
        Hour = hour;
        Minute = minute;
        DayOfWeekBits = dayOfWeekBits;
        EnableBits = enableBits;
    }

    /// <summary>Gets the year of the event.</summary>
    public ushort Year { get; }

    /// <summary>Gets the month of the event.</summary>
    public byte Month { get; }

    /// <summary>Gets the day of month of the event.</summary>
    public byte Day { get; }

    /// <summary>Gets the hour of the event.</summary>
    public byte Hour { get; }

    /// <summary>Gets the minute of the event.</summary>
    public byte Minute { get; }

    /// <summary>Gets the bit mask of weekdays, where bit 0 is Sunday.</summary>
    public byte DayOfWeekBits { get; }

    /// <summary>Gets the bit mask of fields that take part in the comparison.</summary>
    public byte EnableBits { get; }

    /// <summary>
    /// Encodes the record into the supplied destination buffer.
    /// </summary>
    /// <param name="destination">Buffer that receives the encoded record.</param>
    /// <param name="written">Receives the number of bytes written when encoding succeeds.</param>
    /// <returns><see langword="true"/> when the record was encoded.</returns>
    public bool TryEncode(Span<byte> destination, out int written)
    {
        written = 0;

        if (destination.Length < EncodedLength)
        {
            return false;
        }

        BinaryPrimitives.WriteUInt16LittleEndian(destination[..2], Year);
        destination[2] = Month;
        destination[3] = Day;
        destination[4] = Hour;
        destination[5] = Minute;
        destination[6] = DayOfWeekBits;
        destination[7] = EnableBits;

        written = EncodedLength;
        return true;
    }

    /// <summary>
    /// Decodes a record from the supplied source buffer.
    /// </summary>
    /// <param name="source">Buffer holding the encoded record.</param>
    /// <param name="record">Receives the decoded record when decoding succeeds.</param>
    /// <returns><see langword="true"/> when the buffer holds a complete record.</returns>
    public static bool TryDecode(ReadOnlySpan<byte> source, out ScheduleRecord record)
    {
        record = default;

        if (source.Length < EncodedLength)
        {
            return false;
        }

        record = new ScheduleRecord(
            BinaryPrimitives.ReadUInt16LittleEndian(source[..2]),
            source[2],
            source[3],
            source[4],
            source[5],
            source[6],
            source[7]);

        return true;
    }
}
