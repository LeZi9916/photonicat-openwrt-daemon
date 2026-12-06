using System;

namespace Photonicat.OpenWrt.Control;

/// <summary>
/// Constants of the control socket protocol.
/// </summary>
public static class ControlProtocol
{
    /// <summary>Default path of the control socket.</summary>
    public const string DefaultSocketPath = "/tmp/pcat-manager.sock";

    /// <summary>Number of bytes read from a connection in one call.</summary>
    public const int ReadChunkSize = 4096;

    /// <summary>Buffered byte count above which the input buffer drops its oldest bytes.</summary>
    public const int InputBufferLimit = 2 * 1024 * 1024;

    /// <summary>Number of oldest bytes dropped when the input buffer limit is exceeded.</summary>
    public const int InputBufferDropLength = 1024 * 1024;

    /// <summary>Byte that terminates every request and every response.</summary>
    public const byte MessageTerminator = 0x00;
}
