using Photonicat.OpenWrt.Config;
using System;
using System.Collections.Generic;
using System.IO;
using Xunit;

namespace Photonicat.OpenWrt.Config.Tests;

/// <summary>
/// Tests for <see cref="UserConfig"/>.
/// </summary>
public sealed class UserConfigTests
{
    private const string SampleText = """
        [Schedule]
        EnableBits0=49
        Date0=20261224
        Time0=1345
        DOWBits0=65
        Action0=1
        EnableBits1=16
        Date1=20260101
        Time1=0000
        DOWBits1=0
        Action1=0

        [General]
        ChargerOnAutoStart=1
        ChargerOnAutoStartTimeout=120

        [Modem]
        APN=example
        """;

    [Fact]
    public void FromKeyFile_ReadsScheduleAndGeneralSection()
    {
        var config = UserConfig.FromKeyFile(KeyFile.Parse(SampleText));

        Assert.True(config.IsValid);
        Assert.False(config.IsDirty);
        Assert.True(config.ChargerOnAutoStart);
        Assert.Equal(120, config.ChargerOnAutoStartTimeout);
        Assert.Equal(2, config.Schedule.Count);

        var first = config.Schedule[0];
        Assert.True(first.Enabled);
        Assert.True(first.Action);
        Assert.Equal(ScheduleEnableBits.Year | ScheduleEnableBits.Minute | ScheduleEnableBits.DayOfWeek, first.EnableBits);
        Assert.Equal(2026, first.Year);
        Assert.Equal(12, first.Month);
        Assert.Equal(24, first.Day);
        Assert.Equal(13, first.Hour);
        Assert.Equal(45, first.Minute);
        Assert.Equal(65, first.DayOfWeekBits);

        var second = config.Schedule[1];
        Assert.True(second.Enabled);
        Assert.False(second.Action);
        Assert.Equal(ScheduleEnableBits.Minute, second.EnableBits);
    }

    [Fact]
    public void FromKeyFile_MissingEnableBits_StopsTheIteration()
    {
        var config = UserConfig.FromKeyFile(KeyFile.Parse(
            "[Schedule]\nEnableBits0=16\nDate0=20260101\nEnableBits2=16\nDate2=20260102\n"));

        Assert.Single(config.Schedule);
        Assert.Equal(2026, config.Schedule[0].Year);
    }

    [Fact]
    public void FromKeyFile_EntryWithoutMinuteBit_IsDisabled()
    {
        var config = UserConfig.FromKeyFile(KeyFile.Parse("[Schedule]\nEnableBits0=3\nDate0=20260101\nTime0=1200\n"));

        Assert.False(config.Schedule[0].Enabled);
        Assert.Equal(ScheduleEnableBits.Year | ScheduleEnableBits.Month, config.Schedule[0].EnableBits);
    }

    [Fact]
    public void Load_MissingFile_ReturnsDefaults()
    {
        var path = Path.Combine(AppContext.BaseDirectory, $"pcat-user-{Guid.NewGuid():N}.conf");

        var config = UserConfig.Load(path);

        Assert.False(config.IsValid);
        Assert.Empty(config.Schedule);
        Assert.False(config.ChargerOnAutoStart);
        Assert.Equal(0, config.ChargerOnAutoStartTimeout);
    }

    [Fact]
    public void ReplaceSchedule_MarksTheConfigurationDirty()
    {
        var config = UserConfig.FromKeyFile(KeyFile.Parse(SampleText));

        config.ReplaceSchedule([CreateEntry()]);

        Assert.True(config.IsDirty);
        Assert.Single(config.Schedule);
    }

    [Fact]
    public void SetChargerOnAutoStart_SameValue_DoesNotMarkDirty()
    {
        var config = UserConfig.FromKeyFile(KeyFile.Parse(SampleText));

        config.SetChargerOnAutoStart(true);
        config.SetChargerOnAutoStartTimeout(120);

        Assert.False(config.IsDirty);
    }

