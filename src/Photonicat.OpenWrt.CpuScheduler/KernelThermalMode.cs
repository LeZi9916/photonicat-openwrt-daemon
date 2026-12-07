namespace Photonicat.OpenWrt.CpuScheduler;

/// <summary>
/// How the scheduler treats the frequency throttling of the kernel thermal governor.
/// </summary>
public enum KernelThermalMode
{
    /// <summary>
    /// The kernel keeps its thermal trips and throttles the CPU frequency on its own.
    /// </summary>
    Keep,

    /// <summary>
    /// The passive kernel trips are raised so that the daemon owns the throttling. The critical
    /// trip of the kernel is never touched and stays the last line of defence.
    /// </summary>
    Raise,
}
