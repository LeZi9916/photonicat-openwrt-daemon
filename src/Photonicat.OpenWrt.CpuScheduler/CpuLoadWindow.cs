using System;
using System.Collections.Generic;

namespace Photonicat.OpenWrt.CpuScheduler;

/// <summary>The time-weighted observations used by the CPU policy.</summary>
/// <param name="IsReady">Whether the observations cover the minimum window.</param>
/// <param name="WorkRateKHz">The average work rate across all online cores.</param>
/// <param name="HottestWorkRateKHz">The average work rate of each interval's busiest core.</param>
/// <param name="AverageUtilization">The average busy fraction across all online cores.</param>
/// <param name="HottestUtilization">The average busy fraction of each interval's busiest core.</param>
/// <param name="HasPersistentQueue">Whether a runnable surplus was observed for at least two thirds of the window.</param>
internal readonly record struct CpuLoadWindowSnapshot(
    bool IsReady,
    double WorkRateKHz,
    double HottestWorkRateKHz,
    double AverageUtilization,
    double HottestUtilization,
    bool HasPersistentQueue);

/// <summary>Combines the shortest suffix of contiguous load samples covering at least 250 milliseconds.</summary>
internal sealed class CpuLoadWindow
{
    /// <summary>The minimum duration of a usable window, in <see cref="TimeSpan.Ticks"/>.</summary>
    private const long MinimumTicks = 250 * TimeSpan.TicksPerMillisecond;

    /// <summary>The contiguous load intervals in chronological order.</summary>
    private readonly Queue<Interval> _intervals = new();

    /// <summary>The duration currently represented by the queue.</summary>
    private long _durationTicks;

    /// <summary>Discards observations across a topology, limits, or telemetry change.</summary>
    internal void Reset()
    {
        _intervals.Clear();
        _durationTicks = 0;
    }

    /// <summary>Adds a valid differential sample from the current online CPU mask.</summary>
    /// <param name="sample">The differential sample with at least one online CPU.</param>
    /// <param name="frequencyKHz">The frequency used to calculate the sample's work rate.</param>
    /// <param name="duration">The positive elapsed time covered by the sample.</param>
    /// <returns>The latest window with its readiness and time-weighted observations.</returns>
    internal CpuLoadWindowSnapshot Observe(CpuLoadSnapshot sample, int frequencyKHz, TimeSpan duration)
    {
        var hottest = 0.0;
        var total = 0.0;

        foreach (var utilization in sample.CpuUtilization)
        {
            hottest = Math.Max(hottest, utilization);
            total += utilization;
        }

        // The thread reading procfs contributes to procs_running but is not workload pressure.
        var hasQueue = sample.RunningProcesses > sample.CpuUtilization.Count + 1;
        _intervals.Enqueue(new Interval(
            duration.Ticks, sample.WorkRateKHz, hottest * frequencyKHz, total / sample.CpuUtilization.Count, hottest, hasQueue));
        _durationTicks += duration.Ticks;

        while (_intervals.TryPeek(out var oldest) && _durationTicks - oldest.Ticks >= MinimumTicks)
        {
            _durationTicks -= _intervals.Dequeue().Ticks;
        }

        var work = 0.0;
        var hottestWork = 0.0;
        var average = 0.0;
        var hottestUtilization = 0.0;
        var queuedTicks = 0L;

        foreach (var interval in _intervals)
        {
            work += interval.WorkRateKHz * interval.Ticks;
            hottestWork += interval.HottestWorkRateKHz * interval.Ticks;
            average += interval.AverageUtilization * interval.Ticks;
            hottestUtilization += interval.HottestUtilization * interval.Ticks;

            if (interval.HasQueue)
            {
                queuedTicks += interval.Ticks;
            }
        }

        return new CpuLoadWindowSnapshot(
            _durationTicks >= MinimumTicks,
            work / _durationTicks,
            hottestWork / _durationTicks,
            average / _durationTicks,
            hottestUtilization / _durationTicks,
            queuedTicks * 3 >= _durationTicks * 2);
    }

    /// <summary>One interval's measured demand and queue observation.</summary>
    /// <param name="Ticks">The elapsed duration in <see cref="TimeSpan.Ticks"/>.</param>
    /// <param name="WorkRateKHz">The total measured work rate.</param>
    /// <param name="HottestWorkRateKHz">The busiest core's measured work rate.</param>
    /// <param name="AverageUtilization">The average busy fraction.</param>
    /// <param name="HottestUtilization">The busiest core's busy fraction.</param>
    /// <param name="HasQueue">Whether the reported runnable count indicates a surplus.</param>
    private readonly record struct Interval(
        long Ticks,
        double WorkRateKHz,
        double HottestWorkRateKHz,
        double AverageUtilization,
        double HottestUtilization,
        bool HasQueue);
}
