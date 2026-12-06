using Microsoft.Extensions.Logging;
using Photonicat.OpenWrt.Daemon;
using Photonicat.OpenWrt.TestSupport;
using System;
using System.IO;
using Xunit;

namespace Photonicat.OpenWrt.Daemon.Tests;

/// <summary>
/// Tests for <see cref="PcatLoggerProvider"/>.
/// </summary>
public sealed class PcatLoggerProviderTests
{
    [Fact]
    public void Log_Information_WritesToStandardErrorAndToTheFile()
    {
        var fixture = new Fixture();

        fixture.Logger.LogInformation("status {Value}", 42);

        Assert.Contains("INFO", fixture.Error.ToString(), StringComparison.Ordinal);
        Assert.Contains("status 42", fixture.Error.ToString(), StringComparison.Ordinal);
        Assert.Contains("INFO", fixture.File.ToString(), StringComparison.Ordinal);
    }

    [Fact]
    public void Log_Warning_WritesToStandardErrorAndToTheFile()
    {
        var fixture = new Fixture();

        fixture.Logger.LogWarning("port failed");

        Assert.Contains("WARNING", fixture.Error.ToString(), StringComparison.Ordinal);
        Assert.Contains("port failed", fixture.Error.ToString(), StringComparison.Ordinal);
        Assert.Contains("WARNING", fixture.File.ToString(), StringComparison.Ordinal);
    }

    [Fact]
    public void Log_Error_WritesToStandardErrorAndToTheFile()
    {
        var fixture = new Fixture();

        fixture.Logger.LogError(new InvalidOperationException("boom"), "failed");

        Assert.Contains("ERROR", fixture.Error.ToString(), StringComparison.Ordinal);
        Assert.Contains("InvalidOperationException", fixture.Error.ToString(), StringComparison.Ordinal);
        Assert.Contains("ERROR", fixture.File.ToString(), StringComparison.Ordinal);
    }

    [Fact]
    public void Log_Debug_WritesToTheFileOnly()
    {
        var fixture = new Fixture();

        fixture.Logger.LogDebug("detail");

        Assert.DoesNotContain("detail", fixture.Error.ToString(), StringComparison.Ordinal);
        Assert.Contains("DEBUG", fixture.File.ToString(), StringComparison.Ordinal);
        Assert.Contains("detail", fixture.File.ToString(), StringComparison.Ordinal);
    }

    [Fact]
    public void Log_IncludesTheCategoryName()
    {
        var fixture = new Fixture();

        fixture.Logger.LogInformation("message");

        Assert.Contains("Photonicat.OpenWrt.Daemon.Tests", fixture.File.ToString(), StringComparison.Ordinal);
    }

    [Fact]
    public void Constructor_NullErrorWriter_Throws()
    {
        Assert.Throws<ArgumentNullException>(() => new PcatLoggerProvider(null!, null, TimeProvider.System));
    }

    private sealed class Fixture
    {
        public Fixture()
        {
            Error = new StringWriter();
            File = new StringWriter();
            var provider = new PcatLoggerProvider(Error, File, new FakeTimeProvider());
            Logger = provider.CreateLogger("Photonicat.OpenWrt.Daemon.Tests");
        }

        public StringWriter Error { get; }

        public StringWriter File { get; }

        public ILogger Logger { get; }
    }
}
