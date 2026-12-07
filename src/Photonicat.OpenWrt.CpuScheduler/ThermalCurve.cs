using System;
using System.Collections.Generic;
using System.Globalization;

namespace Photonicat.OpenWrt.CpuScheduler;

/// <summary>
/// One point of a thermal curve.
/// </summary>
/// <param name="TemperatureCelsius">Temperature at which the point applies, in degrees Celsius.</param>
/// <param name="Value">Value the curve limits at that temperature; a frequency or a core count.</param>
public readonly record struct ThermalCurvePoint(int TemperatureCelsius, int Value);

/// <summary>
/// A temperature to limit curve with hysteresis.
/// </summary>
/// <remarks>
/// The curve tightens as soon as a point is reached and relaxes only after the temperature fell
/// below the applied point by the hysteresis, which keeps the limit from flapping.
/// </remarks>
public sealed class ThermalCurve
{
    /// <summary>Highest number of points a curve may hold.</summary>
    public const int MaximumPoints = 8;

    private readonly IReadOnlyList<ThermalCurvePoint> _points;

    private ThermalCurve(IReadOnlyList<ThermalCurvePoint> points)
    {
        _points = points;
    }

    /// <summary>Gets the points of the curve in ascending temperature order.</summary>
    public IReadOnlyList<ThermalCurvePoint> Points => _points;

    /// <summary>
    /// Parses a curve in <c>celsius:value</c> form, separated by semicolons.
    /// </summary>
    /// <param name="text">Text to parse.</param>
    /// <param name="minimumValue">Lowest value the curve may hold.</param>
    /// <param name="maximumValue">Highest value the curve may hold.</param>
    /// <param name="snap">Optional function that snaps a parsed value to a supported value.</param>
    /// <param name="curve">Receives the parsed curve.</param>
    /// <param name="error">Receives the reason when the text cannot be parsed.</param>
    /// <returns><see langword="true"/> when the curve was parsed.</returns>
    public static bool TryParse(
        string? text,
        int minimumValue,
        int maximumValue,
        Func<int, int>? snap,
        out ThermalCurve? curve,
        out string? error)
    {
        curve = null;
        error = null;

        if (string.IsNullOrWhiteSpace(text))
        {
            error = "the curve is empty";
            return false;
        }

        var points = new List<ThermalCurvePoint>();

        foreach (var entry in text.Split(';', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries))
        {
            var separator = entry.IndexOf(':', StringComparison.Ordinal);

            if (separator <= 0)
            {
                error = $"the curve entry '{entry}' is not a celsius:value pair";
                return false;
            }

            if (!int.TryParse(entry[..separator], NumberStyles.Integer, CultureInfo.InvariantCulture, out var temperature) ||
                !int.TryParse(entry[(separator + 1)..], NumberStyles.Integer, CultureInfo.InvariantCulture, out var value))
            {
                error = $"the curve entry '{entry}' is not a pair of integers";
                return false;
            }

            if (temperature < 0 || temperature > 120)
            {
                error = $"the curve entry '{entry}' is outside the supported temperature range";
                return false;
            }

            var snapped = snap is null ? value : snap(value);
            var clamped = Math.Clamp(snapped, minimumValue, maximumValue);

            if (points.Count > 0)
            {
                var previous = points[^1];

                if (temperature <= previous.TemperatureCelsius)
                {
                    error = $"the curve entry '{entry}' does not raise the temperature";
                    return false;
                }

                if (clamped > previous.Value)
                {
                    error = $"the curve entry '{entry}' raises the limit above the previous point";
                    return false;
                }
            }

            points.Add(new ThermalCurvePoint(temperature, clamped));
        }

        if (points.Count == 0)
        {
            error = "the curve is empty";
            return false;
        }

        if (points.Count > MaximumPoints)
        {
            error = $"the curve holds more than {MaximumPoints} points";
            return false;
        }

        curve = new ThermalCurve(points);
        return true;
    }

    /// <summary>
    /// Resolves the index of the point that applies at a temperature.
    /// </summary>
    /// <param name="temperatureCelsius">Measured temperature in degrees Celsius.</param>
    /// <param name="hysteresisCelsius">Temperature a point must fall below before it is released.</param>
    /// <param name="currentIndex">Index that is currently applied, or minus one when no point applies.</param>
    /// <returns>The index that applies after hysteresis, or minus one when no point applies.</returns>
    public int ResolveIndex(int temperatureCelsius, int hysteresisCelsius, int currentIndex)
    {
        var target = -1;

        for (var index = 0; index < _points.Count; index++)
        {
            if (temperatureCelsius >= _points[index].TemperatureCelsius)
            {
                target = index;
                continue;
            }

            break;
        }

        var applied = Math.Clamp(currentIndex, -1, _points.Count - 1);

        if (target > applied)
        {
            return target;
        }

        if (target < applied)
        {
            var appliedTemperature = _points[applied].TemperatureCelsius;

            if (temperatureCelsius <= appliedTemperature - hysteresisCelsius)
            {
                return target;
            }
        }

        return applied;
    }

    /// <summary>
    /// Reads the value of a point.
    /// </summary>
    /// <param name="index">Index of the point, or minus one when no point applies.</param>
    /// <returns>The value of the point, or <see cref="int.MaxValue"/> when no point applies.</returns>
    public int ValueAt(int index)
    {
        if (index < 0 || index >= _points.Count)
        {
            return int.MaxValue;
        }

        return _points[index].Value;
    }
}
