using System;
using System.Collections.Generic;

namespace Photonicat.OpenWrt.CpuScheduler;

/// <summary>
/// The load the scheduler derived from two consecutive counter readings.
/// </summary>
/// <param name="CpuUtilization">Utilization of every online CPU between zero and one.</param>
/// <param name="WorkRateKHz">Busy time expressed in kilohertz, the demand the scheduler has to serve.</param>
/// <param name="RunningProcesses">Number of runnable processes the kernel reported.</param>
/// <param name="HasDelta">Whether a previous reading was available.</param>
public sealed record CpuLoadSnapshot(
    IReadOnlyList<double> CpuUtilization,
    double WorkRateKHz,
    int RunningProcesses,
    bool HasDelta);

/// <summary>
/// Turns two consecutive counter readings into per core utilization and a work rate.
/// </summary>
/// <remarks>
/// The work rate is the busy fraction multiplied by the frequency the cores ran at, so it stays
/// comparable across frequency changes: a candidate serves the demand when the work rate divided by
/// its capacity stays below the target utilization.
/// </remarks>
public sealed class CpuLoadCalculator
{
    private readonly Dictionary<int, CpuTimeCounters> _previous = [];

    /// <summary>
    /// Forgets the previous reading.
    /// </summary>
    public void Reset()
    {
        _previous.Clear();
    }

    /// <summary>
    /// Computes the load between the previous reading and a new one.
    /// </summary>
    /// <param name="sample">New counter reading.</param>
    /// <param name="onlineCpus">Indexes of the CPUs that are online.</param>
    /// <param name="currentFrequencyKHz">Frequency the online CPUs ran at, in kilohertz.</param>
    /// <returns>The derived load; the first reading reports no delta.</returns>
    /// <exception cref="ArgumentNullException">Thrown when an argument is <see langword="null"/>.</exception>
    public CpuLoadSnapshot Update(CpuMetricsSample sample, IReadOnlyList<int> onlineCpus, int currentFrequencyKHz)
    {
        ArgumentNullException.ThrowIfNull(sample.Cpus);
        ArgumentNullException.ThrowIfNull(onlineCpus);

        var utilization = new List<double>(onlineCpus.Count);
        var workRate = 0.0;
        var hasDelta = _previous.Count > 0;

        foreach (var cpu in onlineCpus)
        {
            var value = 0.0;
            var current = FindCounters(sample, cpu);

            if (current is not { } counters || !_previous.TryGetValue(cpu, out var previous))
            {
                hasDelta = false;
            }
            else
            {
                var busy = counters.Busy - previous.Busy;
                var total = counters.Total - previous.Total;

                if (busy < 0 || total <= 0)
                {
                    hasDelta = false;
                }
                else
                {
                    value = Math.Clamp((double)busy / total, 0.0, 1.0);
                }
            }

            utilization.Add(value);
            workRate += value * currentFrequencyKHz;
        }

        _previous.Clear();

        foreach (var counters in sample.Cpus)
        {
            _previous[counters.CpuIndex] = counters;
        }

        if (!hasDelta)
        {
            return new CpuLoadSnapshot(utilization, 0.0, sample.RunningProcesses, false);
        }

        return new CpuLoadSnapshot(utilization, workRate, sample.RunningProcesses, true);
    }

    /// <summary>Finds counters for one CPU, returning no value when its row is absent.</summary>
    private static CpuTimeCounters? FindCounters(CpuMetricsSample sample, int cpu)
    {
        foreach (var counters in sample.Cpus)
        {
            if (counters.CpuIndex == cpu)
            {
                return counters;
            }
        }

        return null;
    }
}
