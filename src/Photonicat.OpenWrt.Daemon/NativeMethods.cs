using System;
using System.Runtime.InteropServices;

namespace Photonicat.OpenWrt.Daemon;

/// <summary>
/// P/Invoke declarations used by the daemon host.
/// </summary>
internal static partial class NativeMethods
{
    /// <summary>
    /// Detaches the process from the controlling terminal.
    /// </summary>
    /// <param name="noChangeDirectory">Non-zero to keep the current working directory.</param>
    /// <param name="noCloseStandardStreams">Non-zero to keep standard streams open.</param>
    /// <returns>Zero on success, or a negative value on error.</returns>
    [LibraryImport("libc", EntryPoint = "daemon", SetLastError = true)]
    internal static partial int Daemonize(int noChangeDirectory, int noCloseStandardStreams);
}
