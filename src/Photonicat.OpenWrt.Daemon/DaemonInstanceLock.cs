using System;
using System.Runtime.InteropServices;

namespace Photonicat.OpenWrt.Daemon;

/// <summary>
/// Exclusive, non-blocking instance lock that keeps a second daemon from taking over the device.
/// </summary>
/// <remarks>
/// <para>
/// The lock is a <c>flock</c> on a fixed path, which the kernel drops when the process ends, including
/// after an abnormal exit, so a leftover file never blocks a later start. The file is never removed:
/// unlinking it would let a second process lock a new inode while the first one still holds the old
/// one, which is exactly the overlap this type exists to prevent.
/// </para>
/// <para>
/// Only Linux enforces the lock. Everywhere else the daemon keeps its foreground fallback and the
/// returned instance holds no descriptor. On Linux the descriptor is opened close-on-exec and moved
/// above the standard streams, so it survives the <c>daemon</c> fork that closes those streams and
/// does not leak into the processes the daemon starts. The lock stays held until <see cref="Dispose"/>
/// runs at the end of the daemon lifecycle.
/// </para>
/// </remarks>
internal sealed class DaemonInstanceLock : IDisposable
{
    /// <summary>Path of the lock file every daemon instance uses.</summary>
    public const string DefaultPath = "/var/run/pcat-manager.lock";

    /// <summary>Open for reading and writing, which <c>flock</c> requires on some file systems.</summary>
    private const int OpenReadWrite = 0x0002;

    /// <summary>Create the lock file when it does not exist yet.</summary>
    private const int OpenCreate = 0x0040;

    /// <summary><c>O_NOFOLLOW</c> from the generic Linux ABI.</summary>
    private const int OpenNoFollow = 0x20000;

    /// <summary><c>O_NOFOLLOW</c> on Linux ARM, ARM64 and PowerPC.</summary>
    private const int OpenNoFollowArmAndPowerPc = 0x8000;

    /// <summary>Do not pass the descriptor to an executed program.</summary>
    private const int OpenCloseOnExec = 0x80000;

    /// <summary><c>F_DUPFD_CLOEXEC</c>: duplicate onto the lowest free descriptor at or above the argument.</summary>
    private const int DuplicateFromDescriptor = 1030;

    /// <summary><c>LOCK_EX</c>: take the exclusive lock.</summary>
    private const int LockExclusive = 2;

    /// <summary><c>LOCK_NB</c>: report contention instead of waiting for the lock.</summary>
    private const int LockNonBlocking = 4;

    /// <summary><c>EINTR</c>: the call was interrupted by a signal and may be retried.</summary>
    private const int Interrupted = 4;

    /// <summary><c>EWOULDBLOCK</c>: another open file description already holds the lock.</summary>
    private const int WouldBlock = 11;

    /// <summary>Mode 0600, so only the owner can read or write the lock file.</summary>
    private const uint OwnerReadWriteMode = 0x0180;

    /// <summary>Lowest descriptor that <c>daemon</c> leaves alone when it closes the standard streams.</summary>
    private const int FirstDescriptorAboveStandardStreams = 3;

    /// <summary>Descriptor of an instance that holds no lock because the platform does not enforce one.</summary>
    private const int NoDescriptor = -1;

    /// <summary>The owned file descriptor, or <see cref="NoDescriptor"/>.</summary>
    private int _descriptor;

    /// <summary>Wraps the descriptor for the lifetime of the daemon instance.</summary>
    /// <param name="descriptor">The descriptor whose ownership transfers to this instance.</param>
    private DaemonInstanceLock(int descriptor)
    {
        _descriptor = descriptor;
    }

    /// <summary>Gets the descriptor that holds the lock, or -1 when no lock is enforced or held.</summary>
    public int FileDescriptor => _descriptor;

