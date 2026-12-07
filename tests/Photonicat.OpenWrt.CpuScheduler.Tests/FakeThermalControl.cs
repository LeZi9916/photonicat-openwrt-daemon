using System;
using System.Collections.Generic;

namespace Photonicat.OpenWrt.CpuScheduler.Tests;

/// <summary>
/// Thermal subsystem double that records every trip point write.
/// </summary>
public sealed class FakeThermalControl : IThermalControl
{
    /// <summary>Gets the temperatures of the zones, in degrees Celsius.</summary>
    public Dictionary<string, int> Temperatures { get; } = new(StringComparer.Ordinal)
    {
        ["cpu-thermal"] = 45,
        ["gpu-thermal"] = 42,
    };

    /// <summary>Gets the trip points of every zone.</summary>
    public Dictionary<string, List<ThermalTrip>> Trips { get; } = new(StringComparer.Ordinal)
    {
        ["cpu-thermal"] =
        [
            new ThermalTrip(0, "passive", 70, true),
            new ThermalTrip(1, "passive", 75, true),
            new ThermalTrip(2, "critical", 95, true),
        ],
        ["gpu-thermal"] =
        [
            new ThermalTrip(0, "passive", 70, true),
            new ThermalTrip(1, "passive", 75, true),
            new ThermalTrip(2, "critical", 95, true),
        ],
    };

    /// <summary>Gets the thermal governors of every zone.</summary>
    public Dictionary<string, string> Policies { get; } = new(StringComparer.Ordinal)
    {
        ["cpu-thermal"] = "step_wise",
        ["gpu-thermal"] = "step_wise",
    };

    /// <summary>Gets the trip point writes, in order.</summary>
    public List<(string Zone, int Index, int Celsius)> TripWrites { get; } = [];

    /// <summary>Gets the trip points that refuse a write, as <c>zone:index</c>.</summary>
    public HashSet<string> FailingTripWrites { get; } = new(StringComparer.Ordinal);

    /// <summary>Gets or sets a value indicating whether the trip temperatures can be written.</summary>
    public bool CanWriteTrips { get; set; } = true;

    /// <inheritdoc />
    public ThermalCapabilities ReadCapabilities(string zoneType)
    {
        var types = new List<string>(Temperatures.Keys);
        int? critical = null;

        if (Trips.TryGetValue(zoneType, out var trips))
        {
            foreach (var trip in trips)
            {
                if (string.Equals(trip.Type, "critical", StringComparison.Ordinal))
                {
                    critical = trip.TemperatureCelsius;
                }
            }
        }

        return new ThermalCapabilities(types, ["power_allocator", "step_wise"], CanWriteTrips, critical);
    }

    /// <inheritdoc />
    public IReadOnlyList<ThermalZoneReading> ReadTemperatures()
    {
        var readings = new List<ThermalZoneReading>();

        foreach (var pair in Temperatures)
        {
            readings.Add(new ThermalZoneReading(pair.Key, pair.Value));
        }

        return readings;
    }

    /// <inheritdoc />
    public IReadOnlyList<ThermalTrip> ReadTrips(string zoneType)
    {
        return Trips.TryGetValue(zoneType, out var trips) ? [.. trips] : [];
    }

    /// <inheritdoc />
    public bool TryWriteTripTemperatureCelsius(string zoneType, int tripIndex, int temperatureCelsius)
    {
        if (!CanWriteTrips ||
            !Trips.TryGetValue(zoneType, out var trips) ||
            tripIndex < 0 ||
            tripIndex >= trips.Count)
        {
            return false;
        }

        var trip = trips[tripIndex];

        if (string.Equals(trip.Type, "critical", StringComparison.Ordinal))
        {
            return false;
        }

        if (FailingTripWrites.Contains($"{zoneType}:{tripIndex}"))
        {
            return false;
        }

        TripWrites.Add((zoneType, tripIndex, temperatureCelsius));
        trips[tripIndex] = trip with { TemperatureCelsius = temperatureCelsius };
        return true;
    }

    /// <inheritdoc />
    public string? ReadPolicy(string zoneType)
    {
        return Policies.TryGetValue(zoneType, out var policy) ? policy : null;
    }

    /// <inheritdoc />
    public bool TryWritePolicy(string zoneType, string policy)
    {
        if (!Policies.ContainsKey(zoneType))
        {
            return false;
        }

        Policies[zoneType] = policy;
        return true;
    }
}
