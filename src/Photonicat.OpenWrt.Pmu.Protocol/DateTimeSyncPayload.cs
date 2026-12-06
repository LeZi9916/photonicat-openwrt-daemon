using System;

namespace Photonicat.OpenWrt.Pmu.Protocol;

/// <summary>
/// Payload of the wall clock synchronisation command.
/// </summary>
public static class DateTimeSyncPayload
{
    /// <summary>Encoded length of the payload in bytes.</summary>
    public const int EncodedLength = 7;

    /// <summary>
    /// Encodes a UTC timestamp into the supplied destination buffer.
    /// </summary>
    /// <param name="destination">Buffer that receives the encoded payload.</param>
    /// <param name="timestamp">Timestamp to encode; it is converted to UTC.</param>
    /// <param name="written">Receives the number of bytes written when encoding succeeds.</param>
    /// <returns><see langword="true"/> when the payload was encoded.</returns>
    public static bool TryEncode(Span<byte> destination, DateTimeOffset timestamp, out int written)
    {
        written = 0;

        if (destination.Length < EncodedLength)
        {
            return false;
        }

        var utc = timestamp.ToUniversalTime();
        var year = utc.Year;

        destination[0] = (byte)(year & 0xFF);
        destination[1] = (byte)((year >> 8) & 0xFF);
        destination[2] = (byte)utc.Month;
        destination[3] = (byte)utc.Day;
        destination[4] = (byte)utc.Hour;
        destination[5] = (byte)utc.Minute;
        destination[6] = (byte)utc.Second;

        written = EncodedLength;
        return true;
    }
}
