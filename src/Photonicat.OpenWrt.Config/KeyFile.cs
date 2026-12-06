using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Text;

namespace Photonicat.OpenWrt.Config;

/// <summary>
/// Minimal reader and writer for the key file format used by the baseline daemon.
/// </summary>
/// <remarks>
/// The format is the subset of the GLib key file syntax the daemon relies on: <c>[section]</c>
/// headers, <c>key=value</c> entries and <c>#</c> or <c>;</c> comments. Missing keys and values
/// that are not integers read as zero, which matches the baseline behaviour of
/// <c>g_key_file_get_integer</c>.
/// </remarks>
public sealed class KeyFile
{
    private readonly List<string> _sectionOrder = [];
    private readonly Dictionary<string, Dictionary<string, string>> _sections = new(StringComparer.Ordinal);

    /// <summary>
    /// Parses key file text.
    /// </summary>
    /// <param name="text">Text to parse.</param>
    /// <returns>The parsed key file.</returns>
    /// <exception cref="ArgumentNullException">Thrown when <paramref name="text"/> is <see langword="null"/>.</exception>
    public static KeyFile Parse(string text)
    {
        ArgumentNullException.ThrowIfNull(text);

        var keyFile = new KeyFile();
        string? currentSection = null;

        foreach (var rawLine in text.Split('\n'))
        {
            var line = rawLine.Trim();

            if (line.Length == 0 || line[0] == '#' || line[0] == ';')
            {
                continue;
            }

            if (line[0] == '[' && line[^1] == ']')
            {
                currentSection = line[1..^1].Trim();
                keyFile.GetOrAddSection(currentSection);
                continue;
            }

            if (currentSection is null)
            {
                continue;
            }

            var separator = line.IndexOf('=');

            if (separator <= 0)
            {
                continue;
            }

            var key = line[..separator].Trim();
            var value = line[(separator + 1)..].Trim();

            if (key.Length == 0)
            {
                continue;
            }

            keyFile.GetOrAddSection(currentSection)[key] = value;
        }

        return keyFile;
    }

    /// <summary>
    /// Reads and parses a key file from disk.
    /// </summary>
    /// <param name="path">Path of the file to read.</param>
    /// <returns>The parsed key file.</returns>
    /// <exception cref="IOException">Thrown when the file cannot be read.</exception>
    public static KeyFile Load(string path)
    {
        return Parse(File.ReadAllText(path));
    }

    /// <summary>
    /// Determines whether the key file contains the supplied section.
    /// </summary>
    /// <param name="section">Section name.</param>
    /// <returns><see langword="true"/> when the section exists.</returns>
    public bool HasSection(string section)
    {
        return _sections.ContainsKey(section);
    }

    /// <summary>
    /// Determines whether the key file contains the supplied key.
    /// </summary>
    /// <param name="section">Section name.</param>
    /// <param name="key">Key name.</param>
    /// <returns><see langword="true"/> when the key exists.</returns>
    public bool HasKey(string section, string key)
    {
        return _sections.TryGetValue(section, out var values) && values.ContainsKey(key);
    }

    /// <summary>
    /// Reads a string value.
    /// </summary>
    /// <param name="section">Section name.</param>
    /// <param name="key">Key name.</param>
    /// <returns>The value, or <see langword="null"/> when the key is absent.</returns>
    public string? GetString(string section, string key)
    {
        return _sections.TryGetValue(section, out var values) && values.TryGetValue(key, out var value)
            ? value
            : null;
    }

    /// <summary>
    /// Reads an integer value.
    /// </summary>
    /// <param name="section">Section name.</param>
    /// <param name="key">Key name.</param>
    /// <returns>The value, or zero when the key is absent or does not hold an integer.</returns>
    public int GetInteger(string section, string key)
    {
        var value = GetString(section, key);

        return int.TryParse(value, NumberStyles.Integer, CultureInfo.InvariantCulture, out var parsed) ? parsed : 0;
    }

    /// <summary>
    /// Reads a semicolon separated list of integers.
    /// </summary>
    /// <param name="section">Section name.</param>
    /// <param name="key">Key name.</param>
    /// <returns>
    /// The parsed values, or <see langword="null"/> when the key is absent or holds a value that is
    /// not an integer.
    /// </returns>
    public IReadOnlyList<int>? GetIntegerList(string section, string key)
    {
        var value = GetString(section, key);

        if (value is null || value.Length == 0)
        {
            return null;
        }

        var parts = value.Split(';');
        var result = new List<int>(parts.Length);

        foreach (var part in parts)
        {
            if (!int.TryParse(part.Trim(), NumberStyles.Integer, CultureInfo.InvariantCulture, out var parsed))
            {
                return null;
            }

            result.Add(parsed);
        }

        return result;
    }

    /// <summary>
    /// Stores an integer value, creating the section when needed.
    /// </summary>
    /// <param name="section">Section name.</param>
    /// <param name="key">Key name.</param>
    /// <param name="value">Value to store.</param>
    public void SetInteger(string section, string key, int value)
    {
        GetOrAddSection(section)[key] = value.ToString(CultureInfo.InvariantCulture);
    }

    /// <summary>
    /// Stores a string value, creating the section when needed.
    /// </summary>
    /// <param name="section">Section name.</param>
    /// <param name="key">Key name.</param>
    /// <param name="value">Value to store.</param>
    public void SetString(string section, string key, string value)
    {
        GetOrAddSection(section)[key] = value;
    }

    /// <summary>
    /// Renders the key file as text.
    /// </summary>
    /// <returns>The rendered text.</returns>
    public string ToText()
    {
        var builder = new StringBuilder();

        foreach (var section in _sectionOrder)
        {
            if (builder.Length > 0)
            {
                builder.Append('\n');
            }

            builder.Append('[').Append(section).Append("]\n");

            foreach (var pair in _sections[section])
            {
                builder.Append(pair.Key).Append('=').Append(pair.Value).Append('\n');
            }
        }

        return builder.ToString();
    }

    private Dictionary<string, string> GetOrAddSection(string section)
    {
        if (_sections.TryGetValue(section, out var values))
        {
            return values;
        }

        values = new Dictionary<string, string>(StringComparer.Ordinal);
        _sections.Add(section, values);
        _sectionOrder.Add(section);
        return values;
    }
}
