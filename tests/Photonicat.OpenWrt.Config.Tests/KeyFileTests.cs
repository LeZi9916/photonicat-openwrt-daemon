using Photonicat.OpenWrt.Config;
using System;
using Xunit;

namespace Photonicat.OpenWrt.Config.Tests;

/// <summary>
/// Tests for <see cref="KeyFile"/>.
/// </summary>
public sealed class KeyFileTests
{
    private const string SampleText = """
        # comment line
        ; another comment
        [PowerManager]
        SerialDevice = /dev/ttyS4
        SerialBaud=115200
        BatteryDischargeTableNormal=4100;4040;3980
        Broken=abc
        Empty=

        [Debug]
        OutputLog=1
        """;

    [Fact]
    public void Parse_ReadsSectionsKeysAndComments()
    {
        var keyFile = KeyFile.Parse(SampleText);

        Assert.True(keyFile.HasSection("PowerManager"));
        Assert.True(keyFile.HasKey("PowerManager", "SerialBaud"));
        Assert.False(keyFile.HasKey("PowerManager", "Missing"));
        Assert.Equal("/dev/ttyS4", keyFile.GetString("PowerManager", "SerialDevice"));
        Assert.Equal(115200, keyFile.GetInteger("PowerManager", "SerialBaud"));
        Assert.Equal(1, keyFile.GetInteger("Debug", "OutputLog"));
    }

    [Fact]
    public void GetInteger_MissingOrInvalidKey_ReturnsZero()
    {
        var keyFile = KeyFile.Parse(SampleText);

        Assert.Equal(0, keyFile.GetInteger("PowerManager", "Missing"));
        Assert.Equal(0, keyFile.GetInteger("PowerManager", "Broken"));
        Assert.Equal(0, keyFile.GetInteger("Missing", "SerialBaud"));
    }

    [Fact]
    public void GetString_MissingKey_ReturnsNull()
    {
        var keyFile = KeyFile.Parse(SampleText);

        Assert.Null(keyFile.GetString("PowerManager", "Missing"));
        Assert.Null(keyFile.GetString("Missing", "SerialDevice"));
    }

    [Fact]
    public void GetIntegerList_ParsesSemicolonSeparatedValues()
    {
        var keyFile = KeyFile.Parse(SampleText);

        var values = keyFile.GetIntegerList("PowerManager", "BatteryDischargeTableNormal");

        Assert.NotNull(values);
        Assert.Equal([4100, 4040, 3980], values);
    }

    [Fact]
    public void GetIntegerList_InvalidValue_ReturnsNull()
    {
        var keyFile = KeyFile.Parse("[Section]\nValues=1;two;3\n");

        Assert.Null(keyFile.GetIntegerList("Section", "Values"));
    }

    [Fact]
    public void GetIntegerList_MissingOrEmptyKey_ReturnsNull()
    {
        var keyFile = KeyFile.Parse(SampleText);

        Assert.Null(keyFile.GetIntegerList("PowerManager", "Missing"));
        Assert.Null(keyFile.GetIntegerList("PowerManager", "Empty"));
    }

    [Fact]
    public void Parse_KeysBeforeAnySection_AreIgnored()
    {
        var keyFile = KeyFile.Parse("Orphan=1\n[Section]\nKey=2\n");

        Assert.False(keyFile.HasSection(string.Empty));
        Assert.Equal(2, keyFile.GetInteger("Section", "Key"));
    }

    [Fact]
    public void Parse_LineWithoutSeparator_IsIgnored()
    {
        var keyFile = KeyFile.Parse("[Section]\nNoSeparator\nKey=3\n");

        Assert.False(keyFile.HasKey("Section", "NoSeparator"));
        Assert.Equal(3, keyFile.GetInteger("Section", "Key"));
    }

    [Fact]
    public void ToText_RendersSectionsInInsertionOrder()
    {
        var keyFile = new KeyFile();
        keyFile.SetInteger("Schedule", "EnableBits0", 16);
        keyFile.SetString("General", "Name", "value");

        var text = keyFile.ToText();

        Assert.Equal("[Schedule]\nEnableBits0=16\n\n[General]\nName=value\n", text);
    }

    [Fact]
    public void ToText_RoundTripsThroughParse()
    {
        var keyFile = new KeyFile();
        keyFile.SetInteger("Schedule", "Date0", 20261224);
        keyFile.SetInteger("General", "ChargerOnAutoStart", 1);

        var parsed = KeyFile.Parse(keyFile.ToText());

        Assert.Equal(20261224, parsed.GetInteger("Schedule", "Date0"));
        Assert.Equal(1, parsed.GetInteger("General", "ChargerOnAutoStart"));
    }

    [Fact]
    public void Parse_NullText_Throws()
    {
        Assert.Throws<ArgumentNullException>(() => KeyFile.Parse(null!));
    }
}
