using Photonicat.OpenWrt.CpuScheduler;
using System.Collections.Generic;

namespace Photonicat.OpenWrt.Control.Tests;

/// <summary>
/// CPU scheduler double used by the control tests.
/// </summary>
public sealed class FakeCpuScheduler : ICpuScheduler
{
    /// <summary>Gets or sets the status the scheduler reports.</summary>
    public CpuSchedulerStatus Status { get; set; } = CpuSchedulerStatus.Disabled;

    /// <summary>Gets or sets the options the scheduler reports.</summary>
    public CpuSchedulerOptions Options { get; set; } = new();

    /// <summary>Gets or sets the CPU capabilities the scheduler reports.</summary>
    public CpuCapabilities Capabilities { get; set; } = CpuCapabilities.Empty;

    /// <summary>Gets or sets the thermal capabilities the scheduler reports.</summary>
    public ThermalCapabilities ThermalCapabilities { get; set; } = ThermalCapabilities.Empty;

    /// <summary>Gets or sets a value indicating whether applying options succeeds.</summary>
    public bool ApplyResult { get; set; } = true;

    /// <summary>Gets or sets the error the scheduler reports when applying options fails.</summary>
    public string? ApplyError { get; set; }

    /// <summary>Gets or sets a value indicating whether enabling succeeds.</summary>
    public bool EnableResult { get; set; } = true;

    /// <summary>Gets or sets the error the scheduler reports when enabling fails.</summary>
    public string? EnableError { get; set; }

    /// <summary>Gets the options the dispatcher asked the scheduler to apply.</summary>
    public List<CpuSchedulerOptions> AppliedOptions { get; } = [];

    /// <summary>Gets the states the dispatcher asked the scheduler to switch to.</summary>
    public List<bool> EnableCalls { get; } = [];

    /// <summary>Gets a value indicating whether the dispatcher reported a battery state.</summary>
    public bool OnBattery { get; private set; }

    /// <inheritdoc />
    public bool IsEnabled { get; private set; }

    /// <inheritdoc />
    public CpuSchedulerStatus GetStatus()
    {
        return Status;
    }

    /// <inheritdoc />
    public CpuSchedulerOptions GetOptions()
    {
        return Options;
    }

    /// <inheritdoc />
    public CpuCapabilities GetCpuCapabilities()
    {
        return Capabilities;
    }

    /// <inheritdoc />
    public ThermalCapabilities GetThermalCapabilities()
    {
        return ThermalCapabilities;
    }

    /// <inheritdoc />
    public bool TryEnable(out string? error)
    {
        EnableCalls.Add(true);
        error = EnableResult ? null : EnableError ?? "the scheduler could not be enabled";
        IsEnabled = EnableResult;
        return EnableResult;
    }

    /// <inheritdoc />
    public bool TryDisable(out string? error)
    {
        EnableCalls.Add(false);
        error = null;
        IsEnabled = false;
        return true;
    }

    /// <inheritdoc />
    public bool TryApplyOptions(CpuSchedulerOptions options, out string? error)
    {
        AppliedOptions.Add(options);

        if (!ApplyResult)
        {
            error = ApplyError ?? "the options were rejected";
            return false;
        }

        Options = options;
        error = null;
        return true;
    }

    /// <inheritdoc />
    public bool TrySetEnabled(bool enabled, out string? error)
    {
        EnableCalls.Add(enabled);
        error = EnableResult ? null : EnableError ?? "the scheduler could not be enabled";

        if (EnableResult)
        {
            IsEnabled = enabled;
            Options = Options with { Enabled = enabled };
        }

        return EnableResult;
    }

    /// <inheritdoc />
    public void SetOnBattery(bool onBattery)
    {
        OnBattery = onBattery;
    }
}
