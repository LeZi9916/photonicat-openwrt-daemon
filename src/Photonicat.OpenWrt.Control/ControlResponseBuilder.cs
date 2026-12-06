using Microsoft.Extensions.Logging;
using System;
using System.Buffers;
using System.Text.Json;

namespace Photonicat.OpenWrt.Control;

/// <summary>
/// Turns a control request into a response.
/// </summary>
/// <remarks>
/// Invalid JSON, a missing command field and unknown commands produce no response at all, which is
/// the baseline behaviour clients compensate for with their own timeout.
/// </remarks>
public sealed class ControlResponseBuilder
{
    private readonly IControlCommandDispatcher _dispatcher;
    private readonly ILogger _logger;

    /// <summary>
    /// Initializes a new instance of the <see cref="ControlResponseBuilder"/> class.
    /// </summary>
    /// <param name="dispatcher">Dispatcher that resolves command handlers.</param>
    /// <param name="logger">Logger used for diagnostics.</param>
    /// <exception cref="ArgumentNullException">Thrown when one of the arguments is <see langword="null"/>.</exception>
    public ControlResponseBuilder(IControlCommandDispatcher dispatcher, ILogger logger)
    {
        ArgumentNullException.ThrowIfNull(dispatcher);
        ArgumentNullException.ThrowIfNull(logger);

        _dispatcher = dispatcher;
        _logger = logger;
    }

    /// <summary>
    /// Builds the response for a request.
    /// </summary>
    /// <param name="request">UTF-8 encoded request bytes without the terminator.</param>
    /// <param name="response">Receives the response bytes including the terminating NUL byte.</param>
    /// <param name="deferred">Receives the action that must run after the response was written.</param>
    /// <returns><see langword="true"/> when a response was built.</returns>
    public bool TryBuild(ReadOnlySpan<byte> request, out byte[] response, out Action? deferred)
    {
        response = [];
        deferred = null;

        JsonDocument document;

        try
        {
            document = JsonDocument.Parse(request.ToArray());
        }
        catch (JsonException exception)
        {
            _logger.LogDebug("Control request is not valid JSON: {Message}", exception.Message);
            return false;
        }

        using (document)
        {
            var root = document.RootElement;

            if (root.ValueKind != JsonValueKind.Object ||
                !root.TryGetProperty("command", out var commandElement) ||
                commandElement.ValueKind != JsonValueKind.String)
            {
                _logger.LogDebug("Control request has no command field.");
                return false;
            }

            var command = commandElement.GetString();

            if (string.IsNullOrEmpty(command) || !_dispatcher.TryGetHandler(command, out var handler))
            {
                _logger.LogDebug("Controller got unknown command {Command}.", command);
                return false;
            }

            var buffer = new ArrayBufferWriter<byte>();

            using (var writer = new Utf8JsonWriter(buffer))
            {
                writer.WriteStartObject();
                writer.WriteString("command", command);
                writer.WriteNumber("code", 0);
                deferred = handler(root, writer);
                writer.WriteEndObject();
            }

            var json = buffer.WrittenSpan;
            response = new byte[json.Length + 1];
            json.CopyTo(response);
            response[^1] = ControlProtocol.MessageTerminator;

            return true;
        }
    }
}
