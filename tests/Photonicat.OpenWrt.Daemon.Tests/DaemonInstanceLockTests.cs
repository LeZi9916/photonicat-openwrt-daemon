using Photonicat.OpenWrt.Daemon;
using System;
using System.Diagnostics;
using System.IO;
using System.Threading.Tasks;
using Xunit;

namespace Photonicat.OpenWrt.Daemon.Tests;

/// <summary>
/// Tests for <see cref="DaemonInstanceLock"/>.
/// </summary>
/// <remarks>
/// The lock is a <c>flock</c>, so the behaviour that matters can only be observed on Linux; the tests
/// that need the kernel are skipped elsewhere. The contention tests use a second open file
/// description, which is what a second process would hold, and the abnormal exit test uses a real
/// child process that is killed while it owns the lock.
/// </remarks>
public sealed class DaemonInstanceLockTests
{
    /// <summary>The close-on-exec bit exposed in Linux fdinfo.</summary>
    private const int CloseOnExecFlag = 0x80000;

    /// <summary>Rejects an empty lock path before calling into the operating system.</summary>
    [Fact]
    public void TryAcquire_EmptyPath_Throws()
    {
        Assert.Throws<ArgumentException>(() => DaemonInstanceLock.TryAcquire(string.Empty, out _));
    }

    /// <summary>Leaves the foreground fallback available on non-Linux hosts.</summary>
    [Fact]
    public void TryAcquire_OutsideLinux_KeepsTheForegroundFallback()
    {
        Assert.SkipWhen(OperatingSystem.IsLinux(), "the lock is enforced on Linux");

        using var temporary = new TemporaryLockFile();
        using var instanceLock = DaemonInstanceLock.TryAcquire(temporary.Path, out var error);

        Assert.Null(error);
        Assert.NotNull(instanceLock);
        Assert.Equal(-1, instanceLock.FileDescriptor);
        Assert.False(File.Exists(temporary.Path));
    }

    /// <summary>Rejects a symlink before opening or changing the target file.</summary>
    [Fact]
    public void TryAcquire_RefusesASymbolicLinkAtTheLockPath()
    {
        Assert.SkipWhen(!OperatingSystem.IsLinux(), "flock is Linux only");

        using var temporary = new TemporaryLockFile();
        using var target = new TemporaryLockFile();
        File.WriteAllText(target.Path, string.Empty);
        File.CreateSymbolicLink(temporary.Path, target.Path);

        var instanceLock = DaemonInstanceLock.TryAcquire(temporary.Path, out var error);

        Assert.Null(instanceLock);
        Assert.Contains("could not be opened", error);
    }

    /// <summary>Places the descriptor above the standard streams and closes it across exec.</summary>
    [Fact]
    public void TryAcquire_TakesTheLockWithADescriptorThatSurvivesDaemonization()
    {
        if (!OperatingSystem.IsLinux())
        {
            Assert.Skip("flock is Linux only");
            return;
        }

        using var temporary = new TemporaryLockFile();
        using var instanceLock = DaemonInstanceLock.TryAcquire(temporary.Path, out var error);

        Assert.Null(error);
        Assert.NotNull(instanceLock);
        Assert.True(instanceLock.FileDescriptor >= 3, "daemon(3) closes the standard streams");
        Assert.NotEqual(0, ReadDescriptorFlags(instanceLock.FileDescriptor) & CloseOnExecFlag);
        Assert.Equal(UnixFileMode.UserRead | UnixFileMode.UserWrite, File.GetUnixFileMode(temporary.Path));
    }

    /// <summary>A competing open file description cannot take an owned lock.</summary>
    [Fact]
    public void TryAcquire_SecondOwner_ReportsTheRunningInstance()
    {
        Assert.SkipWhen(!OperatingSystem.IsLinux(), "flock is Linux only");

        using var temporary = new TemporaryLockFile();
        using var first = DaemonInstanceLock.TryAcquire(temporary.Path, out _);
        Assert.NotNull(first);

        var second = DaemonInstanceLock.TryAcquire(temporary.Path, out var error);

        Assert.Null(second);
        Assert.Contains("already running", error);
    }

    /// <summary>Releases the lock without replacing its inode.</summary>
    [Fact]
    public void Dispose_ReleasesTheLockAndLeavesTheFileInPlace()
    {
        Assert.SkipWhen(!OperatingSystem.IsLinux(), "flock is Linux only");

        using var temporary = new TemporaryLockFile();
        var first = DaemonInstanceLock.TryAcquire(temporary.Path, out _);
        Assert.NotNull(first);

        first.Dispose();
        first.Dispose();

        Assert.Equal(-1, first.FileDescriptor);
        Assert.True(File.Exists(temporary.Path), "unlinking the lock file would let two instances lock different inodes");

        using var second = DaemonInstanceLock.TryAcquire(temporary.Path, out var error);

        Assert.Null(error);
        Assert.NotNull(second);
    }

