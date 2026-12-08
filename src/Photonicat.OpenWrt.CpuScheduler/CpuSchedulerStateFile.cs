using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Text;

namespace Photonicat.OpenWrt.CpuScheduler;

/// <summary>
/// One trip point the scheduler changed and has to restore.
/// </summary>
/// <param name="ZoneType">Type of the thermal zone.</param>
/// <param name="Index">Index of the trip point.</param>
/// <param name="TemperatureCelsius">Temperature the trip point had, in degrees Celsius.</param>
public readonly record struct ThermalTripRestore(string ZoneType, int Index, int TemperatureCelsius);

/// <summary>
/// The state the scheduler found before it took over, so that it can be restored.
/// </summary>
/// <param name="Governor">Governor the policy used.</param>
/// <param name="MinimumFrequencyKHz">Lower frequency limit of the policy, in kilohertz.</param>
/// <param name="MaximumFrequencyKHz">Upper frequency limit of the policy, in kilohertz.</param>
/// <param name="OnlineCpus">Indexes of the CPUs that were online.</param>
/// <param name="Trips">Trip points the scheduler may have changed.</param>
public sealed record CpuSchedulerRestorePoint(
    string Governor,
    int MinimumFrequencyKHz,
    int MaximumFrequencyKHz,
    IReadOnlyList<int> OnlineCpus,
    IReadOnlyList<ThermalTripRestore> Trips);

/// <summary>
/// Reads and writes the restore point the scheduler keeps on disk for an unclean shutdown.
/// </summary>
/// <remarks>
/// The file only holds runtime state and is never part of the repository. It exists so that a
/// crashed daemon cannot leave the device with a pinned frequency, offline cores or raised thermal
/// trips: the next start reads it and puts the kernel back the way it was. The format is a plain
/// <c>KEY=value</c> list so that the shell watchdog of the package can restore the same state
/// without a JSON parser.
/// </remarks>
public static class CpuSchedulerStateFile
{
    private const string GovernorKey = "GOVERNOR";
    private const string MinimumKey = "MIN_FREQ_KHZ";
    private const string MaximumKey = "MAX_FREQ_KHZ";
    private const string OnlineKey = "ONLINE_CPUS";
    private const string TripKey = "TRIP";

