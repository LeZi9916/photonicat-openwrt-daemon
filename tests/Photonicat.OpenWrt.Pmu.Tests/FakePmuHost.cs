using Photonicat.OpenWrt.Pmu;
using System;
using System.Collections.Generic;

namespace Photonicat.OpenWrt.Pmu.Tests;

/// <summary>
/// Host double that records every side effect the manager requests.
/// </summary>
public sealed class FakePmuHost : IPmuHost
{
    /// <summary>Gets the directories the manager asked for.</summary>
    public List<string> Directories { get; } = [];

    /// <summary>Gets the file writes, keyed by path and in write order.</summary>
    public Dictionary<string, List<string>> Writes { get; } = new(StringComparer.Ordinal);

    /// <summary>Gets the commands the manager started.</summary>
    public List<string> StartedProcesses { get; } = [];

    /// <summary>Gets the wall clock values the manager applied.</summary>
    public List<DateTimeOffset> SystemTimes { get; } = [];

    /// <inheritdoc />
    public void EnsureDirectory(string path)
    {
        Directories.Add(path);
    }

    /// <inheritdoc />
    public void WriteAllText(string path, string contents)
    {
        if (!Writes.TryGetValue(path, out var entries))
        {
            entries = [];
            Writes.Add(path, entries);
        }

        entries.Add(contents);
    }

    /// <inheritdoc />
    public bool FileExists(string path)
    {
        return false;
    }

    /// <inheritdoc />
    public bool StartProcess(string command)
    {
        StartedProcesses.Add(command);
        return true;
    }

    /// <inheritdoc />
    public bool SetSystemTime(DateTimeOffset timestamp)
    {
        SystemTimes.Add(timestamp);
        return true;
    }

    /// <summary>
    /// Returns the writes recorded for a path.
    /// </summary>
    /// <param name="path">Path to look up.</param>
    /// <returns>The recorded writes, or an empty list.</returns>
    public IReadOnlyList<string> WritesFor(string path)
    {
        return Writes.TryGetValue(path, out var entries) ? entries : [];
    }
}