    /// <summary>Applies owner-only permissions to an existing lock file.</summary>
    [Fact]
    public void TryAcquire_RestrictsAnExistingFileToItsOwner()
    {
        if (!OperatingSystem.IsLinux())
        {
            Assert.Skip("flock is Linux only");
            return;
        }

        using var temporary = new TemporaryLockFile();
        File.WriteAllText(temporary.Path, string.Empty);
        File.SetUnixFileMode(
            temporary.Path,
            UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.GroupRead | UnixFileMode.OtherRead);

        using var instanceLock = DaemonInstanceLock.TryAcquire(temporary.Path, out var error);

        Assert.Null(error);
        Assert.NotNull(instanceLock);
        Assert.Equal(UnixFileMode.UserRead | UnixFileMode.UserWrite, File.GetUnixFileMode(temporary.Path));
    }

    /// <summary>Proves that terminating the owner process releases the kernel lock.</summary>
    /// <returns>A task that completes after confirming the new owner acquired the lock.</returns>
    [Fact]
    public async Task LockIsReleased_WhenTheOwningProcessDies()
    {
        Assert.SkipWhen(!OperatingSystem.IsLinux(), "flock is Linux only");

        var shell = FindExecutable("sh");
        var flock = FindExecutable("flock");

        if (shell is null || flock is null)
        {
            Assert.Skip("the test needs the sh and flock executables");
            return;
        }

        using var temporary = new TemporaryLockFile();

        using (DaemonInstanceLock.TryAcquire(temporary.Path, out _))
        {
            // Create the file with the mode the daemon uses before the child takes it over.
        }

        var startInfo = new ProcessStartInfo(shell)
        {
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            UseShellExecute = false,
        };

        startInfo.ArgumentList.Add("-c");
        startInfo.ArgumentList.Add("exec 9>\"$1\"; flock -n 9 || exit 3; printf 'locked\\n'; exec sleep 30");
        startInfo.ArgumentList.Add("pcat-lock-test");
        startInfo.ArgumentList.Add(temporary.Path);

        using var child = Process.Start(startInfo)!;

        try
        {
            var cancellationToken = TestContext.Current.CancellationToken;
            var ready = await child.StandardOutput.ReadLineAsync(cancellationToken).AsTask()
                .WaitAsync(TimeSpan.FromSeconds(15), cancellationToken);
            Assert.Equal("locked", ready);

            var contended = DaemonInstanceLock.TryAcquire(temporary.Path, out var contendedError);
            Assert.Null(contended);
            Assert.Contains("already running", contendedError);

            child.Kill();
            await child.WaitForExitAsync(cancellationToken).WaitAsync(TimeSpan.FromSeconds(15), cancellationToken);

            using var reacquired = DaemonInstanceLock.TryAcquire(temporary.Path, out var reacquireError);

            Assert.Null(reacquireError);
            Assert.NotNull(reacquired);
        }
        finally
        {
            if (!child.HasExited)
            {
                child.Kill();
                child.WaitForExit(TimeSpan.FromSeconds(5));
            }
        }
    }

    /// <summary>Chooses a separate lock path for each test.</summary>
    /// <returns>A unique path in the temporary directory.</returns>
    private static string TemporaryPath()
    {
        return Path.Combine(Path.GetTempPath(), $"pcat-manager-lock-{Guid.NewGuid():N}.lock");
    }

    /// <summary>Reads the descriptor flags exported by Linux.</summary>
    /// <param name="descriptor">The open descriptor to inspect.</param>
    /// <returns>The descriptor flags, or zero if their row is absent.</returns>
    private static int ReadDescriptorFlags(int descriptor)
    {
        foreach (var line in File.ReadAllLines($"/proc/self/fdinfo/{descriptor}"))
        {
            if (line.StartsWith("flags:", StringComparison.Ordinal))
            {
                return Convert.ToInt32(line["flags:".Length..].Trim(), 8);
            }
        }

        return 0;
    }

    /// <summary>Looks for a command on the test process path.</summary>
    /// <param name="name">The command name.</param>
    /// <returns>The matching path or <see langword="null"/>.</returns>
    private static string? FindExecutable(string name)
    {
        var paths = Environment.GetEnvironmentVariable("PATH");

        if (string.IsNullOrEmpty(paths))
        {
            return null;
        }

        foreach (var directory in paths.Split(Path.PathSeparator, StringSplitOptions.RemoveEmptyEntries))
        {
            var candidate = Path.Combine(directory, name);

            if (File.Exists(candidate))
            {
                return candidate;
            }
        }

        return null;
    }

    /// <summary>Owns a temporary lock path for one test.</summary>
    private sealed class TemporaryLockFile : IDisposable
    {
        /// <summary>Allocates a unique temporary path.</summary>
        public TemporaryLockFile()
        {
            Path = TemporaryPath();
        }

        /// <summary>Gets the path used by the test.</summary>
        public string Path { get; }

        /// <inheritdoc />
        public void Dispose()
        {
            try
            {
                File.Delete(Path);
            }
            catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
            {
                // A leftover file in the temporary directory is not worth failing a test over.
            }
        }
    }
}
