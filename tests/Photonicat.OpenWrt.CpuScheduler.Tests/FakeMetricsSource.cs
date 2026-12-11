using System.Collections.Generic;

namespace Photonicat.OpenWrt.CpuScheduler.Tests;

/// <summary>
/// Counter source double that hands out prepared samples.
/// </summary>
public sealed class FakeMetricsSource : ICpuMetricsSource
{
    private readonly Queue<CpuMetricsSample> _samples = new();
    private CpuMetricsSample _last;

    /// <summary>Gets the number of reads the scheduler performed.</summary>
    public int Reads { get; private set; }

    /// <summary>
    /// Queues a sample whose counters grow by the supplied busy and idle deltas.
    /// </summary>
    /// <param name="busyPerCpu">Busy time every CPU gains.</param>
    /// <param name="idlePerCpu">Idle time every CPU gains.</param>
    /// <param name="runningProcesses">Number of runnable processes the sample reports.</param>
    public void Enqueue(long busyPerCpu, long idlePerCpu, int runningProcesses = 1)
    {
        Enqueue([(busyPerCpu, idlePerCpu), (busyPerCpu, idlePerCpu), (busyPerCpu, idlePerCpu), (busyPerCpu, idlePerCpu)], runningProcesses);
    }

    /// <summary>Queues one set of per-core counter increments.</summary>
    /// <param name="deltas">The busy and idle increments by CPU index.</param>
    /// <param name="runningProcesses">Number of runnable threads reported in the sample.</param>
    public void Enqueue(IReadOnlyList<(long Busy, long Idle)> deltas, int runningProcesses)
    {
        var cpus = new List<CpuTimeCounters>();

        for (var cpu = 0; cpu < deltas.Count; cpu++)
        {
            var previous = FindPrevious(cpu);
            var (busy, idle) = deltas[cpu];
            cpus.Add(new CpuTimeCounters(
                cpu,
                previous.User + busy,
                0,
                0,
                previous.Idle + idle,
                0,
                0,
                0,
                0));
        }

        _last = new CpuMetricsSample(cpus, runningProcesses);
        _samples.Enqueue(_last);
    }

    /// <inheritdoc />
    public CpuMetricsSample Read()
    {
        Reads++;

        if (_samples.Count > 0)
        {
            _last = _samples.Dequeue();
        }

        return _last;
    }

    private CpuTimeCounters FindPrevious(int cpu)
    {
        if (_last.Cpus is null)
        {
            return new CpuTimeCounters(cpu, 0, 0, 0, 0, 0, 0, 0, 0);
        }

        foreach (var counters in _last.Cpus)
        {
            if (counters.CpuIndex == cpu)
            {
                return counters;
            }
        }

        return new CpuTimeCounters(cpu, 0, 0, 0, 0, 0, 0, 0, 0);
    }
}
