using System;
using System.Buffers.Binary;

namespace Photonicat.OpenWrt.Pmu.Protocol;

/// <summary>
/// Blink pattern of the network status LED driven by the PMU.
/// </summary>
public readonly struct NetStatusLedPattern
{
    /// <summary>Encoded length of the payload in bytes.</summary>
    public const int EncodedLength = 6;

    /// <summary>
    /// Initializes a new instance of the <see cref="NetStatusLedPattern"/> struct.
    /// </summary>
    /// <param name="onTime">Time the LED stays on, in PMU units.</param>
    /// <param name="offTime">Time the LED stays off, in PMU units.</param>
    /// <param name="repeat">Number of repetitions; zero means repeat forever.</param>
    public NetStatusLedPattern(ushort onTime, ushort offTime, ushort repeat)
    {
        OnTime = onTime;
        OffTime = offTime;
        Repeat = repeat;
    }

    /// <summary>Gets the time the LED stays on.</summary>
    public ushort OnTime { get; }

    /// <summary>Gets the time the LED stays off.</summary>
    public ushort OffTime { get; }

    /// <summary>Gets the number of repetitions.</summary>
    public ushort Repeat { get; }

    /// <summary>
    /// Encodes the pattern into the supplied destination buffer.
    /// </summary>
    /// <param name="destination">Buffer that receives the encoded payload.</param>
    /// <param name="written">Receives the number of bytes written when encoding succeeds.</param>
    /// <returns><see langword="true"/> when the payload was encoded.</returns>
    public bool TryEncode(Span<byte> destination, out int written)
    {
        written = 0;

        if (destination.Length < EncodedLength)
        {
            return false;
        }

        BinaryPrimitives.WriteUInt16LittleEndian(destination[..2], OnTime);
        BinaryPrimitives.WriteUInt16LittleEndian(destination.Slice(2, 2), OffTime);
        BinaryPrimitives.WriteUInt16LittleEndian(destination.Slice(4, 2), Repeat);

        written = EncodedLength;
        return true;
    }
}
