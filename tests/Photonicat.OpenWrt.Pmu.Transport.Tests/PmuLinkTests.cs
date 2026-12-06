using Microsoft.Extensions.Logging.Abstractions;
using Photonicat.OpenWrt.Pmu.Protocol;
using Photonicat.OpenWrt.Pmu.Transport;
using Photonicat.OpenWrt.TestSupport;
using System;
using System.Collections.Generic;
using Xunit;

namespace Photonicat.OpenWrt.Pmu.Transport.Tests;

/// <summary>
/// Tests for <see cref="PmuLink"/>.
/// </summary>
public sealed class PmuLinkTests
{
    private static readonly long s_oneSecond = PmuProtocolConstants.CommandTimeoutMicroseconds;

    [Fact]
    public void ProcessOnce_OpenPort_WritesTheQueuedCommand()
    {
        var fixture = new Fixture();

        Assert.True(fixture.Link.Enqueue(PmuCommand.Heartbeat, ReadOnlyMemory<byte>.Empty, needsAck: false));
        fixture.Link.ProcessOnce();

        Assert.Equal(EncodeHostFrame(PmuCommand.Heartbeat, frameNumber: 0, needsAck: false), fixture.Port.Written.ToArray());
        Assert.Equal(0, fixture.Link.PendingCommandCount);
    }

    [Fact]
    public void ProcessOnce_AcknowledgedCommand_RaisesCompletionAndStopsRetrying()
    {
        var fixture = new Fixture();
        var completed = new List<(PmuCommand Command, bool Acknowledged)>();
        fixture.Link.CommandCompleted += (command, acknowledged) => completed.Add((command, acknowledged));

        fixture.Link.Enqueue(PmuCommand.PmuFirmwareVersionGet, ReadOnlyMemory<byte>.Empty, needsAck: true);
        fixture.Link.ProcessOnce();
        fixture.Port.QueueInbound(EncodePmuFrame(PmuCommand.PmuFirmwareVersionGetAck, frameNumber: 0));
        fixture.Link.ProcessOnce();

        Assert.Single(completed);
        Assert.Equal(PmuCommand.PmuFirmwareVersionGet, completed[0].Command);
        Assert.True(completed[0].Acknowledged);
    }

    [Fact]
    public void ProcessOnce_AcknowledgementWithWrongFrameNumber_IsIgnored()
    {
        var fixture = new Fixture();
        var completed = new List<(PmuCommand Command, bool Acknowledged)>();
        fixture.Link.CommandCompleted += (command, acknowledged) => completed.Add((command, acknowledged));

        fixture.Link.Enqueue(PmuCommand.PmuFirmwareVersionGet, ReadOnlyMemory<byte>.Empty, needsAck: true);
        fixture.Link.ProcessOnce();
        fixture.Port.QueueInbound(EncodePmuFrame(PmuCommand.PmuFirmwareVersionGetAck, frameNumber: 99));
        fixture.Link.ProcessOnce();

        Assert.Empty(completed);
    }

    [Fact]
    public void ProcessOnce_UnacknowledgedCommand_IsRetriedThreeTimesAndThenDropped()
    {
        var fixture = new Fixture();
        var completed = new List<(PmuCommand Command, bool Acknowledged)>();
        fixture.Link.CommandCompleted += (command, acknowledged) => completed.Add((command, acknowledged));

        fixture.Link.Enqueue(PmuCommand.PmuFirmwareVersionGet, ReadOnlyMemory<byte>.Empty, needsAck: true);
        fixture.Link.ProcessOnce();

        for (var retry = 0; retry < PmuProtocolConstants.CommandRetryCount; retry++)
        {
            fixture.Time.Advance(s_oneSecond + 1);
            fixture.Link.ProcessOnce();
        }

        var frameLength = PmuProtocolConstants.MinimumFrameLength;
        Assert.Equal(PmuProtocolConstants.CommandRetryCount * frameLength, fixture.Port.Written.Count);
        Assert.Single(completed);
        Assert.False(completed[0].Acknowledged);
    }

