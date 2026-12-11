using System.Collections.Generic;
using Xunit;

namespace Photonicat.OpenWrt.CpuScheduler.Tests;

/// <summary>
/// Tests for <see cref="CpuLoadCalculator"/>.
/// </summary>
public sealed class CpuLoadCalculatorTests
{
    [Fact]
    public void Update_FirstReading_ReportsNoDelta()
    {
        var calculator = new CpuLoadCalculator();

        var snapshot = calculator.Update(Sample(0, 0), [0, 1], 1000000);

        Assert.False(snapshot.HasDelta);
        Assert.Equal(0.0, snapshot.WorkRateKHz);
        Assert.Equal(2, snapshot.CpuUtilization.Count);
    }

    [Fact]
    public void Update_SecondReading_DerivesUtilizationAndWorkRate()
    {
        var calculator = new CpuLoadCalculator();

        calculator.Update(Sample(0, 0), [0, 1], 1000000);
        var snapshot = calculator.Update(Sample(25, 75), [0, 1], 1000000);

        Assert.True(snapshot.HasDelta);
        Assert.Equal(0.25, snapshot.CpuUtilization[0], 3);
        Assert.Equal(500000.0, snapshot.WorkRateKHz, 1);
    }

    [Fact]
    public void Update_OnlyCountsTheOnlineCpus()
    {
        var calculator = new CpuLoadCalculator();

        calculator.Update(Sample(0, 0), [0], 1000000);
        var snapshot = calculator.Update(Sample(50, 50), [0], 1000000);

        Assert.Single(snapshot.CpuUtilization);
        Assert.Equal(0.5, snapshot.CpuUtilization[0], 3);
        Assert.Equal(500000.0, snapshot.WorkRateKHz, 1);
    }

    [Fact]
    public void Update_CounterReset_ReportsNoDelta()
    {
        var calculator = new CpuLoadCalculator();

        calculator.Update(Sample(100, 100), [0, 1], 1000000);
        var snapshot = calculator.Update(Sample(10, 10), [0, 1], 1000000);

        Assert.False(snapshot.HasDelta);
        Assert.Equal(0.0, snapshot.WorkRateKHz);
    }

    /// <summary>Discards a time interval whose idle counter went backwards while total time still advanced.</summary>
    [Fact]
    public void Update_IdleCounterReset_ReportsNoDelta()
    {
        var calculator = new CpuLoadCalculator();
        calculator.Update(Sample(20, 80), [0], 1000000);

        var snapshot = calculator.Update(Sample(40, 75), [0], 1000000);

        Assert.False(snapshot.HasDelta);
        Assert.Equal(0.0, snapshot.WorkRateKHz);
    }

    [Fact]
    public void Reset_ForgetsThePreviousReading()
    {
        var calculator = new CpuLoadCalculator();

        calculator.Update(Sample(0, 0), [0], 1000000);
        calculator.Reset();
        var snapshot = calculator.Update(Sample(25, 75), [0], 1000000);

        Assert.False(snapshot.HasDelta);
    }

    private static CpuMetricsSample Sample(long busy, long idle)
    {
        var cpus = new List<CpuTimeCounters>
        {
            new(0, busy, 0, 0, idle, 0, 0, 0, 0),
            new(1, busy, 0, 0, idle, 0, 0, 0, 0),
            new(2, busy, 0, 0, idle, 0, 0, 0, 0),
            new(3, busy, 0, 0, idle, 0, 0, 0, 0),
        };

        return new CpuMetricsSample(cpus, 1);
    }
}
