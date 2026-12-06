using System;

namespace Photonicat.OpenWrt.Pmu.Transport.Tests;

/// <summary>
/// Deterministic clock whose timestamp advances only when the test asks for it.
/// </summary>
public sealed class FakeTimeProvider : TimeProvider
{
    private long _timestamp;

    /// <inheritdoc />
    public override long TimestampFrequency => 1_000_000;

    /// <inheritdoc />
    public override long GetTimestamp() => _timestamp;

    /// <inheritdoc />
    public override DateTimeOffset GetUtcNow() => DateTimeOffset.UnixEpoch.AddMicroseconds(_timestamp);

    /// <summary>
    /// Advances the clock.
    /// </summary>
    /// <param name="microseconds">Number of microseconds to advance.</param>
    public void Advance(long microseconds)
    {
        _timestamp += microseconds;
    }
}
