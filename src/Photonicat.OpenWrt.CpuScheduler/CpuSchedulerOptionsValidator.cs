using System;
using System.Collections.Generic;

namespace Photonicat.OpenWrt.CpuScheduler;

/// <summary>
/// Validates and clamps scheduler options against what the device offers.
/// </summary>
public static class CpuSchedulerOptionsValidator
{
    /// <summary>
    /// Validates a set of options and clamps it to the capabilities of the device.
    /// </summary>
    /// <param name="candidate">Options to validate.</param>
    /// <param name="capabilities">Capabilities of the CPU frequency domain.</param>
    /// <param name="thermal">Capabilities of the thermal subsystem.</param>
    /// <param name="normalized">Receives the options that may be applied.</param>
    /// <param name="warnings">Receives a description of every value that was clamped.</param>
    /// <param name="error">Receives the reason when the options cannot be applied.</param>
    /// <returns><see langword="true"/> when the options may be applied.</returns>
    /// <exception cref="ArgumentNullException">Thrown when an argument is <see langword="null"/>.</exception>
    public static bool TryNormalize(
        CpuSchedulerOptions candidate,
        CpuCapabilities capabilities,
        ThermalCapabilities thermal,
        out CpuSchedulerOptions normalized,
        out IReadOnlyList<string> warnings,
        out string? error)
    {
        ArgumentNullException.ThrowIfNull(candidate);
        ArgumentNullException.ThrowIfNull(capabilities);
        ArgumentNullException.ThrowIfNull(thermal);

        var notes = new List<string>();
        warnings = notes;
        normalized = candidate;
        error = null;

        var deviceMinimum = capabilities.IsUsable ? capabilities.MinimumFrequencyKHz : 0;
        var deviceMaximum = capabilities.IsUsable ? capabilities.MaximumFrequencyKHz : int.MaxValue;
        var presentCores = capabilities.IsUsable ? capabilities.PresentCpus.Count : int.MaxValue;

        var minFrequency = candidate.MinFrequencyKHz <= 0 ? deviceMinimum : candidate.MinFrequencyKHz;
        var maxFrequency = candidate.MaxFrequencyKHz <= 0 ? deviceMaximum : candidate.MaxFrequencyKHz;

        minFrequency = Clamp(notes, "MinFreqKHz", minFrequency, deviceMinimum, deviceMaximum);
        maxFrequency = Clamp(notes, "MaxFreqKHz", maxFrequency, deviceMinimum, deviceMaximum);

        if (minFrequency > maxFrequency)
        {
            error = "MinFreqKHz is higher than MaxFreqKHz";
            return false;
        }

        var minCores = candidate.MinOnlineCores <= 0 ? 1 : candidate.MinOnlineCores;
        var maxCores = candidate.MaxOnlineCores <= 0 ? presentCores : candidate.MaxOnlineCores;

        minCores = Clamp(notes, "MinOnlineCores", minCores, 1, presentCores);
        maxCores = Clamp(notes, "MaxOnlineCores", maxCores, 1, presentCores);

        if (minCores > maxCores)
        {
            error = "MinOnlineCores is higher than MaxOnlineCores";
            return false;
        }

        var sampleInterval = Clamp(notes, "SampleIntervalMs", candidate.SampleIntervalMs, 50, 1000);
        var targetUtilization = Clamp(notes, "TargetUtilization", candidate.TargetUtilization, 30, 95);
        var idleUtilization = Clamp(notes, "IdleUtilization", candidate.IdleUtilization, 1, targetUtilization - 5);
        var downHold = Clamp(notes, "DownHoldMs", candidate.DownHoldMs, 0, 60000);
        var coreUpHold = Clamp(notes, "CoreUpHoldMs", candidate.CoreUpHoldMs, 0, 60000);
        var coreDownHold = Clamp(notes, "CoreDownHoldMs", candidate.CoreDownHoldMs, 0, 60000);
        var coreCooldown = Clamp(notes, "CoreCooldownMs", candidate.CoreCooldownMs, 0, 60000);
        var predictionHorizon = Clamp(notes, "PredictionHorizonMs", candidate.PredictionHorizonMs, 0, 5000);
        var spikeThreshold = Clamp(notes, "SpikeThreshold", candidate.SpikeThreshold, 0, 100);
        var ewmaAlpha = ClampDouble(notes, "EwmaAlpha", candidate.EwmaAlpha, 0.01, 1.0);
        var trendBeta = ClampDouble(notes, "TrendBeta", candidate.TrendBeta, 0.01, 1.0);
        var onBatteryMaximum = candidate.OnBatteryMaxFrequencyKHz <= 0
            ? 0
            : Clamp(notes, "OnBatteryMaxFreqKHz", candidate.OnBatteryMaxFrequencyKHz, deviceMinimum, deviceMaximum);

        if (!EfficiencyModel.TryParseVoltageTable(candidate.VoltageTableMicrovolts, out _, out var voltageError))
        {
            error = $"VoltageTableMicrovolts is invalid: {voltageError}";
            return false;
        }

        var thermalInterval = Clamp(notes, "IntervalMs", candidate.ThermalIntervalMs, 200, 5000);
        var hysteresis = Clamp(notes, "HysteresisCelsius", candidate.ThermalHysteresisCelsius, 0, 10);
        var emergency = Clamp(notes, "EmergencyCelsius", candidate.ThermalEmergencyCelsius, 40, 120);

        if (thermal.CriticalTripCelsius is { } critical && emergency >= critical)
        {
            error = $"EmergencyCelsius must stay below the critical trip of {critical} degrees Celsius";
            return false;
        }

        var kernelPassiveTrip = candidate.KernelPassiveTripCelsius;
        var kernelThermal = candidate.KernelThermal;

        if (kernelThermal == KernelThermalMode.Raise)
        {
            if (!candidate.ThermalEnabled)
            {
                error = "KernelThermal=Raise requires the thermal management of the scheduler";
                return false;
            }

            var upperBound = thermal.CriticalTripCelsius is { } limit ? limit - 1 : 120;
            kernelPassiveTrip = Clamp(notes, "KernelPassiveTripCelsius", kernelPassiveTrip, emergency, upperBound);
        }

        if (candidate.ThermalEnabled)
        {
            if (string.IsNullOrWhiteSpace(candidate.ThermalZones))
            {
                error = "Zones must name at least one thermal zone";
                return false;
            }

            if (!ThermalCurve.TryParse(
                    candidate.ThermalCurve,
                    minFrequency,
                    maxFrequency,
                    null,
                    out _,
                    out var curveError))
            {
                error = $"Curve is invalid: {curveError}";
                return false;
            }

            if (!string.IsNullOrWhiteSpace(candidate.ThermalCoreCurve) &&
                !ThermalCurve.TryParse(
                    candidate.ThermalCoreCurve,
                    1,
                    maxCores,
                    null,
                    out _,
                    out var coreCurveError))
            {
                error = $"CoreCurve is invalid: {coreCurveError}";
                return false;
            }
        }

        normalized = candidate with
        {
            MinFrequencyKHz = minFrequency,
            MaxFrequencyKHz = maxFrequency,
            MinOnlineCores = minCores,
            MaxOnlineCores = maxCores,
            SampleIntervalMs = sampleInterval,
            TargetUtilization = targetUtilization,
            IdleUtilization = idleUtilization,
            DownHoldMs = downHold,
            CoreUpHoldMs = coreUpHold,
            CoreDownHoldMs = coreDownHold,
            CoreCooldownMs = coreCooldown,
            PredictionHorizonMs = predictionHorizon,
            SpikeThreshold = spikeThreshold,
            EwmaAlpha = ewmaAlpha,
            TrendBeta = trendBeta,
            OnBatteryMaxFrequencyKHz = onBatteryMaximum,
            ThermalIntervalMs = thermalInterval,
            ThermalHysteresisCelsius = hysteresis,
            ThermalEmergencyCelsius = emergency,
            KernelThermal = kernelThermal,
            KernelPassiveTripCelsius = kernelPassiveTrip,
        };

        warnings = notes;
        return true;
    }

    private static int Clamp(List<string> notes, string name, int value, int minimum, int maximum)
    {
        if (minimum > maximum)
        {
            return value;
        }

        var clamped = Math.Clamp(value, minimum, maximum);

        if (clamped != value)
        {
            notes.Add($"{name} was clamped from {value} to {clamped}");
        }

        return clamped;
    }

    private static double ClampDouble(List<string> notes, string name, double value, double minimum, double maximum)
    {
        if (double.IsNaN(value))
        {
            notes.Add($"{name} was not a number and was reset to {minimum}");
            return minimum;
        }

        var clamped = Math.Clamp(value, minimum, maximum);

        if (clamped != value)
        {
            notes.Add($"{name} was clamped from {value} to {clamped}");
        }

        return clamped;
    }
}
