using System;

namespace Photonicat.OpenWrt.Pmu;

/// <summary>
/// Host operations the PMU manager needs, abstracted so that the manager can be tested.
/// </summary>
public interface IPmuHost
{
    /// <summary>
    /// Creates a directory and every missing parent directory.
    /// </summary>
    /// <param name="path">Directory to create.</param>
    void EnsureDirectory(string path);

    /// <summary>
    /// Writes text to a file, replacing its previous contents.
    /// </summary>
    /// <param name="path">Path of the file.</param>
    /// <param name="contents">Text to write.</param>
    void WriteAllText(string path, string contents);

    /// <summary>
    /// Determines whether a file exists.
    /// </summary>
    /// <param name="path">Path to test.</param>
    /// <returns><see langword="true"/> when the file exists.</returns>
    bool FileExists(string path);

    /// <summary>
    /// Starts a command without waiting for it to finish.
    /// </summary>
    /// <param name="command">Command to start.</param>
    /// <returns><see langword="true"/> when the command was started.</returns>
    bool StartProcess(string command);

    /// <summary>
    /// Sets the host wall clock.
    /// </summary>
    /// <param name="timestamp">Timestamp to apply.</param>
    /// <returns><see langword="true"/> when the clock was set.</returns>
    bool SetSystemTime(DateTimeOffset timestamp);
}