    [Fact]
    public void SetChargerOnAutoStart_ChangedValue_MarksDirty()
    {
        var config = UserConfig.FromKeyFile(KeyFile.Parse(SampleText));

        config.SetChargerOnAutoStart(false);

        Assert.True(config.IsDirty);
        Assert.False(config.ChargerOnAutoStart);
    }

    [Fact]
    public void ToKeyFile_RoundTripsTheSchedule()
    {
        var config = UserConfig.FromKeyFile(KeyFile.Parse(SampleText));

        var reloaded = UserConfig.FromKeyFile(config.ToKeyFile());

        Assert.Equal(config.Schedule.Count, reloaded.Schedule.Count);
        Assert.Equal(config.Schedule[0].Year, reloaded.Schedule[0].Year);
        Assert.Equal(config.Schedule[0].Month, reloaded.Schedule[0].Month);
        Assert.Equal(config.Schedule[0].Day, reloaded.Schedule[0].Day);
        Assert.Equal(config.Schedule[0].Hour, reloaded.Schedule[0].Hour);
        Assert.Equal(config.Schedule[0].Minute, reloaded.Schedule[0].Minute);
        Assert.Equal(config.Schedule[0].DayOfWeekBits, reloaded.Schedule[0].DayOfWeekBits);
        Assert.Equal(config.Schedule[0].EnableBits, reloaded.Schedule[0].EnableBits);
        Assert.Equal(config.Schedule[0].Action, reloaded.Schedule[0].Action);
        Assert.Equal(config.ChargerOnAutoStart, reloaded.ChargerOnAutoStart);
        Assert.Equal(config.ChargerOnAutoStartTimeout, reloaded.ChargerOnAutoStartTimeout);
    }

    [Fact]
    public void Save_WithoutChanges_DoesNotTouchTheFile()
    {
        var path = Path.Combine(AppContext.BaseDirectory, $"pcat-user-{Guid.NewGuid():N}.conf");

        try
        {
            File.WriteAllText(path, SampleText);
            var config = UserConfig.Load(path);

            Assert.True(config.Save(path));
            Assert.Equal(SampleText, File.ReadAllText(path));
        }
        finally
        {
            File.Delete(path);
        }
    }

    [Fact]
    public void Save_WithChanges_RewritesTheWholeFileAndDropsUnknownSections()
    {
        var path = Path.Combine(AppContext.BaseDirectory, $"pcat-user-{Guid.NewGuid():N}.conf");

        try
        {
            File.WriteAllText(path, SampleText);
            var config = UserConfig.Load(path);
            config.ReplaceSchedule([CreateEntry()]);

            Assert.True(config.Save(path));
            Assert.False(config.IsDirty);

            var text = File.ReadAllText(path);

            Assert.DoesNotContain("[Modem]", text, StringComparison.Ordinal);
            Assert.DoesNotContain("APN", text, StringComparison.Ordinal);
            Assert.Contains("EnableBits0=", text, StringComparison.Ordinal);
            Assert.Contains("ChargerOnAutoStartTimeout=120", text, StringComparison.Ordinal);
        }
        finally
        {
            File.Delete(path);
        }
    }

    [Fact]
    public void Save_UnwritablePath_ReturnsFalse()
    {
        var config = new UserConfig();
        config.SetChargerOnAutoStart(true);

        Assert.False(config.Save(Path.Combine(AppContext.BaseDirectory, Guid.NewGuid().ToString("N"), "missing.conf")));
        Assert.True(config.IsDirty);
    }

    [Fact]
    public void ReplaceSchedule_NullEntries_Throws()
    {
        var config = new UserConfig();

        Assert.Throws<ArgumentNullException>(() => config.ReplaceSchedule(null!));
    }

    private static PowerScheduleEntry CreateEntry()
    {
        return new PowerScheduleEntry
        {
            Enabled = true,
            Action = true,
            EnableBits = ScheduleEnableBits.Minute | ScheduleEnableBits.Hour,
            Year = 2026,
            Month = 12,
            Day = 24,
            Hour = 13,
            Minute = 45,
            DayOfWeekBits = 0x41,
        };
    }
}
