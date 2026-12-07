using System;
using System.Collections.Generic;
using System.Globalization;

namespace Photonicat.OpenWrt.CpuScheduler;

/// <summary>
/// Derives the frequency candidates of the scheduler from the operating points of the device.
/// </summary>
/// <remarks>
/// Energy per instruction grows with the square of the supply voltage, so the highest frequency
/// that still runs at the lowest known voltage is the efficiency knee. Every step above the knee
/// costs more energy per instruction than it returns in throughput, which is why the scheduler
/// jumps from the knee straight to the maximum when more throughput is needed.
/// </remarks>
public static class EfficiencyModel
{
    /// <summary>
    /// Computes the efficiency knee of a set of operating points.
    /// </summary>
    /// <param name="opPoints">Operating points of the device.</param>
    /// <returns>
    /// The highest frequency that runs at the lowest known voltage, or the highest frequency when no
    /// voltage is known.
    /// </returns>
    /// <exception cref="ArgumentNullException">Thrown when <paramref name="opPoints"/> is <see langword="null"/>.</exception>
    public static int ComputeSweetSpot(IReadOnlyList<OpPoint> opPoints)
    {
        ArgumentNullException.ThrowIfNull(opPoints);

        var highest = 0;
        var lowestVoltage = int.MaxValue;

        foreach (var point in opPoints)
        {
            if (point.FrequencyKHz > highest)
            {
                highest = point.FrequencyKHz;
            }

            if (point.VoltageMicrovolts > 0 && point.VoltageMicrovolts < lowestVoltage)
            {
                lowestVoltage = point.VoltageMicrovolts;
            }
        }

        if (lowestVoltage == int.MaxValue)
        {
            return highest;
        }

        var knee = 0;

        foreach (var point in opPoints)
        {
            if (point.VoltageMicrovolts == lowestVoltage && point.FrequencyKHz > knee)
            {
                knee = point.FrequencyKHz;
            }
        }

        return knee;
    }

    /// <summary>
    /// Selects the frequencies the scheduler may use.
    /// </summary>
    /// <param name="opPoints">Operating points of the device.</param>
    /// <param name="minimumFrequencyKHz">Lowest frequency the configuration allows, in kilohertz.</param>
    /// <param name="maximumFrequencyKHz">Highest frequency the configuration allows, in kilohertz.</param>
    /// <param name="skipInefficient">
    /// When <see langword="true"/>, only the lowest frequency, the efficiency knee and the highest
    /// frequency are kept; otherwise every frequency in range is kept.
    /// </param>
    /// <returns>The selected frequencies in ascending order.</returns>
    /// <exception cref="ArgumentNullException">Thrown when <paramref name="opPoints"/> is <see langword="null"/>.</exception>
    public static IReadOnlyList<int> SelectCandidateFrequencies(
        IReadOnlyList<OpPoint> opPoints,
        int minimumFrequencyKHz,
        int maximumFrequencyKHz,
        bool skipInefficient)
    {
        ArgumentNullException.ThrowIfNull(opPoints);

        var inRange = new List<int>();

        foreach (var point in opPoints)
        {
            if (point.FrequencyKHz >= minimumFrequencyKHz && point.FrequencyKHz <= maximumFrequencyKHz)
            {
                inRange.Add(point.FrequencyKHz);
            }
        }

        inRange.Sort();

        if (inRange.Count == 0)
        {
            return [];
        }

        if (!skipInefficient)
        {
            return inRange;
        }

        var knee = ComputeSweetSpot(opPoints);
        var selected = new SortedSet<int>
        {
            inRange[0],
            inRange[^1],
        };

        foreach (var frequency in inRange)
        {
            if (frequency == knee)
            {
                selected.Add(frequency);
            }
        }

        var result = new List<int>(selected);
        return result;
    }

    /// <summary>
    /// Parses a voltage table in <c>frequencyHz:microvolts</c> form.
    /// </summary>
    /// <param name="text">Text to parse; may be <see langword="null"/> or empty.</param>
    /// <param name="voltages">Receives the parsed voltages keyed by frequency in kilohertz.</param>
    /// <param name="error">Receives the reason when the text cannot be parsed.</param>
    /// <returns><see langword="true"/> when the table was parsed.</returns>
    public static bool TryParseVoltageTable(
        string? text,
        out IReadOnlyDictionary<int, int> voltages,
        out string? error)
    {
        voltages = new Dictionary<int, int>();
        error = null;

        if (string.IsNullOrWhiteSpace(text))
        {
            return true;
        }

        var parsed = new Dictionary<int, int>();

        foreach (var entry in text.Split(';', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries))
        {
            var separator = entry.IndexOf(':', StringComparison.Ordinal);

            if (separator <= 0)
            {
                error = $"the voltage entry '{entry}' is not a frequency:microvolts pair";
                return false;
            }

            if (!long.TryParse(entry[..separator], NumberStyles.Integer, CultureInfo.InvariantCulture, out var hertz) ||
                !int.TryParse(entry[(separator + 1)..], NumberStyles.Integer, CultureInfo.InvariantCulture, out var microvolts) ||
                hertz <= 0 ||
                microvolts <= 0)
            {
                error = $"the voltage entry '{entry}' is not a positive frequency:microvolts pair";
                return false;
            }

            parsed[(int)(hertz / 1000)] = microvolts;
        }

        voltages = parsed;
        return true;
    }

    /// <summary>
    /// Applies a voltage table to a set of operating points.
    /// </summary>
    /// <param name="opPoints">Operating points of the device.</param>
    /// <param name="voltages">Voltages keyed by frequency in kilohertz.</param>
    /// <returns>The operating points with the supplied voltages applied.</returns>
    /// <exception cref="ArgumentNullException">Thrown when an argument is <see langword="null"/>.</exception>
    public static IReadOnlyList<OpPoint> ApplyVoltages(
        IReadOnlyList<OpPoint> opPoints,
        IReadOnlyDictionary<int, int> voltages)
    {
        ArgumentNullException.ThrowIfNull(opPoints);
        ArgumentNullException.ThrowIfNull(voltages);

        var result = new List<OpPoint>(opPoints.Count);

        foreach (var point in opPoints)
        {
            result.Add(voltages.TryGetValue(point.FrequencyKHz, out var microvolts) && microvolts > 0
                ? point with { VoltageMicrovolts = microvolts }
                : point);
        }

        return result;
    }
}
