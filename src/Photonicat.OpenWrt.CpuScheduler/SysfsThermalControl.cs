using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;

namespace Photonicat.OpenWrt.CpuScheduler;

/// <summary>
/// Reads the thermal zones and writes their trip points through sysfs.
/// </summary>
/// <remarks>
/// The implementation refuses to write a critical trip point, so the emergency shutdown of the
/// kernel keeps working no matter what the scheduler does.
/// </remarks>
public sealed class SysfsThermalControl : IThermalControl
{
    private readonly string _rootPath;

    /// <summary>
    /// Initializes a new instance of the <see cref="SysfsThermalControl"/> class.
    /// </summary>
    /// <param name="rootPath">Directory that holds the thermal zones.</param>
    /// <exception cref="ArgumentException">Thrown when <paramref name="rootPath"/> is empty.</exception>
    public SysfsThermalControl(string rootPath = "/sys/class/thermal")
    {
        ArgumentException.ThrowIfNullOrEmpty(rootPath);
        _rootPath = rootPath;
    }

    /// <inheritdoc />
    public ThermalCapabilities ReadCapabilities(string zoneType)
    {
        var types = new List<string>();
        var policies = new List<string>();
        var canWrite = false;
        int? critical = null;

        foreach (var directory in EnumerateZoneDirectories())
        {
            var type = TryReadText(Path.Combine(directory, "type"))?.Trim();

            if (string.IsNullOrEmpty(type))
            {
                continue;
            }

            types.Add(type);

            if (policies.Count == 0)
            {
                policies = ParseStrings(TryReadText(Path.Combine(directory, "available_policies")));
            }

            if (!string.Equals(type, zoneType, StringComparison.Ordinal))
            {
                continue;
            }

            foreach (var trip in ReadTripsOfDirectory(directory))
            {
                if (trip.Writable && !string.Equals(trip.Type, "critical", StringComparison.Ordinal))
                {
                    canWrite = true;
                }

                if (string.Equals(trip.Type, "critical", StringComparison.Ordinal))
                {
                    critical = trip.TemperatureCelsius;
                }
            }
        }

        return new ThermalCapabilities(types, policies, canWrite, critical);
    }

    /// <inheritdoc />
    public IReadOnlyList<ThermalZoneReading> ReadTemperatures()
    {
        var readings = new List<ThermalZoneReading>();

        foreach (var directory in EnumerateZoneDirectories())
        {
            var type = TryReadText(Path.Combine(directory, "type"))?.Trim();
            var millidegrees = TryReadInteger(Path.Combine(directory, "temp"));

            if (string.IsNullOrEmpty(type) || millidegrees == 0)
            {
                continue;
            }

            readings.Add(new ThermalZoneReading(type, (millidegrees + 500) / 1000));
        }

        return readings;
    }

    /// <inheritdoc />
    public IReadOnlyList<ThermalTrip> ReadTrips(string zoneType)
    {
        var directory = FindZoneDirectory(zoneType);
        return directory is null ? [] : ReadTripsOfDirectory(directory);
    }

    /// <inheritdoc />
    public bool TryWriteTripTemperatureCelsius(string zoneType, int tripIndex, int temperatureCelsius)
    {
        var directory = FindZoneDirectory(zoneType);

        if (directory is null || tripIndex < 0)
        {
            return false;
        }

        var type = TryReadText(Path.Combine(directory, $"trip_point_{tripIndex}_type"))?.Trim();

        if (string.IsNullOrEmpty(type) || string.Equals(type, "critical", StringComparison.Ordinal))
        {
            return false;
        }

        var path = Path.Combine(directory, $"trip_point_{tripIndex}_temp");
        var millidegrees = temperatureCelsius * 1000;

        if (!TryWriteText(path, millidegrees.ToString(CultureInfo.InvariantCulture)))
        {
            return false;
        }

        return TryReadInteger(path) == millidegrees;
    }

    /// <inheritdoc />
    public string? ReadPolicy(string zoneType)
    {
        var directory = FindZoneDirectory(zoneType);

        if (directory is null)
        {
            return null;
        }

        var value = TryReadText(Path.Combine(directory, "policy"))?.Trim();
        return string.IsNullOrEmpty(value) ? null : value;
    }

    /// <inheritdoc />
    public bool TryWritePolicy(string zoneType, string policy)
    {
        ArgumentException.ThrowIfNullOrEmpty(policy);

        var directory = FindZoneDirectory(zoneType);
        return directory is not null && TryWriteText(Path.Combine(directory, "policy"), policy);
    }

    private static List<string> ParseStrings(string? text)
    {
        var values = new List<string>();

        if (string.IsNullOrWhiteSpace(text))
        {
            return values;
        }

        foreach (var token in text.Split([' ', '\t', '\r', '\n'], StringSplitOptions.RemoveEmptyEntries))
        {
            values.Add(token);
        }

        return values;
    }

    private static string? TryReadText(string path)
    {
        try
        {
            return File.ReadAllText(path);
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException or NotSupportedException)
        {
            return null;
        }
    }

    private static int TryReadInteger(string path)
    {
        var text = TryReadText(path);

        if (string.IsNullOrWhiteSpace(text))
        {
            return 0;
        }

        return int.TryParse(text.Trim(), NumberStyles.Integer, CultureInfo.InvariantCulture, out var value) ? value : 0;
    }

    private static bool TryWriteText(string path, string value)
    {
        try
        {
            File.WriteAllText(path, value);
            return true;
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException or NotSupportedException)
        {
            return false;
        }
    }

    private static bool IsWritable(string path)
    {
        try
        {
            using var stream = new FileStream(path, FileMode.Open, FileAccess.Write);
            return true;
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException or NotSupportedException)
        {
            return false;
        }
    }

    private IReadOnlyList<string> EnumerateZoneDirectories()
    {
        try
        {
            return Directory.GetDirectories(_rootPath, "thermal_zone*");
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
        {
            return [];
        }
    }

    private string? FindZoneDirectory(string zoneType)
    {
        foreach (var directory in EnumerateZoneDirectories())
        {
            var type = TryReadText(Path.Combine(directory, "type"))?.Trim();

            if (string.Equals(type, zoneType, StringComparison.Ordinal))
            {
                return directory;
            }
        }

        return null;
    }

    private static IReadOnlyList<ThermalTrip> ReadTripsOfDirectory(string directory)
    {
        var trips = new List<ThermalTrip>();

        for (var index = 0; index < 16; index++)
        {
            var temperaturePath = Path.Combine(directory, $"trip_point_{index}_temp");
            var type = TryReadText(Path.Combine(directory, $"trip_point_{index}_type"))?.Trim();

            if (string.IsNullOrEmpty(type))
            {
                break;
            }

            var millidegrees = TryReadInteger(temperaturePath);
            trips.Add(new ThermalTrip(index, type, millidegrees / 1000, IsWritable(temperaturePath)));
        }

        return trips;
    }
}
