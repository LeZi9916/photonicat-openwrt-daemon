using System;
using Xunit;

namespace Photonicat.OpenWrt.CpuScheduler.Tests;

/// <summary>
/// Tests for <see cref="LoadPredictor"/>.
/// </summary>
public sealed class LoadPredictorTests
{
    [Fact]
    public void Update_FirstSample_SetsTheLevelWithoutTrend()
    {
        var predictor = new LoadPredictor(0.5, 0.2);

        Assert.Equal(1000.0, predictor.Update(1000.0));
        Assert.True(predictor.IsInitialized);
        Assert.Equal(0.0, predictor.Trend);
        Assert.Equal(1000.0, predictor.Predict(2));
    }

    [Fact]
    public void Predict_ProjectsARisingLoadForward()
    {
        var predictor = new LoadPredictor(0.5, 0.5);

        predictor.Update(1000.0);
        predictor.Update(2000.0);
        var level = predictor.Update(3000.0);

        Assert.True(predictor.Trend > 0.0);
        Assert.True(predictor.Predict(2) > level);
    }

    [Fact]
    public void Predict_NeverReturnsANegativeWorkRate()
    {
        var predictor = new LoadPredictor(1.0, 1.0);

        predictor.Update(1000.0);
        predictor.Update(100.0);
        predictor.Update(0.0);

        Assert.True(predictor.Predict(10) >= 0.0);
    }

    [Fact]
    public void Predict_WithoutSamples_ReturnsZero()
    {
        var predictor = new LoadPredictor(0.5, 0.2);

        Assert.False(predictor.IsInitialized);
        Assert.Equal(0.0, predictor.Predict(3));
    }

    [Fact]
    public void Reset_ForgetsTheSamples()
    {
        var predictor = new LoadPredictor(0.5, 0.2);

        predictor.Update(1000.0);
        predictor.Reset();

        Assert.False(predictor.IsInitialized);
        Assert.Equal(0.0, predictor.Predict(1));
    }

    [Theory]
    [InlineData(0.0, 0.2)]
    [InlineData(1.5, 0.2)]
    [InlineData(0.5, -0.1)]
    [InlineData(0.5, 1.5)]
    public void Constructor_RejectsFactorsOutsideZeroAndOne(double alpha, double beta)
    {
        Assert.Throws<ArgumentOutOfRangeException>(() => new LoadPredictor(alpha, beta));
    }
}