    /// <summary>
    /// Writes a restore point.
    /// </summary>
    /// <param name="path">Path of the state file.</param>
    /// <param name="point">Restore point to write.</param>
    /// <param name="error">Receives the reason when the file cannot be written.</param>
    /// <returns><see langword="true"/> when the file was written.</returns>
    /// <exception cref="ArgumentException">Thrown when <paramref name="path"/> is empty.</exception>
    /// <exception cref="ArgumentNullException">Thrown when <paramref name="point"/> is <see langword="null"/>.</exception>
    public static bool TryWrite(string path, CpuSchedulerRestorePoint point, out string? error)
    {
        ArgumentException.ThrowIfNullOrEmpty(path);
        ArgumentNullException.ThrowIfNull(point);

        error = null;

        var builder = new StringBuilder();
        builder.Append("# pcat cpu scheduler restore point\n");
        builder.Append(GovernorKey).Append('=').Append(point.Governor).Append('\n');
        builder.Append(MinimumKey).Append('=').Append(Format(point.MinimumFrequencyKHz)).Append('\n');
        builder.Append(MaximumKey).Append('=').Append(Format(point.MaximumFrequencyKHz)).Append('\n');
        builder.Append(OnlineKey).Append('=');

        foreach (var cpu in point.OnlineCpus)
        {
            builder.Append(Format(cpu)).Append(' ');
        }

        builder.Append('\n');

        foreach (var trip in point.Trips)
        {
            builder.Append(TripKey).Append('=')
                .Append(trip.ZoneType).Append(' ')
                .Append(Format(trip.Index)).Append(' ')
                .Append(Format(trip.TemperatureCelsius)).Append('\n');
        }

        try
        {
            WriteAtomic(path, builder.ToString());
            return true;
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
        {
            error = exception.Message;
            return false;
        }
    }

    /// <summary>
    /// Reads a restore point.
    /// </summary>
    /// <param name="path">Path of the state file.</param>
    /// <returns>The restore point, or <see langword="null"/> when the file is missing or unusable.</returns>
    /// <exception cref="ArgumentException">Thrown when <paramref name="path"/> is empty.</exception>
    public static CpuSchedulerRestorePoint? TryRead(string path)
    {
        ArgumentException.ThrowIfNullOrEmpty(path);

        string[] lines;

        try
        {
            if (!File.Exists(path))
            {
                return null;
            }

            lines = File.ReadAllLines(path);
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
        {
            return null;
        }

        string? governor = null;
        var minimum = 0;
        var maximum = 0;
        var cpus = new List<int>();
        var trips = new List<ThermalTripRestore>();

        foreach (var line in lines)
        {
            if (line.Length == 0 || line[0] == '#')
            {
                continue;
            }

            var separator = line.IndexOf('=', StringComparison.Ordinal);

            if (separator <= 0)
            {
                continue;
            }

            var key = line[..separator];
            var value = line[(separator + 1)..].Trim();

            switch (key)
            {
                case GovernorKey:
                    governor = value;
                    break;

                case MinimumKey:
                    minimum = ParseInt32(value);
                    break;

                case MaximumKey:
                    maximum = ParseInt32(value);
                    break;

                case OnlineKey:
                    foreach (var token in value.Split(' ', StringSplitOptions.RemoveEmptyEntries))
                    {
                        var cpu = ParseInt32(token);

                        if (cpu >= 0)
                        {
                            cpus.Add(cpu);
                        }
                    }

                    break;

                case TripKey:
                    var parts = value.Split(' ', StringSplitOptions.RemoveEmptyEntries);

                    if (parts.Length == 3)
                    {
                        trips.Add(new ThermalTripRestore(parts[0], ParseInt32(parts[1]), ParseInt32(parts[2])));
                    }

                    break;

                default:
                    break;
            }
        }

        if (governor is null)
        {
            return null;
        }

        return new CpuSchedulerRestorePoint(governor, minimum, maximum, cpus, trips);
    }

    /// <summary>
    /// Deletes the state file when it exists.
    /// </summary>
    /// <param name="path">Path of the state file.</param>
    public static void TryDelete(string path)
    {
        ArgumentException.ThrowIfNullOrEmpty(path);

        try
        {
            if (File.Exists(path))
            {
                File.Delete(path);
            }
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
        {
            // A stale state file only costs one more restore attempt on the next start.
        }
    }

    /// <summary>Publishes a complete file by renaming a temporary sibling.</summary>
    /// <param name="path">Destination path.</param>
    /// <param name="content">File contents.</param>
    /// <exception cref="IOException">Thrown when the file cannot be written or published.</exception>
    /// <exception cref="UnauthorizedAccessException">Thrown when the directory or file is inaccessible.</exception>
    internal static void WriteAtomic(string path, string content)
    {
        var temporaryPath = $"{path}.{Path.GetRandomFileName()}";
        var stream = new FileStream(temporaryPath, FileMode.CreateNew, FileAccess.Write, FileShare.None);

        try
        {
            using (stream)
            using (var writer = new StreamWriter(stream))
            {
                writer.Write(content);
            }

            File.Move(temporaryPath, path, overwrite: true);
        }
        catch
        {
            TryDelete(temporaryPath);
            throw;
        }
    }

    private static string Format(int value)
    {
        return value.ToString(CultureInfo.InvariantCulture);
    }

    private static int ParseInt32(string value)
    {
        return int.TryParse(value, NumberStyles.Integer, CultureInfo.InvariantCulture, out var parsed) ? parsed : 0;
    }
}
