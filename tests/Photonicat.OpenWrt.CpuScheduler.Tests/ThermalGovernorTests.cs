using Xunit;

namespace Photonicat.OpenWrt.CpuScheduler.Tests;

/// <summary>
/// Tests for <see cref="ThermalGovernor"/>.
/// </summary>
public sealed class ThermalGovernorTests
{
    [Fact]
    public void Evaluate_WithoutCurves_ReportsNoLimit()
    {
        var governor = new ThermalGovernor(null, null, 3, 88, 408000, 1992000, 4);

        var limit = governor.Evaluate(40);

        Assert.Equal(1992000, limit.MaxFrequencyKHz);
        Assert.Equal(4, limit.MaxOnlineCores);
        Assert.False(limit.Emergency);
        Assert.Equal("no-limit", limit.Reason);
    }

    [Fact]
    public void Evaluate_AppliesTheFrequencyAndTheCoreCurve()
    {
        Assert.True(ThermalCurve.TryParse("60:1416000;70:816000", 408000, 1992000, null, out var frequencyCurve, out _));
        Assert.True(ThermalCurve.TryParse("80:2", 1, 4, null, out var coreCurve, out _));

        var governor = new ThermalGovernor(frequencyCurve, coreCurve, 3, 88, 408000, 1992000, 4);

        var warm = governor.Evaluate(72);
        Assert.Equal(816000, warm.MaxFrequencyKHz);
        Assert.Equal(4, warm.MaxOnlineCores);

        var hot = governor.Evaluate(81);
        Assert.Equal(816000, hot.MaxFrequencyKHz);
        Assert.Equal(2, hot.MaxOnlineCores);
        Assert.Equal("curve", hot.Reason);
    }

    [Fact]
    public void Evaluate_AtTheEmergencyThreshold_DropsToTheLowestStep()
    {
        Assert.True(ThermalCurve.TryParse("60:1416000", 408000, 1992000, null, out var frequencyCurve, out _));

        var governor = new ThermalGovernor(frequencyCurve, null, 3, 88, 408000, 1992000, 4);

        var limit = governor.Evaluate(88);

        Assert.True(limit.Emergency);
        Assert.Equal(408000, limit.MaxFrequencyKHz);
        Assert.Equal(1, limit.MaxOnlineCores);
        Assert.Equal("emergency", limit.Reason);
    }

    [Fact]
    public void Reset_ForgetsTheAppliedLimit()
    {
        Assert.True(ThermalCurve.TryParse("60:1416000;70:816000", 408000, 1992000, null, out var frequencyCurve, out _));

        var governor = new ThermalGovernor(frequencyCurve, null, 3, 88, 408000, 1992000, 4);

        Assert.Equal(816000, governor.Evaluate(72).MaxFrequencyKHz);

        governor.Reset();

        Assert.Equal(1992000, governor.Evaluate(55).MaxFrequencyKHz);
    }
}
