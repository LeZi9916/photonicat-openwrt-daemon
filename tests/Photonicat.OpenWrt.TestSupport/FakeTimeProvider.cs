using System;

namespace Photonicat.OpenWrt.TestSupport;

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

    /// <summary>
    /// Moves the clock to an absolute point in time.
    /// </summary>
    /// <param name="timestamp">Timestamp the clock is moved to.</param>
    public void SetUtcNow(DateTimeOffset timestamp)
    {
        _timestamp = timestamp.ToUnixTimeMilliseconds() * 1000L;
    }
}