    [Fact]
    public void ProcessOnce_BeforeTheRetryWindow_DoesNotResend()
    {
        var fixture = new Fixture();
        fixture.Link.Enqueue(PmuCommand.PmuFirmwareVersionGet, ReadOnlyMemory<byte>.Empty, needsAck: true);
        fixture.Link.ProcessOnce();
        var afterFirstWrite = fixture.Port.Written.Count;

        fixture.Time.Advance(s_oneSecond / 2);
        fixture.Link.ProcessOnce();

        Assert.Equal(afterFirstWrite, fixture.Port.Written.Count);
        Assert.False(fixture.Link.WantsWrite);
    }

    [Fact]
    public void ProcessOnce_CommandWithoutAcknowledgement_IsWrittenOnce()
    {
        var fixture = new Fixture();
        var completed = new List<(PmuCommand Command, bool Acknowledged)>();
        fixture.Link.CommandCompleted += (command, acknowledged) => completed.Add((command, acknowledged));

        fixture.Link.Enqueue(PmuCommand.Heartbeat, ReadOnlyMemory<byte>.Empty, needsAck: false);
        fixture.Link.ProcessOnce();
        fixture.Time.Advance(s_oneSecond * 5);
        fixture.Link.ProcessOnce();

        Assert.Single(completed);
        Assert.True(completed[0].Acknowledged);
        Assert.Equal(EncodeHostFrame(PmuCommand.Heartbeat, frameNumber: 0, needsAck: false), fixture.Port.Written.ToArray());
    }

    [Fact]
    public void ProcessOnce_PartialWrites_ContinueOnTheNextIteration()
    {
        var fixture = new Fixture();
        fixture.Port.MaximumWriteChunk = 5;

        fixture.Link.Enqueue(PmuCommand.ChargerOnAutoStart, new byte[] { 0x01 }, needsAck: false);

        for (var iteration = 0; iteration < 8; iteration++)
        {
            fixture.Link.ProcessOnce();
        }

        Assert.Equal(EncodeHostFrame(PmuCommand.ChargerOnAutoStart, frameNumber: 0, needsAck: false, payload: [0x01]), fixture.Port.Written.ToArray());
    }

    [Fact]
    public void Enqueue_MoreCommandsThanTheQueueLimit_DropsTheOldestCommands()
    {
        var fixture = new Fixture();

        for (var index = 0; index < PmuProtocolConstants.CommandQueueLimit + 10; index++)
        {
            Assert.True(fixture.Link.Enqueue(PmuCommand.Heartbeat, ReadOnlyMemory<byte>.Empty, needsAck: false));
        }

        Assert.Equal(PmuProtocolConstants.CommandQueueLimit, fixture.Link.PendingCommandCount);
    }

    [Fact]
    public void Enqueue_PayloadTooLarge_ReturnsFalse()
    {
        var fixture = new Fixture();
        var payload = new byte[PmuProtocolConstants.MaximumPayloadLength + 1];

        Assert.False(fixture.Link.Enqueue(PmuCommand.VoltageThresholdSet, payload, needsAck: true));
    }

    [Fact]
    public void EnqueueAcknowledgement_EchoesTheFrameNumberWithoutConsumingTheCounter()
    {
        var fixture = new Fixture();

        fixture.Link.EnqueueAcknowledgement(PmuCommand.StatusReportAck, 42, ReadOnlyMemory<byte>.Empty);
        fixture.Link.ProcessOnce();
        fixture.Link.Enqueue(PmuCommand.Heartbeat, ReadOnlyMemory<byte>.Empty, needsAck: false);
        fixture.Link.ProcessOnce();

        var expected = new List<byte>();
        expected.AddRange(EncodeHostFrame(PmuCommand.StatusReportAck, frameNumber: 42, needsAck: false));
        expected.AddRange(EncodeHostFrame(PmuCommand.Heartbeat, frameNumber: 0, needsAck: false));

        Assert.Equal(expected.ToArray(), fixture.Port.Written.ToArray());
    }

