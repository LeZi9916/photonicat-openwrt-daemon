using System;

namespace Photonicat.OpenWrt.Pmu.Protocol;

/// <summary>
/// Command identifiers of the Photonicat v1 PMU protocol.
/// </summary>
/// <remarks>
/// Requests and their acknowledgements always differ by one, so an acknowledgement of command
/// <c>N</c> is command <c>N + 1</c>.
/// </remarks>
public enum PmuCommand : ushort
{
    /// <summary>Host to PMU keep-alive frame, sent once per second.</summary>
    Heartbeat = 0x01,

    /// <summary>Acknowledgement of <see cref="Heartbeat"/>.</summary>
    HeartbeatAck = 0x02,

    /// <summary>Host to PMU request for the hardware version.</summary>
    PmuHardwareVersionGet = 0x03,

    /// <summary>Acknowledgement of <see cref="PmuHardwareVersionGet"/>.</summary>
    PmuHardwareVersionGetAck = 0x04,

    /// <summary>Host to PMU request for the firmware version.</summary>
    PmuFirmwareVersionGet = 0x05,

    /// <summary>Acknowledgement of <see cref="PmuFirmwareVersionGet"/>.</summary>
    PmuFirmwareVersionGetAck = 0x06,

    /// <summary>PMU to host periodic status report.</summary>
    StatusReport = 0x07,

    /// <summary>Acknowledgement of <see cref="StatusReport"/>.</summary>
    StatusReportAck = 0x08,

    /// <summary>Host to PMU wall clock synchronisation.</summary>
    DateTimeSync = 0x09,

    /// <summary>Acknowledgement of <see cref="DateTimeSync"/>.</summary>
    DateTimeSyncAck = 0x0A,

    /// <summary>Host to PMU scheduled power-on times.</summary>
    ScheduleStartupTimeSet = 0x0B,

    /// <summary>Acknowledgement of <see cref="ScheduleStartupTimeSet"/>.</summary>
    ScheduleStartupTimeSetAck = 0x0C,

    /// <summary>PMU to host request to shut the host down.</summary>
    PmuRequestShutdown = 0x0D,

    /// <summary>Acknowledgement of <see cref="PmuRequestShutdown"/>.</summary>
    PmuRequestShutdownAck = 0x0E,

    /// <summary>Host to PMU request to shut the host down.</summary>
    HostRequestShutdown = 0x0F,

    /// <summary>Acknowledgement of <see cref="HostRequestShutdown"/>.</summary>
    HostRequestShutdownAck = 0x10,

    /// <summary>PMU to host request to run the factory reset script.</summary>
    PmuRequestFactoryReset = 0x11,

    /// <summary>Acknowledgement of <see cref="PmuRequestFactoryReset"/>.</summary>
    PmuRequestFactoryResetAck = 0x12,

    /// <summary>Host to PMU watchdog timeout configuration.</summary>
    WatchdogTimeoutSet = 0x13,

    /// <summary>Acknowledgement of <see cref="WatchdogTimeoutSet"/>.</summary>
    WatchdogTimeoutSetAck = 0x14,

    /// <summary>Host to PMU charger-on auto start configuration.</summary>
    ChargerOnAutoStart = 0x15,

    /// <summary>Acknowledgement of <see cref="ChargerOnAutoStart"/>.</summary>
    ChargerOnAutoStartAck = 0x16,

    /// <summary>Host to PMU voltage threshold configuration.</summary>
    VoltageThresholdSet = 0x17,

    /// <summary>Acknowledgement of <see cref="VoltageThresholdSet"/>.</summary>
    VoltageThresholdSetAck = 0x18,

    /// <summary>Host to PMU network status LED blink pattern.</summary>
    NetStatusLedSetup = 0x19,

    /// <summary>Acknowledgement of <see cref="NetStatusLedSetup"/>.</summary>
    NetStatusLedSetupAck = 0x1A,

    /// <summary>Host to PMU request for the last power-on event.</summary>
    PowerOnEventGet = 0x1B,

    /// <summary>Acknowledgement of <see cref="PowerOnEventGet"/>.</summary>
    PowerOnEventGetAck = 0x1C,
}
