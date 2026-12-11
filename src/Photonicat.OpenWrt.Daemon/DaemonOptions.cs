using System;
using System.Collections.Generic;

namespace Photonicat.OpenWrt.Daemon;

/// <summary>
/// Command line options of the daemon.
/// </summary>
public sealed class DaemonOptions
{
    /// <summary>Gets a value indicating whether the process should detach from the terminal.</summary>
    public bool Daemonize { get; private set; }

    /// <summary>
    /// Gets a value indicating whether the process should print its version and stop.
    /// </summary>
    /// <remarks>
    /// The daemon answers this before it loads the configuration, takes the instance lock, opens a log
    /// or detaches, so the answer never depends on the state of the device.
    /// </remarks>
    public bool ShowVersion { get; private set; }

    /// <summary>
    /// Gets a value indicating whether the compatibility flag of the baseline was passed.
    /// </summary>
    /// <remarks>
    /// The baseline flag disabled the routing threads and the network status LED timer. Both are
    /// gone, so the flag is accepted and ignored to keep existing start scripts working.
    /// </remarks>
    public bool Distro { get; private set; }

    /// <summary>
    /// Parses the command line.
    /// </summary>
    /// <param name="args">Arguments passed to the process.</param>
    /// <returns>The parsed options; unknown arguments are ignored like the baseline does.</returns>
    /// <exception cref="ArgumentNullException">Thrown when <paramref name="args"/> is <see langword="null"/>.</exception>
    public static DaemonOptions Parse(IReadOnlyList<string> args)
    {
        ArgumentNullException.ThrowIfNull(args);

        var options = new DaemonOptions();

        foreach (var arg in args)
        {
            switch (arg)
            {
                case "-D":
                case "--daemon":
                    options.Daemonize = true;
                    break;

                case "--distro":
                    options.Distro = true;
                    break;

                case "--version":
                    options.ShowVersion = true;
                    break;

                default:
                    break;
            }
        }

        return options;
    }
}
