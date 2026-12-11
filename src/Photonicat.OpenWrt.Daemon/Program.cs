using Microsoft.Extensions.Logging;
using Photonicat.OpenWrt.Config;
using System;
using System.IO;
using System.Runtime.InteropServices;
using System.Threading;
using System.Threading.Tasks;

namespace Photonicat.OpenWrt.Daemon;

/// <summary>
/// Entry point of the Photonicat v1 daemon.
/// </summary>
public static class Program
{
    /// <summary>
    /// Starts the daemon, or answers <c>--version</c> without touching the device state.
    /// </summary>
    /// <param name="args">Command line arguments.</param>
    /// <returns>Zero on success, one on failure.</returns>
    public static async Task<int> Main(string[] args)
    {
        var options = DaemonOptions.Parse(args);

        if (options.ShowVersion)
        {
            Console.Out.WriteLine(DaemonVersion.VersionText);
            return 0;
        }

        // The lock is taken before anything is loaded, logged or detached, so a second start cannot
        // reach the configuration, the control socket or the CPU scheduler of the running instance.
        if (DaemonInstanceLock.TryAcquire(DaemonInstanceLock.DefaultPath, out var lockError) is not { } instanceLock)
        {
            Console.Error.WriteLine(lockError);
            return 1;
        }

        using var instanceLockScope = instanceLock;

        MainConfig mainConfig;

        try
        {
            mainConfig = MainConfig.Load(MainConfig.DefaultPath);
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
        {
            Console.Error.WriteLine($"Failed to load {MainConfig.DefaultPath}: {exception.Message}");
            return 1;
        }

        var userConfig = UserConfig.Load(UserConfig.DefaultPath);

        using var loggerProvider = CreateLoggerProvider(mainConfig);
        using var loggerFactory = new PcatLoggerFactory(loggerProvider);

        var logger = loggerFactory.CreateLogger("Photonicat.OpenWrt.Daemon");

        if (options.Distro)
        {
            logger.LogDebug("The --distro flag is accepted for compatibility and has no effect.");
        }

        if (options.Daemonize && !TryDaemonize(logger))
        {
            return 1;
        }

        await using var daemon = new PcatDaemon(mainConfig, userConfig, loggerFactory, TimeProvider.System);
        using var cancellation = new CancellationTokenSource();

        Console.CancelKeyPress += (_, eventArgs) =>
        {
            eventArgs.Cancel = true;
            cancellation.Cancel();
        };

        try
        {
            await daemon.RunAsync(cancellation.Token);
        }
        catch (Exception exception)
        {
            logger.LogError(exception, "The daemon stopped with an error.");
            return 1;
        }

        return 0;
    }

    private static PcatLoggerProvider CreateLoggerProvider(MainConfig mainConfig)
    {
        TextWriter? file = null;

        if (mainConfig.OutputLog)
        {
            try
            {
                file = new StreamWriter("/tmp/pcat-manager.log", append: false)
                {
                    AutoFlush = true,
                };
            }
            catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
            {
                Console.Error.WriteLine($"Failed to open the log file: {exception.Message}");
            }
        }

        return new PcatLoggerProvider(Console.Error, file, TimeProvider.System);
    }

    private static bool TryDaemonize(ILogger logger)
    {
        if (!OperatingSystem.IsLinux())
        {
            logger.LogWarning("Daemonizing is only supported on Linux; continuing in the foreground.");
            return true;
        }

        if (NativeMethods.Daemonize(0, 0) != 0)
        {
            logger.LogError("Failed to daemonize (errno {Error}).", Marshal.GetLastPInvokeError());
            return false;
        }

        return true;
    }
}
