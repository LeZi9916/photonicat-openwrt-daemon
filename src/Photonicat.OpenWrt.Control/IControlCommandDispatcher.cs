using System;
using System.Text.Json;

namespace Photonicat.OpenWrt.Control;

/// <summary>
/// Handles one control command and writes the command specific response fields.
/// </summary>
/// <param name="request">The request object.</param>
/// <param name="writer">Writer positioned inside the response object.</param>
/// <returns>
/// An action that runs after the response has been written, or <see langword="null"/> when the
/// command has no deferred side effects.
/// </returns>
public delegate Action? ControlCommandHandler(JsonElement request, Utf8JsonWriter writer);

/// <summary>
/// Resolves control command names to their handlers.
/// </summary>
public interface IControlCommandDispatcher
{
    /// <summary>
    /// Looks up the handler of a command.
    /// </summary>
    /// <param name="command">Command name taken from the request.</param>
    /// <param name="handler">Receives the handler when the command is known.</param>
    /// <returns><see langword="true"/> when the command is known.</returns>
    bool TryGetHandler(string command, out ControlCommandHandler handler);
}
