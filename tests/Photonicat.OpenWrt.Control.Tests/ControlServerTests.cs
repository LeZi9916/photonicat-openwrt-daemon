using Microsoft.Extensions.Logging.Abstractions;
using Photonicat.OpenWrt.Config;
using Photonicat.OpenWrt.Control;
using System;
using System.IO;
using System.Net.Sockets;
using System.Text;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;
using Xunit;

namespace Photonicat.OpenWrt.Control.Tests;

/// <summary>
/// End-to-end tests of <see cref="ControlServer"/> and <see cref="ControlClient"/> over a Unix
/// domain socket. The tests skip themselves when the platform cannot host a Unix socket.
/// </summary>
public sealed class ControlServerTests
{
    [Fact]
    public async Task Server_AnswersAPmuStatusRequest()
    {
        var path = CreateSocketPath();

        if (path is null)
        {
            Assert.Skip("No writable short socket path is available.");
        }

        var dispatcher = CreateDispatcher(out _);

        await using (var server = new ControlServer(path, dispatcher, NullLogger<ControlServer>.Instance))
        {
            if (!TryStart(server))
            {
                Assert.Skip("Unix domain sockets are not available on this platform.");
            }

            var client = new ControlClient(path);
            var response = await client.SendAsync(
                Encoding.UTF8.GetBytes("{\"command\":\"pmu-status\"}"),
                TimeSpan.FromSeconds(5), TestContext.Current.CancellationToken);

            Assert.NotNull(response);

            using var document = JsonDocument.Parse(response);
            Assert.Equal("pmu-status", document.RootElement.GetProperty("command").GetString());
            Assert.Equal(0, document.RootElement.GetProperty("code").GetInt32());
            Assert.Equal(4200, document.RootElement.GetProperty("battery-voltage").GetInt32());
        }

        Assert.False(File.Exists(path));
    }

    [Fact]
    public async Task Server_StaysSilentOnAnUnknownCommand()
    {
        var path = CreateSocketPath();

        if (path is null)
        {
            Assert.Skip("No writable short socket path is available.");
        }

        var dispatcher = CreateDispatcher(out _);

        await using (var server = new ControlServer(path, dispatcher, NullLogger<ControlServer>.Instance))
        {
            if (!TryStart(server))
            {
                Assert.Skip("Unix domain sockets are not available on this platform.");
            }

            var client = new ControlClient(path);
            var response = await client.SendAsync(
                Encoding.UTF8.GetBytes("{\"command\":\"does-not-exist\"}"),
                TimeSpan.FromMilliseconds(300), TestContext.Current.CancellationToken);

            Assert.Null(response);
        }
    }

    [Fact]
    public async Task Server_AnswersEveryMessageOfABatchedWrite()
    {
        var path = CreateSocketPath();

        if (path is null)
        {
            Assert.Skip("No writable short socket path is available.");
        }

        var dispatcher = CreateDispatcher(out _);

        await using (var server = new ControlServer(path, dispatcher, NullLogger<ControlServer>.Instance))
        {
            if (!TryStart(server))
            {
                Assert.Skip("Unix domain sockets are not available on this platform.");
            }

            using var socket = new Socket(AddressFamily.Unix, SocketType.Stream, ProtocolType.Unspecified);
            await socket.ConnectAsync(new UnixDomainSocketEndPoint(path), TestContext.Current.CancellationToken);

            var payload = Encoding.UTF8.GetBytes("{\"command\":\"pmu-status\"}\0{\"command\":\"pmu-fw-version-get\"}\0");
            await socket.SendAsync(payload, SocketFlags.None, TestContext.Current.CancellationToken);

            var reader = new ControlMessageReader();
            var buffer = new byte[ControlProtocol.ReadChunkSize];
            var responses = 0;

            while (responses < 2)
            {
                var read = await socket.ReceiveAsync(buffer.AsMemory(), SocketFlags.None, TestContext.Current.CancellationToken);

                if (read == 0)
                {
                    break;
                }

                reader.Append(buffer.AsSpan(0, read));

                while (reader.TryRead(out var message))
                {
                    using var document = JsonDocument.Parse(message.ToArray());
                    Assert.Equal(0, document.RootElement.GetProperty("code").GetInt32());
                    responses++;
                }
            }

            Assert.Equal(2, responses);
        }
    }

    private static IControlCommandDispatcher CreateDispatcher(out FakePmuManager pmu)
    {
        pmu = new FakePmuManager();
        var userConfig = UserConfig.FromKeyFile(KeyFile.Parse(string.Empty));
        var path = Path.Combine(AppContext.BaseDirectory, $"pcat-user-{Guid.NewGuid():N}.conf");

        return new ControlCommandDispatcher(
            pmu,
            userConfig,
            path,
            new FakeCpuScheduler(),
            NullLogger<ControlCommandDispatcher>.Instance);
    }

    private static string? CreateSocketPath()
    {
        try
        {
            var directory = Path.Combine(Path.GetTempPath(), "pcat");
            Directory.CreateDirectory(directory);

            var path = Path.Combine(directory, $"c{Guid.NewGuid():N}"[..12] + ".sock");

            return path.Length >= 100 ? null : path;
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
        {
            return null;
        }
    }

    private static bool TryStart(ControlServer server)
    {
        try
        {
            server.Start();
            return true;
        }
        catch (Exception exception) when (exception is SocketException or IOException or PlatformNotSupportedException)
        {
            return false;
        }
    }
}
