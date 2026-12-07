using System;
using System.Collections.Generic;

namespace Photonicat.OpenWrt.CpuScheduler.Tests;

/// <summary>
/// CPU frequency domain double that records every write.
/// </summary>
public sealed class FakeCpuFrequencyControl : ICpuFrequencyControl
{
    /// <summary>Gets the operating points of the Photonicat v1 board.</summary>
    public static IReadOnlyList<OpPoint> DeviceOpPoints { get; } =
    [
        new OpPoint(408000, 900000),
        new OpPoint(600000, 900000),
        new OpPoint(816000, 900000),
        new OpPoint(1104000, 900000),
        new OpPoint(1416000, 900000),
        new OpPoint(1608000, 975000),
        new OpPoint(1800000, 1050000),
        new OpPoint(1992000, 1150000),
    ];

    /// <summary>Gets or sets the capabilities the double reports.</summary>
    public CpuCapabilities Capabilities { get; set; } = CreateCapabilities();

    /// <summary>Gets or sets the governor the double reports.</summary>
    public string? Governor { get; set; } = "schedutil";

    /// <summary>Gets or sets the frequency the double reports.</summary>
    public int CurrentFrequencyKHz { get; set; } = 1416000;

    /// <summary>Gets or sets the lower frequency limit the double reports.</summary>
    public int MinimumFrequencyKHz { get; set; } = 408000;

    /// <summary>Gets or sets the upper frequency limit the double reports.</summary>
    public int MaximumFrequencyKHz { get; set; } = 1992000;

    /// <summary>Gets the indexes of the CPUs that are online.</summary>
    public List<int> OnlineCpus { get; } = [0, 1, 2, 3];

    /// <summary>Gets or sets a value indicating whether writing the governor succeeds.</summary>
    public bool GovernorWritable { get; set; } = true;

    /// <summary>Gets or sets a value indicating whether writing the frequency succeeds.</summary>
    public bool SetSpeedWritable { get; set; } = true;

    /// <summary>Gets the governors that were written, in order.</summary>
    public List<string> GovernorWrites { get; } = [];

    /// <summary>Gets the frequencies that were pinned, in order.</summary>
    public List<int> SetSpeedWrites { get; } = [];

    /// <summary>Gets the lower frequency limits that were written, in order.</summary>
    public List<int> MinimumWrites { get; } = [];

    /// <summary>Gets the upper frequency limits that were written, in order.</summary>
    public List<int> MaximumWrites { get; } = [];

    /// <summary>Gets the core state changes that were written, in order.</summary>
    public List<(int Cpu, bool Online)> OnlineWrites { get; } = [];

    /// <summary>Gets the CPUs that refuse to change their online state.</summary>
    public HashSet<int> FailingCpus { get; } = [];

    /// <summary>
    /// Builds the capabilities of the Photonicat v1 board.
    /// </summary>
    /// <param name="governors">Governors the device offers.</param>
    /// <param name="canSetSpeed">Whether the policy exposes <c>scaling_setspeed</c>.</param>
    /// <param name="canHotplug">Whether the cores expose a writable online attribute.</param>
    /// <returns>The capabilities the double reports.</returns>
    public static CpuCapabilities CreateCapabilities(
        IReadOnlyList<string>? governors = null,
        bool canSetSpeed = true,
        bool canHotplug = true)
    {
        var frequencies = new List<int>();

        foreach (var point in DeviceOpPoints)
        {
            frequencies.Add(point.FrequencyKHz);
        }

        return new CpuCapabilities(
            frequencies,
            governors ?? ["conservative", "ondemand", "userspace", "powersave", "performance", "schedutil"],
            frequencies[0],
            frequencies[^1],
            149000,
            [0, 1, 2, 3],
            DeviceOpPoints,
            EfficiencyModel.ComputeSweetSpot(DeviceOpPoints),
            true,
            canSetSpeed,
            canHotplug);
    }

    /// <inheritdoc />
    public CpuCapabilities ReadCapabilities()
    {
        return Capabilities;
    }

    /// <inheritdoc />
    public string? ReadGovernor()
    {
        return Governor;
    }

    /// <inheritdoc />
    public bool TryWriteGovernor(string governor)
    {
        if (!GovernorWritable)
        {
            return false;
        }

        GovernorWrites.Add(governor);
        Governor = governor;
        return true;
    }

    /// <inheritdoc />
    public int ReadCurrentFrequencyKHz()
    {
        return CurrentFrequencyKHz;
    }

    /// <inheritdoc />
    public int ReadMinimumFrequencyKHz()
    {
        return MinimumFrequencyKHz;
    }

    /// <inheritdoc />
    public int ReadMaximumFrequencyKHz()
    {
        return MaximumFrequencyKHz;
    }

    /// <inheritdoc />
    public bool TryWriteMinimumFrequencyKHz(int frequencyKHz)
    {
        MinimumWrites.Add(frequencyKHz);
        MinimumFrequencyKHz = frequencyKHz;
        return true;
    }

    /// <inheritdoc />
    public bool TryWriteMaximumFrequencyKHz(int frequencyKHz)
    {
        MaximumWrites.Add(frequencyKHz);
        MaximumFrequencyKHz = frequencyKHz;
        return true;
    }

    /// <inheritdoc />
    public bool TryWriteSetSpeedKHz(int frequencyKHz)
    {
        if (!SetSpeedWritable)
        {
            return false;
        }

        SetSpeedWrites.Add(frequencyKHz);
        CurrentFrequencyKHz = frequencyKHz;
        return true;
    }

    /// <inheritdoc />
    public IReadOnlyList<int> ReadOnlineCpus()
    {
        return [.. OnlineCpus];
    }

    /// <inheritdoc />
    public IReadOnlyList<int> ReadPresentCpus()
    {
        return [0, 1, 2, 3];
    }

    /// <inheritdoc />
    public bool TrySetCpuOnline(int cpuIndex, bool online)
    {
        if (FailingCpus.Contains(cpuIndex))
        {
            return false;
        }

        OnlineWrites.Add((cpuIndex, online));

        if (online)
        {
            if (!OnlineCpus.Contains(cpuIndex))
            {
                OnlineCpus.Add(cpuIndex);
                OnlineCpus.Sort();
            }
        }
        else
        {
            OnlineCpus.Remove(cpuIndex);
        }

        return true;
    }
}
