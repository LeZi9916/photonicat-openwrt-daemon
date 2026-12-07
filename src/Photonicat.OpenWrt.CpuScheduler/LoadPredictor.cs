using System;

namespace Photonicat.OpenWrt.CpuScheduler;

/// <summary>
/// Predicts the next load samples with double exponential smoothing.
/// </summary>
/// <remarks>
/// The predictor keeps a level and a trend, so a load that keeps rising is projected forward
/// instead of being followed with a lag. That is what lets the scheduler raise the frequency
/// before the work arrives, which the userspace governor cannot do on its own.
/// </remarks>
public sealed class LoadPredictor
{
    private readonly double _alpha;
    private readonly double _beta;

    private bool _initialized;
    private double _level;
    private double _trend;

    /// <summary>
    /// Initializes a new instance of the <see cref="LoadPredictor"/> class.
    /// </summary>
    /// <param name="alpha">Smoothing factor of the level, between zero and one.</param>
    /// <param name="beta">Smoothing factor of the trend, between zero and one.</param>
    /// <exception cref="ArgumentOutOfRangeException">Thrown when a factor is outside zero and one.</exception>
    public LoadPredictor(double alpha, double beta)
    {
        if (double.IsNaN(alpha) || alpha <= 0.0 || alpha > 1.0)
        {
            throw new ArgumentOutOfRangeException(nameof(alpha), alpha, "The level factor must be within zero and one.");
        }

        if (double.IsNaN(beta) || beta < 0.0 || beta > 1.0)
        {
            throw new ArgumentOutOfRangeException(nameof(beta), beta, "The trend factor must be within zero and one.");
        }

        _alpha = alpha;
        _beta = beta;
    }

    /// <summary>Gets a value indicating whether at least one sample was seen.</summary>
    public bool IsInitialized => _initialized;

    /// <summary>Gets the smoothed level of the last sample.</summary>
    public double Level => _level;

    /// <summary>Gets the smoothed trend per sample.</summary>
    public double Trend => _trend;

    /// <summary>
    /// Forgets every sample.
    /// </summary>
    public void Reset()
    {
        _initialized = false;
        _level = 0.0;
        _trend = 0.0;
    }

    /// <summary>
    /// Adds a sample and returns the smoothed level.
    /// </summary>
    /// <param name="sample">Measured work rate.</param>
    /// <returns>The smoothed level after the sample.</returns>
    public double Update(double sample)
    {
        if (double.IsNaN(sample) || double.IsInfinity(sample))
        {
            return _level;
        }

        if (!_initialized)
        {
            _initialized = true;
            _level = sample;
            _trend = 0.0;
            return _level;
        }

        var previousLevel = _level;
        _level = (_alpha * sample) + ((1.0 - _alpha) * (_level + _trend));
        _trend = (_beta * (_level - previousLevel)) + ((1.0 - _beta) * _trend);

        return _level;
    }

    /// <summary>
    /// Projects the work rate a number of samples ahead.
    /// </summary>
    /// <param name="horizonSamples">Number of samples to look ahead; values below zero are treated as zero.</param>
    /// <returns>The projected work rate, never negative.</returns>
    public double Predict(int horizonSamples)
    {
        if (!_initialized)
        {
            return 0.0;
        }

        var horizon = Math.Max(0, horizonSamples);
        var predicted = _level + (horizon * _trend);
        return predicted < 0.0 ? 0.0 : predicted;
    }
}
