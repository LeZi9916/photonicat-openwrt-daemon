using System.Collections.Generic;

namespace Photonicat.OpenWrt.CpuScheduler;

/// <summary>
/// The time counters the kernel reports for one CPU.
/// </summary>
/// <param name="CpuIndex">Index of the CPU.</param>
/// <param name="User">Time spent in user mode.</param>
/// <param name="Nice">Time spent in user mode with a lowered priority.</param>
/// <param name="System">Time spent in kernel mode.</param>
/// <param name="Idle">Time spent idle.</param>
/// <param name="IoWait">Time spent waiting for input or output.</param>
/// <param name="Irq">Time spent servicing interrupts.</param>
/// <param name="SoftIrq">Time spent servicing soft interrupts.</param>
/// <param name="Steal">Time stolen by a hypervisor.</param>
public readonly record struct CpuTimeCounters(
    int CpuIndex,
    long User,
    long Nice,
    long System,
    long Idle,
    long IoWait,
    long Irq,
    long SoftIrq,
    long Steal)
{
    /// <summary>Gets the time the CPU was busy.</summary>
    public long Busy => User + Nice + System + Irq + SoftIrq + Steal;

    /// <summary>Gets the total time the counters cover.</summary>
    public long Total => Busy + Idle + IoWait;
}

/// <summary>
/// One reading of the CPU time counters.
/// </summary>
/// <param name="Cpus">Counters of every CPU the source reports.</param>
/// <param name="RunningProcesses">Number of runnable processes the kernel reports.</param>
public readonly record struct CpuMetricsSample(IReadOnlyList<CpuTimeCounters> Cpus, int RunningProcesses);

/// <summary>
/// Supplies the CPU time counters the scheduler derives the load from.
/// </summary>
public interface ICpuMetricsSource
{
    /// <summary>
    /// Reads the current counters.
    /// </summary>
    /// <returns>The counters of every CPU the source knows about.</returns>
    CpuMetricsSample Read();
}
