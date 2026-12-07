using System.Collections.Generic;

namespace Photonicat.OpenWrt.CpuScheduler;

/// <summary>
/// What the thermal subsystem of the device offers.
/// </summary>
/// <param name="ZoneTypes">Types of the thermal zones the kernel exposes.</param>
/// <param name="AvailablePolicies">Thermal governors the kernel offers.</param>
/// <param name="CanWriteTripTemperatures">Whether the trip temperatures can be written.</param>
/// <param name="CriticalTripCelsius">
/// Temperature of the critical trip of the managed zone in degrees Celsius, or
/// <see langword="null"/> when the zone has none.
/// </param>
public sealed record ThermalCapabilities(
    IReadOnlyList<string> ZoneTypes,
    IReadOnlyList<string> AvailablePolicies,
    bool CanWriteTripTemperatures,
    int? CriticalTripCelsius)
{
    /// <summary>
    /// Gets the capabilities of a device without thermal zones.
    /// </summary>
    public static ThermalCapabilities Empty { get; } = new([], [], false, null);
}