    [Fact]
    public void ProcessOnce_FrameAddressedToTheHost_IsDispatched()
    {
        var fixture = new Fixture();
        var frames = new List<PmuFrame>();
        fixture.Link.FrameReceived += frames.Add;

        fixture.Port.QueueInbound(EncodePmuFrame(PmuCommand.StatusReport, frameNumber: 7, payload: new byte[18]));
        fixture.Link.ProcessOnce();

        Assert.Single(frames);
        Assert.Equal(PmuCommand.StatusReport, frames[0].Command);
        Assert.Equal(7, frames[0].FrameNumber);
    }

    [Fact]
    public void ProcessOnce_FrameAddressedElsewhere_IsNotDispatched()
    {
        var fixture = new Fixture();
        var frames = new List<PmuFrame>();
        fixture.Link.FrameReceived += frames.Add;

        fixture.Port.QueueInbound(EncodeFrame(0x01, 0x81, PmuCommand.StatusReport, frameNumber: 1, needsAck: false));
        fixture.Link.ProcessOnce();

        Assert.Empty(frames);
    }

    [Fact]
    public void ProcessOnce_ReadError_ClosesThePort()
    {
        var fixture = new Fixture();
        fixture.Port.ReadResultOverride = -1;

        fixture.Link.ProcessOnce();

        Assert.False(fixture.Link.IsOpen);
    }

    [Fact]
    public void ProcessOnce_WriteError_ClosesThePort()
    {
        var fixture = new Fixture();
        fixture.Port.WriteResultOverride = -1;
        fixture.Link.Enqueue(PmuCommand.Heartbeat, ReadOnlyMemory<byte>.Empty, needsAck: false);

        fixture.Link.ProcessOnce();

        Assert.False(fixture.Link.IsOpen);
    }

    [Fact]
    public void TryOpen_Failure_ReturnsFalseAndLeavesThePortClosed()
    {
        var fixture = new Fixture();
        fixture.Link.Close();
        fixture.Port.OpenSucceeds = false;

        Assert.False(fixture.Link.TryOpen("/dev/ttyS4", 115200));
        Assert.False(fixture.Link.IsOpen);
    }

    [Fact]
    public void ProcessOnce_ClosedPort_DoesNotThrow()
    {
        var fixture = new Fixture();
        fixture.Link.Close();

        Assert.Equal(100, fixture.Link.ProcessOnce());
    }

    private static byte[] EncodeHostFrame(
        PmuCommand command,
        ushort frameNumber,
        bool needsAck,
        ReadOnlySpan<byte> payload = default)
    {
        return EncodeFrame(PmuProtocolConstants.HostSource, PmuProtocolConstants.PmuDestination, command, frameNumber, needsAck, payload);
    }

    private static byte[] EncodePmuFrame(
        PmuCommand command,
        ushort frameNumber,
        ReadOnlySpan<byte> payload = default)
    {
        return EncodeFrame(0x81, 0x01, command, frameNumber, needsAck: false, payload);
    }

    private static byte[] EncodeFrame(
        byte source,
        byte destination,
        PmuCommand command,
        ushort frameNumber,
        bool needsAck,
        ReadOnlySpan<byte> payload = default)
    {
        var buffer = new byte[PmuProtocolConstants.MinimumFrameLength + payload.Length];
        Assert.True(PmuFrame.TryEncodeFrame(buffer, source, destination, command, payload, frameNumber, needsAck, out var written));
        return buffer.AsSpan(0, written).ToArray();
    }

    private sealed class Fixture
    {
        public Fixture()
        {
            Port = new FakeSerialPort();
            Time = new FakeTimeProvider();
            Link = new PmuLink(Port, Time, NullLogger<PmuLink>.Instance);
            Assert.True(Link.TryOpen("/dev/ttyS4", 115200));
        }

        public FakeSerialPort Port { get; }

        public FakeTimeProvider Time { get; }

        public PmuLink Link { get; }
    }
}
