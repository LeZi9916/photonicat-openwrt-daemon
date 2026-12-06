using System;
using System.Buffers.Binary;

namespace Photonicat.OpenWrt.Pmu.Protocol;

/// <summary>
/// A single PMU protocol frame.
/// </summary>
/// <remarks>
/// The frame layout is <c>A5 | src | dst | frame number | length | command | payload | need ack | crc16 | 5A</c>
/// where every multi-byte field is little endian. The payload is copied when the frame is decoded,
/// so the frame owns its payload and does not alias the receive buffer.
/// </remarks>
public readonly struct PmuFrame
{
    /// <summary>
    /// Initializes a new instance of the <see cref="PmuFrame"/> struct.
    /// </summary>
    /// <param name="source">Source address of the frame.</param>
    /// <param name="destination">Destination address of the frame.</param>
    /// <param name="frameNumber">Frame number used for acknowledgement matching.</param>
    /// <param name="command">Command carried by the frame.</param>
    /// <param name="payload">Payload bytes; may be empty.</param>
    /// <param name="needsAck">Whether the sender expects an acknowledgement.</param>
    public PmuFrame(
        byte source,
        byte destination,
        ushort frameNumber,
        PmuCommand command,
        ReadOnlyMemory<byte> payload,
        bool needsAck)
    {
        Source = source;
        Destination = destination;
        FrameNumber = frameNumber;
        Command = command;
        Payload = payload;
        NeedsAck = needsAck;
    }

    /// <summary>Gets the source address of the frame.</summary>
    public byte Source { get; }

    /// <summary>Gets the destination address of the frame.</summary>
    public byte Destination { get; }

    /// <summary>Gets the frame number used for acknowledgement matching.</summary>
    public ushort FrameNumber { get; }

    /// <summary>Gets the command carried by the frame.</summary>
    public PmuCommand Command { get; }

    /// <summary>Gets the payload of the frame.</summary>
    public ReadOnlyMemory<byte> Payload { get; }

    /// <summary>Gets a value indicating whether the sender expects an acknowledgement.</summary>
    public bool NeedsAck { get; }

    /// <summary>
    /// Gets the number of bytes the frame occupies on the wire.
    /// </summary>
    public int EncodedLength => PmuProtocolConstants.MinimumFrameLength + Payload.Length;

    /// <summary>
    /// Encodes a host frame into the supplied destination buffer.
    /// </summary>
    /// <param name="destination">Buffer that receives the encoded frame.</param>
    /// <param name="command">Command to encode.</param>
    /// <param name="payload">Payload to encode; may be empty.</param>
    /// <param name="frameNumber">Frame number to encode.</param>
    /// <param name="needsAck">Whether the PMU must acknowledge the frame.</param>
    /// <param name="written">Receives the number of bytes written when encoding succeeds.</param>
    /// <returns><see langword="true"/> when the frame was encoded.</returns>
    public static bool TryEncode(
        Span<byte> destination,
        PmuCommand command,
        ReadOnlySpan<byte> payload,
        ushort frameNumber,
        bool needsAck,
        out int written)
    {
        return TryEncodeFrame(
            destination,
            PmuProtocolConstants.HostSource,
            PmuProtocolConstants.PmuDestination,
            command,
            payload,
            frameNumber,
            needsAck,
            out written);
    }

    /// <summary>
    /// Encodes a frame with explicit source and destination addresses.
    /// </summary>
    /// <param name="destination">Buffer that receives the encoded frame.</param>
    /// <param name="source">Source address to encode.</param>
    /// <param name="destinationAddress">Destination address to encode.</param>
    /// <param name="command">Command to encode.</param>
    /// <param name="payload">Payload to encode; may be empty.</param>
    /// <param name="frameNumber">Frame number to encode.</param>
    /// <param name="needsAck">Whether the receiver must acknowledge the frame.</param>
    /// <param name="written">Receives the number of bytes written when encoding succeeds.</param>
    /// <returns><see langword="true"/> when the frame was encoded.</returns>
    public static bool TryEncodeFrame(
        Span<byte> destination,
        byte source,
        byte destinationAddress,
        PmuCommand command,
        ReadOnlySpan<byte> payload,
        ushort frameNumber,
        bool needsAck,
        out int written)
    {
        written = 0;

        if (payload.Length > PmuProtocolConstants.MaximumPayloadLength)
        {
            return false;
        }

        var length = payload.Length + PmuProtocolConstants.MinimumLengthField;
        var frameLength = length + 10;

        if (destination.Length < frameLength)
        {
            return false;
        }

        destination[0] = PmuProtocolConstants.StartOfFrame;
        destination[1] = source;
        destination[2] = destinationAddress;
        BinaryPrimitives.WriteUInt16LittleEndian(destination.Slice(3, 2), frameNumber);
        BinaryPrimitives.WriteUInt16LittleEndian(destination.Slice(5, 2), (ushort)length);
        BinaryPrimitives.WriteUInt16LittleEndian(destination.Slice(7, 2), (ushort)command);
        payload.CopyTo(destination.Slice(9, payload.Length));
        destination[6 + length] = needsAck ? (byte)1 : (byte)0;

        var checksum = Crc16.Compute(destination.Slice(1, 6 + length));
        BinaryPrimitives.WriteUInt16LittleEndian(destination.Slice(7 + length, 2), checksum);
        destination[9 + length] = PmuProtocolConstants.EndOfFrame;

        written = frameLength;
        return true;
    }

    /// <summary>
    /// Decodes a single frame from a buffer that must start at a frame boundary.
    /// </summary>
    /// <param name="buffer">Buffer holding the candidate frame.</param>
    /// <param name="frame">Receives the decoded frame on success.</param>
    /// <param name="consumed">
    /// Receives the number of bytes the candidate frame occupies. The value is also set for
    /// <see cref="PmuFrameDecodeResult.InvalidChecksum"/> so that callers can skip the damaged frame.
    /// </param>
    /// <returns>The outcome of the decode attempt.</returns>
    public static PmuFrameDecodeResult TryDecode(ReadOnlySpan<byte> buffer, out PmuFrame frame, out int consumed)
    {
        frame = default;
        consumed = 0;

        if (buffer.Length == 0 || buffer[0] != PmuProtocolConstants.StartOfFrame)
        {
            return PmuFrameDecodeResult.InvalidStart;
        }

        if (buffer.Length < PmuProtocolConstants.MinimumFrameLength)
        {
            return PmuFrameDecodeResult.NeedMoreData;
        }

        var length = BinaryPrimitives.ReadUInt16LittleEndian(buffer.Slice(5, 2));

        if (length < PmuProtocolConstants.MinimumLengthField || length > PmuProtocolConstants.MaximumLengthField)
        {
            return PmuFrameDecodeResult.InvalidLength;
        }

        var frameLength = length + 10;

        if (buffer.Length < frameLength)
        {
            return PmuFrameDecodeResult.NeedMoreData;
        }

        consumed = frameLength;

        if (buffer[9 + length] != PmuProtocolConstants.EndOfFrame)
        {
            return PmuFrameDecodeResult.InvalidTail;
        }

        var checksum = BinaryPrimitives.ReadUInt16LittleEndian(buffer.Slice(7 + length, 2));
        var computed = Crc16.Compute(buffer.Slice(1, 6 + length));

        if (checksum != computed)
        {
            return PmuFrameDecodeResult.InvalidChecksum;
        }

        var payloadLength = length - PmuProtocolConstants.MinimumLengthField;
        var payload = payloadLength > 0 ? buffer.Slice(9, payloadLength).ToArray() : Array.Empty<byte>();

        frame = new PmuFrame(
            buffer[1],
            buffer[2],
            BinaryPrimitives.ReadUInt16LittleEndian(buffer.Slice(3, 2)),
            (PmuCommand)BinaryPrimitives.ReadUInt16LittleEndian(buffer.Slice(7, 2)),
            payload,
            buffer[6 + length] != 0);

        return PmuFrameDecodeResult.Success;
    }
}
