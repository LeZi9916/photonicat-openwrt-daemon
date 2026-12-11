using System;
using System.Reflection;

namespace Photonicat.OpenWrt.Daemon;

/// <summary>
/// Identifies the build of the daemon for the <c>--version</c> output.
/// </summary>
/// <remarks>
/// The version is read from the assembly, so the text a binary reports is the text that was compiled
/// into it. Packaging passes the package version into the build, which keeps the reported version and
/// the installed package version aligned without the daemon reading the package metadata at run time.
/// </remarks>
public static class DaemonVersion
{
    /// <summary>Name of the executable the version output refers to.</summary>
    public const string ProgramName = "pcat-manager";

    /// <summary>Gets the version compiled into the assembly, without the build metadata.</summary>
    public static string Version { get; } = ResolveVersion();

    /// <summary>Gets the single line the daemon writes for <c>--version</c>.</summary>
    public static string VersionText => $"{ProgramName} {Version}";

    /// <summary>
    /// Reads the informational version of the assembly and drops the build metadata.
    /// </summary>
    /// <returns>The version text, or the assembly version when no informational version exists.</returns>
    private static string ResolveVersion()
    {
        var assembly = typeof(DaemonVersion).Assembly;
        var informational = assembly.GetCustomAttribute<AssemblyInformationalVersionAttribute>()?.InformationalVersion;

        if (!string.IsNullOrWhiteSpace(informational))
        {
            var metadata = informational.IndexOf('+', StringComparison.Ordinal);
            var version = (metadata < 0 ? informational : informational[..metadata]).Trim();

            if (version.Length > 0)
            {
                return version;
            }
        }

        var assemblyVersion = assembly.GetName().Version;
        return assemblyVersion is null ? "0.0.0" : assemblyVersion.ToString(3);
    }
}
