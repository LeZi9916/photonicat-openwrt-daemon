using Photonicat.OpenWrt.Control;
using System;
using System.Text;
using Xunit;

namespace Photonicat.OpenWrt.Control.Tests;

/// <summary>
/// Tests for <see cref="ControlMessageReader"/>.
/// </summary>
public sealed class ControlMessageReaderTests
{
    [Fact]
    public void TryRead_SingleTerminatedMessage_ReturnsTheMessage()
    {
        var reader = new ControlMessageReader();
        reader.Append(Encoding.UTF8.GetBytes("{\"command\":\"pmu-status\"}\0"));

        Assert.True(reader.TryRead(out var message));
        Assert.Equal("{\"command\":\"pmu-status\"}", Encoding.UTF8.GetString(message));
        Assert.Equal(0, reader.BufferedLength);
    }

    [Fact]
    public void TryRead_TwoMessagesInOneAppend_ReturnsBoth()
    {
        var reader = new ControlMessageReader();
        reader.Append(Encoding.UTF8.GetBytes("first\0second\0"));

        Assert.True(reader.TryRead(out var first));
        var firstText = Encoding.UTF8.GetString(first);
        Assert.True(reader.TryRead(out var second));
        var secondText = Encoding.UTF8.GetString(second);

        Assert.Equal("first", firstText);
        Assert.Equal("second", secondText);
        Assert.False(reader.TryRead(out _));
    }

    [Fact]
    public void TryRead_MessageSplitAcrossAppends_WaitsForTheTerminator()
    {
        var reader = new ControlMessageReader();
        reader.Append(Encoding.UTF8.GetBytes("par"));

        Assert.False(reader.TryRead(out _));
        Assert.Equal(3, reader.BufferedLength);

        reader.Append(Encoding.UTF8.GetBytes("tial\0"));

        Assert.True(reader.TryRead(out var message));
        Assert.Equal("partial", Encoding.UTF8.GetString(message));
    }

    [Fact]
    public void TryRead_EmptyMessages_AreSkipped()
    {
        var reader = new ControlMessageReader();
        reader.Append(Encoding.UTF8.GetBytes("\0\0value\0"));

        Assert.True(reader.TryRead(out var message));
        Assert.Equal("value", Encoding.UTF8.GetString(message));
        Assert.False(reader.TryRead(out _));
    }

    [Fact]
    public void TryRead_UnterminatedMessage_KeepsTheBytes()
    {
        var reader = new ControlMessageReader();
        reader.Append(Encoding.UTF8.GetBytes("value"));

        Assert.False(reader.TryRead(out _));
        Assert.Equal(5, reader.BufferedLength);
    }

    [Fact]
    public void Append_BeyondTheLimit_DropsTheOldestBytes()
    {
        var reader = new ControlMessageReader();
        var data = new byte[ControlProtocol.InputBufferLimit + ControlProtocol.InputBufferDropLength];
        data.AsSpan().Fill((byte)'x');

        reader.Append(data);
        reader.Append([0]);

        Assert.True(reader.BufferedLength <= ControlProtocol.InputBufferLimit + 1);
    }

    [Fact]
    public void Clear_DiscardsBufferedBytes()
    {
        var reader = new ControlMessageReader();
        reader.Append(Encoding.UTF8.GetBytes("value"));
        reader.Clear();

        Assert.Equal(0, reader.BufferedLength);
        Assert.False(reader.TryRead(out _));
    }

    [Fact]
    public void Constructor_NonPositiveCapacity_Throws()
    {
        Assert.Throws<ArgumentOutOfRangeException>(() => new ControlMessageReader(0));
    }
}
