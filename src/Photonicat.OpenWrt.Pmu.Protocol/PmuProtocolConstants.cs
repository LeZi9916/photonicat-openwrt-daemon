using System;

namespace Photonicat.OpenWrt.Pmu.Protocol;

/// <summary>
/// Wire constants of the serial protocol spoken between the RK3568 host and the Photonicat v1 PMU MCU.
/// </summary>
public static class PmuProtocolConstants
{
    /// <summary>Byte that marks the start of a frame.</summary>
    public const byte StartOfFrame = 0xA5;

    /// <summary>Byte that marks the end of a frame.</summary>
    public const byte EndOfFrame = 0x5A;

    /// <summary>Source address used by the host in every frame it sends.</summary>
    public const byte HostSource = 0x01;

    /// <summary>Destination address used by the host in every frame it sends.</summary>
    public const byte PmuDestination = 0x81;

    /// <summary>Length in bytes of the shortest possible frame, which carries no payload.</summary>
    public const int MinimumFrameLength = 13;

    /// <summary>Largest payload the host may send in a single frame.</summary>
    public const int MaximumPayloadLength = 65532;

    /// <summary>Smallest value the length field of a frame may carry.</summary>
    public const int MinimumLengthField = 3;

    /// <summary>Largest value the length field of a frame may carry.</summary>
    public const int MaximumLengthField = 65532;

    /// <summary>Largest number of bytes written to the serial port in a single write call.</summary>
    public const int MaximumWriteChunk = 4096;

    /// <summary>Buffered byte count above which the read buffer is trimmed.</summary>
    public const int ReadBufferTrimThreshold = 131072;

    /// <summary>Number of trailing bytes retained when the read buffer is trimmed.</summary>
    public const int ReadBufferRetainedLength = 65536;

    /// <summary>Maximum number of commands waiting in the send queue.</summary>
    public const int CommandQueueLimit = 128;

    /// <summary>Time in microseconds after which a command that expects an acknowledgement is retried.</summary>
    public const long CommandTimeoutMicroseconds = 1_000_000;

    /// <summary>Number of retries performed for a command that expects an acknowledgement.</summary>
    public const int CommandRetryCount = 3;

    /// <summary>
    /// Determines whether a destination address of an incoming frame is addressed to the host.
    /// </summary>
    /// <param name="destination">Destination address of the incoming frame.</param>
    /// <returns><see langword="true"/> when the host must process the frame.</returns>
    public static bool IsHostDestination(byte destination)
    {
        return destination == 0x01 || destination == 0x80 || destination == 0xFF;
    }
}
