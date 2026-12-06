using System;

namespace Photonicat.OpenWrt.Config;

/// <summary>
/// One entry of the host side power schedule.
/// </summary>
/// <remarks>
/// Times are stored in UTC. An entry with <see cref="Action"/> set schedules a power-on event and
/// is forwarded to the PMU; an entry without it schedules a shutdown that the daemon evaluates.
/// </remarks>
public sealed class PowerScheduleEntry
{
    /// <summary>Gets a value indicating whether the entry is active.</summary>
    public bool Enabled { get; init; }

    /// <summary>Gets a value indicating whether the entry powers the device on.</summary>
    public bool Action { get; init; }

    /// <summary>Gets the fields that take part in the time comparison.</summary>
    public ScheduleEnableBits EnableBits { get; init; }

    /// <summary>Gets the year of the event in UTC.</summary>
    public short Year { get; init; }

    /// <summary>Gets the month of the event in UTC.</summary>
    public byte Month { get; init; }

    /// <summary>Gets the day of month of the event in UTC.</summary>
    public byte Day { get; init; }

    /// <summary>Gets the hour of the event in UTC.</summary>
    public byte Hour { get; init; }

    /// <summary>Gets the minute of the event in UTC.</summary>
    public byte Minute { get; init; }

    /// <summary>Gets the bit mask of weekdays, where bit 0 is Sunday.</summary>
    public byte DayOfWeekBits { get; init; }
}
