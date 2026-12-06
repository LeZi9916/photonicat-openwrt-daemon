using System;
using System.Text;

namespace Photonicat.OpenWrt.Pmu.Protocol;

/// <summary>
/// Helpers for text payloads carried by PMU frames.
/// </summary>
public static class PmuTextPayload
{
    /// <summary>Minimum number of payload bytes of a firmware version acknowledgement.</summary>
    public const int MinimumFirmwareVersionLength = 14;

    /// <summary>
    /// Decodes a NUL terminated ASCII string payload such as the PMU firmware version.
    /// </summary>
    /// <param name="payload">Payload bytes of the acknowledgement frame.</param>
    /// <param name="value">Receives the decoded text when decoding succeeds.</param>
    /// <returns><see langword="true"/> when the payload is long enough to hold a firmware version.</returns>
    public static bool TryDecodeText(ReadOnlySpan<byte> payload, out string value)
    {
        value = string.Empty;

        if (payload.Length < MinimumFirmwareVersionLength)
        {
            return false;
        }

        var end = payload.IndexOf((byte)0);

        if (end < 0)
        {
            end = payload.Length;
        }

        value = Encoding.ASCII.GetString(payload[..end]);
        return true;
    }
}
