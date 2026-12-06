using Photonicat.OpenWrt.Pmu;
using Photonicat.OpenWrt.Pmu.Protocol;
using System;
using System.Collections.Generic;

namespace Photonicat.OpenWrt.Control.Tests;

/// <summary>
/// PMU manager double used by the control tests.
/// </summary>
public sealed class FakePmuManager : IPmuManager
{
    /// <summary>Gets or sets the status the manager reports.</summary>
    public PmuStatus Status { get; set; } = new(4200, 5000, false, 8500, 35);

    /// <summary>Gets or sets the firmware version the manager reports.</summary>
    public string? FirmwareVersion { get; set; } = "RA2E1260715004";

    /// <summary>Gets or sets the charger elapsed time the manager reports.</summary>
    public TimeSpan ChargerOnAutoStartElapsed { get; set; } = TimeSpan.FromSeconds(5);

    /// <summary>Gets the number of schedule updates the dispatcher requested.</summary>
    public int UpdateScheduleCalls { get; private set; }

    /// <summary>Gets the charger auto start states the dispatcher requested.</summary>
    public List<bool> ChargerOnAutoStartCalls { get; } = [];

    /// <summary>Gets the LED patterns the dispatcher requested.</summary>
    public List<NetStatusLedPattern> LedPatterns { get; } = [];

    /// <inheritdoc />
    public PmuStatus GetStatus()
    {
        return Status;
    }

    /// <inheritdoc />
    public void UpdateSchedule()
    {
        UpdateScheduleCalls++;
    }

    /// <inheritdoc />
    public void SetChargerOnAutoStart(bool state)
    {
        ChargerOnAutoStartCalls.Add(state);
    }

    /// <inheritdoc />
    public void SetNetStatusLed(NetStatusLedPattern pattern)
    {
        LedPatterns.Add(pattern);
    }
}
