using System;

namespace Photonicat.OpenWrt.Pmu.Protocol;

/// <summary>
/// Voltage curve used to derive the battery percentage from the battery voltage.
/// </summary>
/// <remarks>
/// A table holds eleven strictly decreasing voltages. Entry zero corresponds to 100 percent and
/// entry ten to 0 percent; values in between are interpolated linearly in ten percent steps.
/// </remarks>
public sealed class BatteryTable
{
    /// <summary>Number of entries a table must provide.</summary>
    public const int EntryCount = 11;

    private readonly ushort[] _entries;

    private BatteryTable(ushort[] entries)
    {
        _entries = entries;
    }

    /// <summary>Gets the built-in discharge curve used when no modem is drawing 5G power.</summary>
    public static BatteryTable DefaultDischarge { get; } = Create(
        [4200, 4060, 3980, 3920, 3870, 3820, 3790, 3770, 3740, 3680, 3450]);

    /// <summary>Gets the built-in discharge curve used while a 5G modem is drawing power.</summary>
    public static BatteryTable DefaultDischarge5G { get; } = Create(
        [4200, 4060, 3980, 3920, 3870, 3820, 3790, 3770, 3740, 3680, 3600]);

    /// <summary>Gets the built-in charge curve.</summary>
    public static BatteryTable DefaultCharge { get; } = Create(
        [4200, 4150, 4100, 4050, 4000, 3950, 3900, 3850, 3800, 3750, 3700]);

    /// <summary>Gets the entry at the supplied index.</summary>
    /// <param name="index">Zero based index of the entry.</param>
    /// <returns>The voltage stored at <paramref name="index"/>.</returns>
    public ushort this[int index] => _entries[index];

    /// <summary>Gets the entries of the table.</summary>
    public ReadOnlySpan<ushort> Entries => _entries;

    /// <summary>
    /// Determines whether the supplied values form a usable table.
    /// </summary>
    /// <param name="entries">Candidate values; only the first <see cref="EntryCount"/> are inspected.</param>
    /// <returns><see langword="true"/> when the values are long enough and strictly decreasing.</returns>
    public static bool IsValid(ReadOnlySpan<ushort> entries)
    {
        if (entries.Length < EntryCount)
        {
            return false;
        }

        for (var index = 0; index < EntryCount - 1; index++)
        {
            if (entries[index] <= entries[index + 1])
            {
                return false;
            }
        }

        return true;
    }

    /// <summary>
    /// Creates a table from the supplied values.
    /// </summary>
    /// <param name="entries">Values of the table; only the first <see cref="EntryCount"/> are used.</param>
    /// <returns>The created table.</returns>
    /// <exception cref="ArgumentException">Thrown when the values do not form a usable table.</exception>
    public static BatteryTable Create(ReadOnlySpan<ushort> entries)
    {
        if (!TryCreate(entries, out var table))
        {
            throw new ArgumentException("A battery table needs eleven strictly decreasing voltages.", nameof(entries));
        }

        return table;
    }

    /// <summary>
    /// Attempts to create a table from the supplied values.
    /// </summary>
    /// <param name="entries">Values of the table; only the first <see cref="EntryCount"/> are used.</param>
    /// <param name="table">Receives the created table when the values are usable.</param>
    /// <returns><see langword="true"/> when the table was created.</returns>
    public static bool TryCreate(ReadOnlySpan<ushort> entries, out BatteryTable table)
    {
        table = null!;

        if (!IsValid(entries))
        {
            return false;
        }

        table = new BatteryTable(entries[..EntryCount].ToArray());
        return true;
    }
}
