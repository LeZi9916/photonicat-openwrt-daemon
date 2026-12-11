using Photonicat.OpenWrt.Daemon;
using System;
using System.Diagnostics;
using System.IO;
using System.Threading;
using System.Threading.Tasks;
using Xunit;

namespace Photonicat.OpenWrt.Daemon.Tests;

/// <summary>Tests the version query through the daemon executable.</summary>
public sealed class ProgramVersionTests
{
    /// <summary>Prints the build version before consulting the instance lock or daemonizing.</summary>
    /// <param name="daemonize">Whether to combine the query with the daemon flag.</param>
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task VersionFlag_PrintsTheVersionWithoutStartingTheDaemon(bool daemonize)
    {
        var executable = Path.Combine(AppContext.BaseDirectory, OperatingSystem.IsWindows() ? "pcat-manager.exe" : "pcat-manager");
        var lockExisted = File.Exists(DaemonInstanceLock.DefaultPath);
        var startInfo = new ProcessStartInfo(executable)
        {
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            UseShellExecute = false,
        };
        startInfo.ArgumentList.Add("--version");

        if (daemonize)
        {
            startInfo.ArgumentList.Add("-D");
        }

        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(TestContext.Current.CancellationToken);
        timeout.CancelAfter(TimeSpan.FromSeconds(15));
        using var process = Process.Start(startInfo)!;

        try
        {
            var stdout = process.StandardOutput.ReadToEndAsync(timeout.Token);
            var stderr = process.StandardError.ReadToEndAsync(timeout.Token);
            await process.WaitForExitAsync(timeout.Token);

            Assert.Equal(0, process.ExitCode);
            Assert.Equal(DaemonVersion.VersionText, (await stdout).Trim());
            Assert.Equal(string.Empty, (await stderr).Trim());
            Assert.Equal(lockExisted, File.Exists(DaemonInstanceLock.DefaultPath));
        }
        finally
        {
            if (!process.HasExited)
            {
                process.Kill();
                process.WaitForExit(TimeSpan.FromSeconds(5));
            }
        }
    }
}
