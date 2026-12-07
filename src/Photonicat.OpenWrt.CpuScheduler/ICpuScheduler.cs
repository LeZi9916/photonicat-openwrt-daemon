namespace Photonicat.OpenWrt.CpuScheduler;

/// <summary>
/// The scheduler the daemon exposes to the control socket, to the rpcd plugin and to LuCI.
/// </summary>
public interface ICpuScheduler
{
    /// <summary>Gets a value indicating whether the scheduler currently drives the CPU.</summary>
    bool IsEnabled { get; }

    /// <summary>
    /// Reads the current state of the scheduler.
    /// </summary>
    /// <returns>An immutable snapshot of the state.</returns>
    CpuSchedulerStatus GetStatus();

    /// <summary>
    /// Reads the options that are currently applied.
    /// </summary>
    /// <returns>The applied options.</returns>
    CpuSchedulerOptions GetOptions();

    /// <summary>
    /// Reads what the CPU frequency domain offers.
    /// </summary>
    /// <returns>The capabilities of the device.</returns>
    CpuCapabilities GetCpuCapabilities();

    /// <summary>
    /// Reads what the thermal subsystem offers for the managed zones.
    /// </summary>
    /// <returns>The capabilities of the thermal subsystem.</returns>
    ThermalCapabilities GetThermalCapabilities();

    /// <summary>
    /// Takes over the CPU frequency domain and starts the control loop.
    /// </summary>
    /// <param name="error">Receives the reason when the takeover fails.</param>
    /// <returns><see langword="true"/> when the scheduler is running.</returns>
    bool TryEnable(out string? error);

    /// <summary>
    /// Stops the control loop and restores the state the kernel was in before the takeover.
    /// </summary>
    /// <param name="error">Receives the reason when the state cannot be restored.</param>
    /// <returns><see langword="true"/> when the scheduler is stopped and the state was restored.</returns>
    bool TryDisable(out string? error);

    /// <summary>
    /// Validates options, applies them and stores them in the configuration file.
    /// </summary>
    /// <param name="options">Options to apply; the enabled flag of the running scheduler is preserved.</param>
    /// <param name="error">Receives the reason when the options are rejected.</param>
    /// <returns><see langword="true"/> when the options were applied.</returns>
    bool TryApplyOptions(CpuSchedulerOptions options, out string? error);

    /// <summary>
    /// Enables or disables the scheduler and stores the choice in the configuration file.
    /// </summary>
    /// <param name="enabled">Whether the scheduler should drive the CPU.</param>
    /// <param name="error">Receives the reason when the state cannot be changed.</param>
    /// <returns><see langword="true"/> when the scheduler is in the requested state.</returns>
    bool TrySetEnabled(bool enabled, out string? error);

    /// <summary>
    /// Tells the scheduler whether the device runs on battery.
    /// </summary>
    /// <param name="onBattery">Whether the device runs on battery.</param>
    void SetOnBattery(bool onBattery);
}
