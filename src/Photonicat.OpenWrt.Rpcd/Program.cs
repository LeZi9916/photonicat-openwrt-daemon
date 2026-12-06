using System;
using System.Buffers;
using System.IO;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;
using Photonicat.OpenWrt.Control;

namespace Photonicat.OpenWrt.Rpcd;

/// <summary>
/// Entry point of the rpcd exec plugin that exposes the daemon on ubus.
/// </summary>
/// <remarks>
/// rpcd invokes the plugin twice: <c>list</c> prints the method signatures, and
/// <c>call &lt;method&gt;</c> reads the ubus arguments as one JSON object from standard input and
/// expects one JSON object on standard output. Every diagnostic goes to standard error.
/// </remarks>
public static class Program
{
    private static readonly TimeSpan s_requestTimeout = TimeSpan.FromSeconds(2);

    /// <summary>
    /// Runs the plugin.
    /// </summary>
    /// <param name="args">Arguments passed by rpcd.</param>
    /// <returns>Zero on success, one on failure.</returns>
    public static async Task<int> Main(string[] args)
    {
        if (args.Length >= 1 && string.Equals(args[0], "list", StringComparison.Ordinal))
        {
            Console.Out.Write(RpcdMethodCatalog.CreateSignatureJson());
            Console.Out.Flush();
            return 0;
        }

        if (args.Length < 2 || !string.Equals(args[0], "call", StringComparison.Ordinal))
        {
            Console.Error.WriteLine("usage: pcat list | pcat call <method>");
            return 1;
        }

        using var cancellation = new CancellationTokenSource(s_requestTimeout);

        JsonElement arguments;

        try
        {
            arguments = await ReadArgumentsAsync(cancellation.Token);
        }
        catch (Exception exception) when (exception is JsonException or OperationCanceledException or IOException)
        {
            Console.Error.WriteLine($"failed to read the request: {exception.Message}");
            return 1;
        }

        if (!RpcdMethodCatalog.TryBuildRequest(args[1], arguments, out var request))
        {
            Console.Error.WriteLine($"unknown method {args[1]}");
            return 1;
        }

        var client = new ControlClient(ControlProtocol.DefaultSocketPath);
        var response = await client.SendAsync(request, s_requestTimeout, cancellation.Token);

        if (response is null)
        {
            Console.Error.WriteLine("the daemon did not answer");
            return 1;
        }

        using var output = Console.OpenStandardOutput();
        await output.WriteAsync(response, cancellation.Token);
        await output.FlushAsync(cancellation.Token);

        return 0;
    }

    private static async Task<JsonElement> ReadArgumentsAsync(CancellationToken cancellationToken)
    {
        using var input = Console.OpenStandardInput();
        var buffer = new byte[4096];
        var accumulated = new ArrayBufferWriter<byte>();

        while (true)
        {
            var read = await input.ReadAsync(buffer, cancellationToken);

            if (read == 0)
            {
                break;
            }

            accumulated.Write(buffer.AsSpan(0, read));

            var document = TryParse(accumulated.WrittenSpan);

            if (document is not null)
            {
                using (document)
                {
                    return document.RootElement.Clone();
                }
            }
        }

        if (accumulated.WrittenCount == 0)
        {
            return default;
        }

        using var parsed = JsonDocument.Parse(accumulated.WrittenSpan.ToArray());
        return parsed.RootElement.Clone();
    }

    private static JsonDocument? TryParse(ReadOnlySpan<byte> json)
    {
        try
        {
            return JsonDocument.Parse(json.ToArray());
        }
        catch (JsonException)
        {
            return null;
        }
    }
}
