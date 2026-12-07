using System;
using System.Collections.Generic;

namespace Photonicat.OpenWrt.CpuScheduler;

/// <summary>
/// What the CPU frequency domain of the device offers.
/// </summary>
/// <param name="AvailableFrequenciesKHz">Frequencies the policy can select, in kilohertz.</param>
/// <param name="AvailableGovernors">Governors the kernel exposes for the policy.</param>
/// <param name="MinimumFrequencyKHz">Lowest frequency the hardware reports, in kilohertz.</param>
/// <param name="MaximumFrequencyKHz">Highest frequency the hardware reports, in kilohertz.</param>
/// <param name="TransitionLatencyNanoseconds">Time the kernel needs for one frequency change.</param>
/// <param name="PresentCpus">CPU indexes the kernel reports as present.</param>
/// <param name="OpPoints">Operating points with their supply voltage, ordered by frequency.</param>
/// <param name="SweetSpotFrequencyKHz">
/// Highest frequency that still runs at the lowest known supply voltage, in kilohertz.
/// </param>
/// <param name="CanChangeGovernor">Whether the governor attribute can be written.</param>
/// <param name="CanSetSpeed">Whether the userspace governor can be used to pin a frequency.</param>
/// <param name="CanHotplug">Whether every present CPU exposes a writable online attribute.</param>
public sealed record CpuCapabilities(
    IReadOnlyList<int> AvailableFrequenciesKHz,
    IReadOnlyList<string> AvailableGovernors,
    int MinimumFrequencyKHz,
    int MaximumFrequencyKHz,
    int TransitionLatencyNanoseconds,
    IReadOnlyList<int> PresentCpus,
    IReadOnlyList<OpPoint> OpPoints,
    int SweetSpotFrequencyKHz,
    bool CanChangeGovernor,
    bool CanSetSpeed,
    bool CanHotplug)
{
    /// <summary>
    /// Gets the capabilities of a device without a CPU frequency domain.
    /// </summary>
    public static CpuCapabilities Empty { get; } = new(
        [],
        [],
        0,
        0,
        0,
        [],
        [],
        0,
        false,
        false,
        false);

    /// <summary>
    /// Gets a value indicating whether the capabilities describe a usable frequency domain.
    /// </summary>
    public bool IsUsable => AvailableFrequenciesKHz.Count > 0 && PresentCpus.Count > 0;

    /// <summary>
    /// Determines whether the capabilities allow the scheduler to take over the frequency.
    /// </summary>
    /// <param name="reason">Receives the reason when the takeover is not possible.</param>
    /// <returns><see langword="true"/> when the scheduler can drive the frequency itself.</returns>
    public bool CanTakeOver(out string? reason)
    {
        if (!IsUsable)
        {
            reason = "the device does not expose a CPU frequency domain";
            return false;
        }

        if (!CanChangeGovernor)
        {
            reason = "the scaling governor cannot be written";
            return false;
        }

        if (!CanSetSpeed)
        {
            reason = "the policy does not expose scaling_setspeed";
            return false;
        }

        foreach (var governor in AvailableGovernors)
        {
            if (string.Equals(governor, "userspace", StringComparison.Ordinal))
            {
                reason = null;
                return true;
            }
        }

        reason = "the kernel does not offer the userspace governor";
        return false;
    }
}
