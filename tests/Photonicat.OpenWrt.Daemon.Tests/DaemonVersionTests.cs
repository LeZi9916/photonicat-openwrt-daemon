using Photonicat.OpenWrt.Daemon;
using System.Reflection;
using Xunit;

namespace Photonicat.OpenWrt.Daemon.Tests;

/// <summary>
/// Tests for <see cref="DaemonVersion"/>.
/// </summary>
public sealed class DaemonVersionTests
{
    /// <summary>Version output uses the assembly version metadata without its build suffix.</summary>
    [Fact]
    public void Version_MatchesTheAssemblyInformationalVersionWithoutBuildMetadata()
    {
        var assembly = typeof(DaemonVersion).Assembly;
        var informational = assembly.GetCustomAttribute<AssemblyInformationalVersionAttribute>()?.InformationalVersion;

        if (string.IsNullOrWhiteSpace(informational))
        {
            Assert.Equal(assembly.GetName().Version?.ToString(3), DaemonVersion.Version);
            return;
        }

        Assert.Equal(informational.Split('+')[0].Trim(), DaemonVersion.Version);
    }

    /// <summary>The displayed version contains a version number and omits build metadata.</summary>
    [Fact]
    public void Version_IsNotEmptyAndHasNoBuildMetadata()
    {
        Assert.False(string.IsNullOrWhiteSpace(DaemonVersion.Version));
        Assert.DoesNotContain('+', DaemonVersion.Version);
    }

    /// <summary>The version line includes the executable name followed by the version.</summary>
    [Fact]
    public void VersionText_IsTheProgramNameFollowedByTheVersion()
    {
        Assert.Equal($"{DaemonVersion.ProgramName} {DaemonVersion.Version}", DaemonVersion.VersionText);
    }

    /// <summary>The program name matches the executable installed by OpenWrt.</summary>
    [Fact]
    public void ProgramName_IsThePackagedExecutableName()
    {
        Assert.Equal("pcat-manager", DaemonVersion.ProgramName);
    }
}
