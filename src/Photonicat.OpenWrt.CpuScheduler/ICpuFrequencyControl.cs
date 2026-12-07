using System.Collections.Generic;

namespace Photonicat.OpenWrt.CpuScheduler;

/// <summary>
/// Drives the CPU frequency domain and the online state of the cores.
/// </summary>
/// <remarks>
/// Every read returns a neutral value when the attribute cannot be read and every write reports
/// success, so a device that refuses an operation never stops the scheduler.
/// </remarks>
public interface ICpuFrequencyControl
{
    /// <summary>
    /// Reads what the frequency domain offers.
    /// </summary>
    /// <returns>The capabilities of the device.</returns>
    CpuCapabilities ReadCapabilities();

    /// <summary>
    /// Reads the active governor.
    /// </summary>
    /// <returns>The governor name, or <see langword="null"/> when it cannot be read.</returns>
    string? ReadGovernor();

    /// <summary>
    /// Selects the governor.
    /// </summary>
    /// <param name="governor">Governor name to select.</param>
    /// <returns><see langword="true"/> when the governor was written.</returns>
    bool TryWriteGovernor(string governor);

    /// <summary>
    /// Reads the frequency the cores currently run at.
    /// </summary>
    /// <returns>The frequency in kilohertz, or zero when it cannot be read.</returns>
    int ReadCurrentFrequencyKHz();

    /// <summary>
    /// Reads the lower frequency limit of the policy.
    /// </summary>
    /// <returns>The frequency in kilohertz, or zero when it cannot be read.</returns>
    int ReadMinimumFrequencyKHz();

    /// <summary>
    /// Reads the upper frequency limit of the policy.
    /// </summary>
    /// <returns>The frequency in kilohertz, or zero when it cannot be read.</returns>
    int ReadMaximumFrequencyKHz();

    /// <summary>
    /// Writes the lower frequency limit of the policy.
    /// </summary>
    /// <param name="frequencyKHz">Frequency in kilohertz.</param>
    /// <returns><see langword="true"/> when the limit was written.</returns>
    bool TryWriteMinimumFrequencyKHz(int frequencyKHz);

    /// <summary>
    /// Writes the upper frequency limit of the policy.
    /// </summary>
    /// <param name="frequencyKHz">Frequency in kilohertz.</param>
    /// <returns><see langword="true"/> when the limit was written.</returns>
    bool TryWriteMaximumFrequencyKHz(int frequencyKHz);

    /// <summary>
    /// Pins the frequency of the userspace governor.
    /// </summary>
    /// <param name="frequencyKHz">Frequency in kilohertz.</param>
    /// <returns><see langword="true"/> when the frequency was written.</returns>
    bool TryWriteSetSpeedKHz(int frequencyKHz);

    /// <summary>
    /// Reads the indexes of the CPUs that are online.
    /// </summary>
    /// <returns>The online CPU indexes in ascending order.</returns>
    IReadOnlyList<int> ReadOnlineCpus();

    /// <summary>
    /// Reads the indexes of the CPUs the kernel reports as present.
    /// </summary>
    /// <returns>The present CPU indexes in ascending order.</returns>
    IReadOnlyList<int> ReadPresentCpus();

    /// <summary>
    /// Brings a CPU online or takes it offline.
    /// </summary>
    /// <param name="cpuIndex">Index of the CPU.</param>
    /// <param name="online">Whether the CPU should be online.</param>
    /// <returns><see langword="true"/> when the state was written.</returns>
    bool TrySetCpuOnline(int cpuIndex, bool online);
}
