using System;
using System.Diagnostics;
using System.IO;
using System.Runtime.InteropServices;

namespace Photonicat.OpenWrt.Pmu;

/// <summary>
/// Host operations implemented with the file system, the process API and POSIX calls.
/// </summary>
public sealed partial class SystemPmuHost : IPmuHost
{
    /// <inheritdoc />
    public void EnsureDirectory(string path)
    {
        Directory.CreateDirectory(path);
    }

    /// <inheritdoc />
    public void WriteAllText(string path, string contents)
    {
        File.WriteAllText(path, contents);
    }

    /// <inheritdoc />
    public bool FileExists(string path)
    {
        return File.Exists(path);
    }

    /// <inheritdoc />
    public bool StartProcess(string command)
    {
        try
        {
            using var process = Process.Start(new ProcessStartInfo(command)
            {
                UseShellExecute = false,
            });

            return process is not null;
        }
        catch (Exception exception) when (exception is System.ComponentModel.Win32Exception or InvalidOperationException)
        {
            return false;
        }
    }

    /// <inheritdoc />
    public bool SetSystemTime(DateTimeOffset timestamp)
    {
        if (!OperatingSystem.IsLinux())
        {
            return false;
        }

        var value = new TimeValue
        {
            Seconds = timestamp.ToUnixTimeSeconds(),
            Microseconds = 0,
        };

        return SetTimeOfDay(ref value, IntPtr.Zero) == 0;
    }

    [LibraryImport("libc", EntryPoint = "settimeofday", SetLastError = true)]
    private static partial int SetTimeOfDay(ref TimeValue value, IntPtr timezone);

    [StructLayout(LayoutKind.Sequential)]
    private struct TimeValue
    {
        public long Seconds;

        public long Microseconds;
    }
}
