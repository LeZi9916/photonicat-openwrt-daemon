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

    /// <summary>
    /// Opens a file descriptor for the instance lock.
    /// </summary>
    /// <param name="path">Path of the file, encoded as UTF-8.</param>
    /// <param name="flags">Bitwise combination of the <c>O_*</c> flags.</param>
    /// <param name="mode">Permission bits used when the file is created.</param>
    /// <returns>The new descriptor, or -1 on error.</returns>
    [LibraryImport("libc", EntryPoint = "open", SetLastError = true, StringMarshalling = StringMarshalling.Utf8)]
    internal static partial int OpenFile(string path, int flags, uint mode);

    /// <summary>
    /// Closes a file descriptor.
    /// </summary>
    /// <param name="descriptor">Descriptor to close.</param>
    /// <returns>Zero on success, or -1 on error.</returns>
    [LibraryImport("libc", EntryPoint = "close", SetLastError = true)]
    internal static partial int CloseFileDescriptor(int descriptor);

    /// <summary>
    /// Applies or removes an advisory lock on an open file description.
    /// </summary>
    /// <param name="descriptor">Descriptor of the locked file.</param>
    /// <param name="operation">Bitwise combination of the <c>LOCK_*</c> operations.</param>
    /// <returns>Zero on success, or -1 on error.</returns>
    [LibraryImport("libc", EntryPoint = "flock", SetLastError = true)]
    internal static partial int Flock(int descriptor, int operation);

    /// <summary>
    /// Manipulates a file descriptor.
    /// </summary>
    /// <param name="descriptor">Descriptor to operate on.</param>
    /// <param name="command">One of the <c>F_*</c> commands.</param>
    /// <param name="argument">Command specific argument, or zero when the command takes none.</param>
    /// <returns>The command result, or -1 on error.</returns>
    [LibraryImport("libc", EntryPoint = "fcntl", SetLastError = true)]
    internal static partial int Fcntl(int descriptor, int command, int argument);

    /// <summary>
    /// Sets the permission bits of an open file.
    /// </summary>
    /// <param name="descriptor">Descriptor of the file.</param>
    /// <param name="mode">New permission bits.</param>
    /// <returns>Zero on success, or -1 on error.</returns>
    [LibraryImport("libc", EntryPoint = "fchmod", SetLastError = true)]
    internal static partial int SetFileMode(int descriptor, uint mode);
}
