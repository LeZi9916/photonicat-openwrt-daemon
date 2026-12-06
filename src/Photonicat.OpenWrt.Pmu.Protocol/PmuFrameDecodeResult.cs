using System;

namespace Photonicat.OpenWrt.Pmu.Protocol;

/// <summary>
/// Outcome of decoding a single frame from a buffer that starts at a frame boundary.
/// </summary>
public enum PmuFrameDecodeResult
{
    /// <summary>A complete and valid frame was decoded.</summary>
    Success,

    /// <summary>The buffer does not start with the start-of-frame byte.</summary>
    InvalidStart,

    /// <summary>The length field of the frame is outside the supported range.</summary>
    InvalidLength,

    /// <summary>The buffer holds a truncated frame and more bytes are required.</summary>
    NeedMoreData,

    /// <summary>The end-of-frame byte is missing at the expected offset.</summary>
    InvalidTail,

    /// <summary>The checksum of the frame does not match its contents.</summary>
    InvalidChecksum,
}
