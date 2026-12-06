using System;

namespace Photonicat.OpenWrt.Config;

/// <summary>
/// Fields of a power schedule entry that take part in the time comparison.
/// </summary>
[Flags]
public enum ScheduleEnableBits : byte
{
    /// <summary>No field takes part in the comparison.</summary>
    None = 0,

    /// <summary>The year must match.</summary>
    Year = 1 << 0,

    /// <summary>The month must match.</summary>
    Month = 1 << 1,

    /// <summary>The day of month must match.</summary>
    Day = 1 << 2,

    /// <summary>The hour must match.</summary>
    Hour = 1 << 3,

    /// <summary>The minute must match.</summary>
    Minute = 1 << 4,

    /// <summary>The day of week must match.</summary>
    DayOfWeek = 1 << 5,
}