    /// <summary>
    /// Takes the lock without waiting for a competing instance.
    /// </summary>
    /// <param name="path">Path of the lock file.</param>
    /// <param name="error">
    /// Receives the reason when no lock is returned, or <see langword="null"/> on success.
    /// </param>
    /// <returns>
    /// The held lock, a lock that enforces nothing on a platform without <c>flock</c>, or
    /// <see langword="null"/> when another instance owns the lock.
    /// </returns>
    /// <exception cref="ArgumentException">Thrown when <paramref name="path"/> is empty.</exception>
    public static DaemonInstanceLock? TryAcquire(string path, out string? error)
    {
        ArgumentException.ThrowIfNullOrEmpty(path);

        // Only Linux enforces the lock. Elsewhere the daemon keeps the foreground fallback it had
        // before the lock existed, so a missing flock never stops it from starting.
        if (!OperatingSystem.IsLinux())
        {
            error = null;
            return new DaemonInstanceLock(NoDescriptor);
        }

        var noFollow = RuntimeInformation.ProcessArchitecture is Architecture.Arm or Architecture.Arm64 or Architecture.Ppc64le
            ? OpenNoFollowArmAndPowerPc
            : OpenNoFollow;
        var descriptor = NativeMethods.OpenFile(path, OpenReadWrite | OpenCreate | noFollow | OpenCloseOnExec, OwnerReadWriteMode);

        if (descriptor < 0)
        {
            error = $"The instance lock {path} could not be opened (errno {Marshal.GetLastPInvokeError()})";
            return null;
        }

        if (descriptor < FirstDescriptorAboveStandardStreams)
        {
            descriptor = MoveAboveStandardStreams(descriptor, path, out error);

            if (descriptor < 0)
            {
                return null;
            }
        }

        // The file may predate this run with a wider mode. O_NOFOLLOW kept the path from becoming a
        // symbolic link, so tightening the open descriptor cannot be redirected elsewhere.
        if (NativeMethods.SetFileMode(descriptor, OwnerReadWriteMode) != 0)
        {
            error = $"The instance lock {path} could not be restricted to its owner (errno {Marshal.GetLastPInvokeError()})";
            NativeMethods.CloseFileDescriptor(descriptor);
            return null;
        }

        if (!TryTakeExclusive(descriptor, path, out error))
        {
            NativeMethods.CloseFileDescriptor(descriptor);
            return null;
        }

        return new DaemonInstanceLock(descriptor);
    }

    /// <inheritdoc />
    public void Dispose()
    {
        var descriptor = _descriptor;
        _descriptor = NoDescriptor;

        if (descriptor >= 0)
        {
            NativeMethods.CloseFileDescriptor(descriptor);
        }
    }

    /// <summary>
    /// Duplicates the descriptor above the standard streams, because <c>daemon</c> closes those.
    /// </summary>
    /// <param name="descriptor">Descriptor returned by <c>open</c>.</param>
    /// <param name="path">Path of the lock file, used in the error message.</param>
    /// <param name="error">Receives the reason when the descriptor cannot be moved.</param>
    /// <returns>The new close-on-exec descriptor, or -1 when the move failed.</returns>
    private static int MoveAboveStandardStreams(int descriptor, string path, out string? error)
    {
        var moved = NativeMethods.Fcntl(descriptor, DuplicateFromDescriptor, FirstDescriptorAboveStandardStreams);
        var failure = Marshal.GetLastPInvokeError();
        NativeMethods.CloseFileDescriptor(descriptor);

        if (moved < FirstDescriptorAboveStandardStreams)
        {
            error = $"The instance lock {path} could not be moved above the standard streams (errno {failure})";
            return -1;
        }

        error = null;
        return moved;
    }

    /// <summary>
    /// Takes the exclusive lock without blocking, retrying only when a signal interrupted the call.
    /// </summary>
    /// <param name="descriptor">Descriptor of the open lock file.</param>
    /// <param name="path">Path of the lock file, used in the error message.</param>
    /// <param name="error">Receives the reason when the lock is held by another instance.</param>
    /// <returns><see langword="true"/> when this descriptor now owns the lock.</returns>
    private static bool TryTakeExclusive(int descriptor, string path, out string? error)
    {
        while (true)
        {
            if (NativeMethods.Flock(descriptor, LockExclusive | LockNonBlocking) == 0)
            {
                error = null;
                return true;
            }

            var failure = Marshal.GetLastPInvokeError();

            if (failure == Interrupted)
            {
                continue;
            }

            error = failure == WouldBlock
                ? $"Another {DaemonVersion.ProgramName} instance is already running and holds {path}"
                : $"The instance lock {path} could not be taken (errno {failure})";
            return false;
        }
    }
}
