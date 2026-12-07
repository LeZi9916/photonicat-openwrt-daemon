using System;
using System.Collections.Generic;

namespace Photonicat.OpenWrt.CpuScheduler;

/// <summary>
/// An immutable snapshot of what the scheduler is doing.
/// </summary>
/// <param name="Enabled">Whether the scheduler drives the CPU.</param>
/// <param name="Governor">Governor the frequency policy currently uses.</param>
/// <param name="KernelThermal">How the scheduler treats the kernel thermal throttling.</param>
/// <param name="KernelThermalRaised">Whether the passive kernel trips are currently raised.</param>
/// <param name="CurrentFrequencyKHz">Frequency the cores run at, in kilohertz.</param>
/// <param name="TargetFrequencyKHz">Frequency the scheduler selected, in kilohertz.</param>
/// <param name="MinimumFrequencyKHz">Lowest frequency the configuration allows, in kilohertz.</param>
/// <param name="MaximumFrequencyKHz">Highest frequency the configuration allows, in kilohertz.</param>
/// <param name="SweetSpotFrequencyKHz">Efficiency knee of the device, in kilohertz.</param>
/// <param name="OnlineCpus">Indexes of the CPUs that are online.</param>
/// <param name="TargetOnlineCores">Number of cores the scheduler selected.</param>
/// <param name="CpuUtilizationPercent">Utilization of every online CPU in percent.</param>
/// <param name="MeasuredWorkRateKHz">Work rate of the last reading, in kilohertz.</param>
/// <param name="PredictedWorkRateKHz">Work rate the predictor expects, in kilohertz.</param>
/// <param name="TemperatureCelsius">Highest temperature of the managed zones, in degrees Celsius.</param>
/// <param name="ThermalMaxFrequencyKHz">Frequency cap the thermal management applies, in kilohertz.</param>
/// <param name="ThermalMaxOnlineCores">Core cap the thermal management applies.</param>
/// <param name="ThermalEmergency">Whether the emergency threshold was reached.</param>
/// <param name="LastDecisionReason">Why the scheduler selected the current step.</param>
/// <param name="LastError">Last error the scheduler ran into, or <see langword="null"/>.</param>
/// <param name="TickCount">Number of control iterations since the scheduler was enabled.</param>
/// <param name="UpdatedAt">Wall clock time of the snapshot.</param>
public sealed record CpuSchedulerStatus(
    bool Enabled,
    string Governor,
    KernelThermalMode KernelThermal,
    bool KernelThermalRaised,
    int CurrentFrequencyKHz,
    int TargetFrequencyKHz,
    int MinimumFrequencyKHz,
    int MaximumFrequencyKHz,
    int SweetSpotFrequencyKHz,
    IReadOnlyList<int> OnlineCpus,
    int TargetOnlineCores,
    IReadOnlyList<double> CpuUtilizationPercent,
    double MeasuredWorkRateKHz,
    double PredictedWorkRateKHz,
    int TemperatureCelsius,
    int ThermalMaxFrequencyKHz,
    int ThermalMaxOnlineCores,
    bool ThermalEmergency,
    string LastDecisionReason,
    string? LastError,
    long TickCount,
    DateTimeOffset UpdatedAt)
{
    /// <summary>
    /// Gets the status of a scheduler that does not run.
    /// </summary>
    public static CpuSchedulerStatus Disabled { get; } = new(
        false,
        string.Empty,
        KernelThermalMode.Keep,
        false,
        0,
        0,
        0,
        0,
        0,
        [],
        0,
        [],
        0.0,
        0.0,
        0,
        0,
        0,
        false,
        "disabled",
        null,
        0,
        DateTimeOffset.UnixEpoch);
}
