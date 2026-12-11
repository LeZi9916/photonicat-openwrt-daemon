using Photonicat.OpenWrt.Daemon;
using System;
using Xunit;

namespace Photonicat.OpenWrt.Daemon.Tests;

/// <summary>
/// Tests for <see cref="DaemonOptions"/>.
/// </summary>
public sealed class DaemonOptionsTests
{
    [Fact]
    public void Parse_NoArguments_ReturnsDefaults()
    {
        var options = DaemonOptions.Parse([]);

        Assert.False(options.Daemonize);
        Assert.False(options.Distro);
        Assert.False(options.ShowVersion);
    }

    [Theory]
    [InlineData("-D")]
    [InlineData("--daemon")]
    public void Parse_DaemonFlag_SetsDaemonize(string argument)
    {
        var options = DaemonOptions.Parse([argument]);

        Assert.True(options.Daemonize);
    }

    [Fact]
    public void Parse_DistroFlag_IsAccepted()
    {
        var options = DaemonOptions.Parse(["--distro"]);

        Assert.True(options.Distro);
    }

    [Fact]
    public void Parse_UnknownArguments_AreIgnored()
    {
        var options = DaemonOptions.Parse(["--unknown", "-x", "value"]);

        Assert.False(options.Daemonize);
        Assert.False(options.Distro);
        Assert.False(options.ShowVersion);
    }

    /// <summary>The version query is parsed as a distinct startup action.</summary>
    [Fact]
    public void Parse_VersionFlag_SetsShowVersion()
    {
        var options = DaemonOptions.Parse(["--version"]);

        Assert.True(options.ShowVersion);
        Assert.False(options.Daemonize);
        Assert.False(options.Distro);
    }

    /// <summary>The version query can appear with the existing command-line flags.</summary>
    [Fact]
    public void Parse_VersionFlag_KeepsTheFlagsAroundIt()
    {
        var options = DaemonOptions.Parse(["-D", "--version", "--distro", "--unknown"]);

        Assert.True(options.ShowVersion);
        Assert.True(options.Daemonize);
        Assert.True(options.Distro);
    }

    [Fact]
    public void Parse_NullArguments_Throws()
    {
        Assert.Throws<ArgumentNullException>(() => DaemonOptions.Parse(null!));
    }
}
