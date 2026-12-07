using Xunit;

namespace Photonicat.OpenWrt.CpuScheduler.Tests;

/// <summary>
/// Tests for <see cref="ThermalCurve"/>.
/// </summary>
public sealed class ThermalCurveTests
{
    [Fact]
    public void TryParse_ReadsThePoints()
    {
        Assert.True(ThermalCurve.TryParse("60:1416000;70:816000;80:408000", 408000, 1992000, null, out var curve, out var error));

        Assert.Null(error);
        Assert.NotNull(curve);
        Assert.Equal(3, curve!.Points.Count);
        Assert.Equal(60, curve.Points[0].TemperatureCelsius);
        Assert.Equal(1416000, curve.Points[0].Value);
        Assert.Equal(408000, curve.Points[2].Value);
    }

    [Fact]
    public void TryParse_ClampsTheValuesToTheAllowedRange()
    {
        Assert.True(ThermalCurve.TryParse("60:5000000", 408000, 1992000, null, out var curve, out _));

        Assert.Equal(1992000, curve!.Points[0].Value);
    }

    [Fact]
    public void TryParse_AppliesTheSnapFunction()
    {
        Assert.True(ThermalCurve.TryParse("60:1500000", 408000, 1992000, value => value - 100000, out var curve, out _));

        Assert.Equal(1400000, curve!.Points[0].Value);
    }

    [Theory]
    [InlineData("")]
    [InlineData("60")]
    [InlineData("60:abc")]
    [InlineData("60:1416000;60:816000")]
    [InlineData("70:816000;60:1416000")]
    [InlineData("60:816000;70:1416000")]
    [InlineData("-5:816000")]
    [InlineData("200:816000")]
    public void TryParse_RejectsInvalidCurves(string text)
    {
        Assert.False(ThermalCurve.TryParse(text, 408000, 1992000, null, out var curve, out var error));

        Assert.Null(curve);
        Assert.NotNull(error);
    }

    [Fact]
    public void TryParse_RejectsMoreThanEightPoints()
    {
        var text = "50:1992000;55:1800000;60:1608000;65:1416000;70:1104000;75:816000;80:600000;85:408000;90:408000";

        Assert.False(ThermalCurve.TryParse(text, 408000, 1992000, null, out _, out var error));
        Assert.NotNull(error);
    }

    [Fact]
    public void ResolveIndex_TightensAsSoonAsAPointIsReached()
    {
        var curve = CreateCurve();

        Assert.Equal(-1, curve.ResolveIndex(50, 3, -1));
        Assert.Equal(0, curve.ResolveIndex(60, 3, -1));
        Assert.Equal(1, curve.ResolveIndex(70, 3, 0));
    }

    [Fact]
    public void ResolveIndex_KeepsTheLimitUntilTheHysteresisIsCleared()
    {
        var curve = CreateCurve();

        Assert.Equal(1, curve.ResolveIndex(68, 3, 1));
        Assert.Equal(0, curve.ResolveIndex(67, 3, 1));
        Assert.Equal(0, curve.ResolveIndex(66, 3, 1));
    }

    [Fact]
    public void ValueAt_ReadsThePointAndReportsNoLimitForMinusOne()
    {
        var curve = CreateCurve();

        Assert.Equal(1416000, curve.ValueAt(0));
        Assert.Equal(int.MaxValue, curve.ValueAt(-1));
        Assert.Equal(int.MaxValue, curve.ValueAt(9));
    }

    private static ThermalCurve CreateCurve()
    {
        Assert.True(ThermalCurve.TryParse("60:1416000;70:816000", 408000, 1992000, null, out var curve, out _));
        return curve!;
    }
}
