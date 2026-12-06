using System;

namespace Photonicat.OpenWrt.Pmu.Protocol;

/// <summary>
/// Payload of the watchdog timeout command.
/// </summary>
/// <remarks>
/// The payload is three bytes. The first two bytes carry a fixed value of 60 that the baseline
/// daemon always sends; the third byte is the watchdog interval in seconds, where zero disables
/// the watchdog.
/// </remarks>
public static class WatchdogTimeouts
{
    /// <summary>Encoded length of the payload in bytes.</summary>
    public const int EncodedLength = 3;

    /// <summary>Value of the first payload byte.</summary>
    public const byte FirstFixedValue = 60;

    /// <summary>Value of the second payload byte.</summary>
    public const byte SecondFixedValue = 60;

    /// <summary>
    /// Encodes the watchdog payload into the supplied destination buffer.
    /// </summary>
    /// <param name="destination">Buffer that receives the encoded payload.</param>
    /// <param name="intervalSeconds">Watchdog interval in seconds; zero disables the watchdog.</param>
    /// <param name="written">Receives the number of bytes written when encoding succeeds.</param>
    /// <returns><see langword="true"/> when the payload was encoded.</returns>
    public static bool TryEncode(Span<byte> destination, byte intervalSeconds, out int written)
    {
        written = 0;

        if (destination.Length < EncodedLength)
        {
            return false;
        }

        destination[0] = FirstFixedValue;
        destination[1] = SecondFixedValue;
        destination[2] = intervalSeconds;

        written = EncodedLength;
        return true;
    }
}
