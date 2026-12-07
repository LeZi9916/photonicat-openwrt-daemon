using System;

namespace Photonicat.OpenWrt.CpuScheduler;

/// <summary>
/// The limits the thermal management applies for one control iteration.
/// </summary>
/// <param name="MaxFrequencyKHz">Highest frequency the scheduler may select, in kilohertz.</param>
/// <param name="MaxOnlineCores">Highest number of cores the scheduler may keep online.</param>
/// <param name="Emergency">Whether the emergency threshold was reached.</param>
/// <param name="Reason">Short description of what produced the limits.</param>
public readonly record struct ThermalLimit(
    int MaxFrequencyKHz,
    int MaxOnlineCores,
    bool Emergency,
    string Reason);

/// <summary>
/// Applies the thermal curves of the scheduler with hysteresis and the emergency threshold.
/// </summary>
public sealed class ThermalGovernor
{
    private readonly ThermalCurve? _frequencyCurve;
    private readonly ThermalCurve? _coreCurve;
    private readonly int _hysteresisCelsius;
    private readonly int _emergencyCelsius;
    private readonly int _minimumFrequencyKHz;
    private readonly int _maximumFrequencyKHz;
    private readonly int _maximumCores;

    private int _frequencyIndex = -1;
    private int _coreIndex = -1;

    /// <summary>
    /// Initializes a new instance of the <see cref="ThermalGovernor"/> class.
    /// </summary>
    /// <param name="frequencyCurve">Temperature to frequency curve, or <see langword="null"/> when none applies.</param>
    /// <param name="coreCurve">Temperature to core count curve, or <see langword="null"/> when none applies.</param>
    /// <param name="hysteresisCelsius">Temperature a point must fall below before it is released.</param>
    /// <param name="emergencyCelsius">Temperature that hands the throttling back to the kernel.</param>
    /// <param name="minimumFrequencyKHz">Lowest frequency the scheduler may select, in kilohertz.</param>
    /// <param name="maximumFrequencyKHz">Highest frequency the scheduler may select, in kilohertz.</param>
    /// <param name="maximumCores">Highest number of cores the scheduler may keep online.</param>
    /// <exception cref="ArgumentOutOfRangeException">Thrown when a limit is negative or inverted.</exception>
    public ThermalGovernor(
        ThermalCurve? frequencyCurve,
        ThermalCurve? coreCurve,
        int hysteresisCelsius,
        int emergencyCelsius,
        int minimumFrequencyKHz,
        int maximumFrequencyKHz,
        int maximumCores)
    {
        ArgumentOutOfRangeException.ThrowIfNegative(hysteresisCelsius);
        ArgumentOutOfRangeException.ThrowIfNegative(emergencyCelsius);
        ArgumentOutOfRangeException.ThrowIfNegative(minimumFrequencyKHz);
        ArgumentOutOfRangeException.ThrowIfLessThan(maximumFrequencyKHz, minimumFrequencyKHz);
        ArgumentOutOfRangeException.ThrowIfLessThan(maximumCores, 1);

        _frequencyCurve = frequencyCurve;
        _coreCurve = coreCurve;
        _hysteresisCelsius = hysteresisCelsius;
        _emergencyCelsius = emergencyCelsius;
        _minimumFrequencyKHz = minimumFrequencyKHz;
        _maximumFrequencyKHz = maximumFrequencyKHz;
        _maximumCores = maximumCores;
    }

    /// <summary>
    /// Forgets the applied limits so the next evaluation starts without hysteresis.
    /// </summary>
    public void Reset()
    {
        _frequencyIndex = -1;
        _coreIndex = -1;
    }

    /// <summary>
    /// Evaluates the limits for a temperature.
    /// </summary>
    /// <param name="temperatureCelsius">Measured temperature in degrees Celsius.</param>
    /// <returns>The limits that apply at that temperature.</returns>
    public ThermalLimit Evaluate(int temperatureCelsius)
    {
        _frequencyIndex = _frequencyCurve?.ResolveIndex(temperatureCelsius, _hysteresisCelsius, _frequencyIndex) ?? -1;
        _coreIndex = _coreCurve?.ResolveIndex(temperatureCelsius, _hysteresisCelsius, _coreIndex) ?? -1;

        var maxFrequency = _frequencyCurve?.ValueAt(_frequencyIndex) ?? int.MaxValue;
        var maxCores = _coreCurve?.ValueAt(_coreIndex) ?? int.MaxValue;

        maxFrequency = Math.Clamp(maxFrequency, _minimumFrequencyKHz, _maximumFrequencyKHz);
        maxCores = Math.Clamp(maxCores, 1, _maximumCores);

        if (temperatureCelsius >= _emergencyCelsius)
        {
            return new ThermalLimit(_minimumFrequencyKHz, 1, true, "emergency");
        }

        var reason = _frequencyIndex >= 0 || _coreIndex >= 0 ? "curve" : "no-limit";
        return new ThermalLimit(maxFrequency, maxCores, false, reason);
    }
}
