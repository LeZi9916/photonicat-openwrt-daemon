# Baseline specification (Photonicat v1)

Baseline: `v1` branch of `photonicat/rockchip_rk3568_pcat_manager`, commit `6f16e4a`.
Everything below was read from that tree; the implementation in `src/` follows it.

## Transport

The daemon opens the serial port itself; it does **not** use the `/dev/pcat-pm-ctl` device of the
`photonicat-pm` kernel module.

- Device and baud rate come from `[PowerManager] SerialDevice` and `SerialBaud`
  (default `/dev/ttyS4`, 115200). Supported baud rates: 4800, 9600, 19200, 38400, 57600, 115200;
  anything else falls back to 115200.
- `open(O_RDWR | O_NOCTTY | O_NDELAY)`, `cfmakeraw`, 8N1, no flow control, `CLOCAL | CREAD`,
  `VMIN = 1`, `VTIME = 0`, `tcflush(TCIOFLUSH)`, `tcsetattr(TCSANOW)`.
- A closed port is reopened once per second; the tick that reopens the port does nothing else.

## Frame

```
A5 | src | dst | frame number (LE, 2) | length (LE, 2) | command (LE, 2) | payload | need ack (1) | crc16 (LE, 2) | 5A
```

- Total length is `13 + payload length`; the length field is `payload length + 3`.
- The host sends `src = 0x01`, `dst = 0x81`; it processes incoming frames whose `dst` is
  `0x01`, `0x80` or `0xFF`.
- CRC-16/MODBUS (init `0xFFFF`, reflected polynomial `0xA001`) over bytes `1 .. 6 + length`,
  that is everything from `src` up to and including the `need ack` byte.
- Minimum frame length is 13; the length field must be between 3 and 65532.
- A frame with a bad checksum is skipped as a whole; a bad length or a missing tail byte makes the
  parser skip one byte and resynchronise on the next `0xA5`.
- Acknowledgements are `command + 1`. An acknowledgement matches only the command in flight and
  only when the frame number is equal; the reply echoes the frame number and sets `need ack = 0`.

Pinned vectors:

| Vector | Value |
|---|---|
| CRC-16/MODBUS of `123456789` | `0x4B37` |
| CRC of the heartbeat header `01 81 00 00 03 00 01 00 00` | `0x0CDB` |
| Heartbeat frame, frame number 0, no ack | `A5 01 81 00 00 03 00 01 00 00 DB 0C 5A` |

## Commands

| Id | Name | Direction | Payload |
|---|---|---|---|
| `0x01` | HEARTBEAT | host to PMU, 1 Hz, no ack | none |
| `0x05` / `0x06` | PMU_FW_VERSION_GET / ACK | host to PMU | ACK: at least 14 ASCII bytes |
| `0x07` / `0x08` | STATUS_REPORT / ACK | PMU to host | see below |
| `0x09` | DATE_TIME_SYNC | host to PMU | 7 bytes: year LE, month, day, hour, minute, second (UTC) |
| `0x0B` | SCHEDULE_STARTUP_TIME_SET | host to PMU | 8 bytes per record, at most 6 records; empty payload clears |
| `0x0D` / `0x0E` | PMU_REQUEST_SHUTDOWN / ACK | PMU to host | none |
| `0x0F` / `0x10` | HOST_REQUEST_SHUTDOWN / ACK | host to PMU | none |
| `0x11` / `0x12` | PMU_REQUEST_FACTORY_RESET / ACK | PMU to host | ACK: one byte `0` |
| `0x13` / `0x14` | WATCHDOG_TIMEOUT_SET / ACK | host to PMU | 3 bytes `{60, 60, interval}` |
| `0x15` | CHARGER_ON_AUTO_START | host to PMU | one byte `0` or `1` |
| `0x17` | VOLTAGE_THRESHOLD_SET | host to PMU | 9 little endian 16 bit values |
| `0x19` | NET_STATUS_LED_SETUP | host to PMU | 3 little endian 16 bit values |
| `0x1B` / `0x1C` | POWER_ON_EVENT_GET / ACK | host to PMU | ACK: one byte |

Voltage threshold order: LED high, LED medium, LED low, startup, charger limit, shutdown, LED work
low, charger fast, battery full. A value of zero leaves the PMU setting alone.

Watchdog intervals: 5 seconds at start-up, 60 seconds for a reboot, 0 (disabled) after SIGUSR1.

Start-up sequence, in order: schedule, charger auto start, voltage thresholds, firmware version,
power-on event, watchdog.

Retries: a command that expects an acknowledgement is written up to three times, one second apart,
and is dropped when the last attempt stays unacknowledged. A command without acknowledgement is
written once. The queue holds 128 commands and drops the oldest one when it overflows. Reads and
writes are limited to 4096 bytes per call, and the read buffer is trimmed to the last 64 KiB once
it exceeds 128 KiB.

## Status report

Payload offsets, all little endian:

| Offset | Field |
|---|---|
| 0..1 | battery voltage in mV |
| 2..3 | charger voltage in mV |
| 4..5 | GPIO input state (diagnostics only) |
| 6..7 | GPIO output state (diagnostics only) |
| 8..9 | year |
| 10..14 | month, day, hour, minute, second |
| 16 | RTC status (payload of at least 18 bytes) |
| 17 | board temperature, degrees Celsius is `value - 40` (payload of at least 18 bytes) |

The report carries no state of charge. The daemon derives the percentage from the averaged battery
voltage:

1. Keep the last 128 voltages and average them; clear the window when the power source changes.
2. Pick the curve: charge table while charging, 5G discharge table while on battery with a 5G
   modem, discharge table otherwise.
3. Interpolate: above the first entry is 100 percent, at or below the last entry is 0 percent, and
   in between `pct = (90 - 10 * i) + (avg - T[i + 1]) * 10 / (T[i] - T[i + 1])` for the first `i`
   with `avg >= T[i + 1]`.
4. While on battery the scaled percentage (`pct * 100`) never increases.

The daemon is on battery when the charger voltage is below the charge detection threshold
(configuration value, otherwise 4200 mV).

Every report rewrites the host mirrors:

| Path | Contents |
|---|---|
| `/run/state/namespaces/Battery/ChargePercentage` | unclamped percentage with six decimals |
| `/run/state/namespaces/Battery/Voltage` | battery voltage in microvolts |
| `/run/state/namespaces/Battery/OnBattery` | `0` or `1` |
| `/dev/fake_battery` | `charging = 0\|1`, then `capacity0 = <scaled percentage / 100>` |

The first report also sets the host wall clock from the PMU clock. Later reports trigger a
`DATE_TIME_SYNC` when the clocks differ by more than 60 seconds, at most once every 15 seconds.

## Shutdown and reboot

- `PMU_REQUEST_SHUTDOWN` makes the daemon start `poweroff` and acknowledge the frame.
- `PMU_REQUEST_FACTORY_RESET` makes the daemon start `pcat-factory-reset.sh` and acknowledge with
  one zero byte.
- SIGTERM starts the shutdown handshake when a shutdown was requested or
  `/tmp/pcat-shutdown.tmp` exists, starts the reboot handshake otherwise, and only stops the daemon
  when the watchdog was disabled with SIGUSR1.
- The shutdown handshake sends `HOST_REQUEST_SHUTDOWN` and waits up to 30 seconds for its
  acknowledgement; the reboot handshake sends the 60 second watchdog and waits up to 30 seconds.

## Control socket

- Path `/tmp/pcat-manager.sock`, `AF_UNIX`, stream, no authentication.
- Requests and responses are JSON objects terminated by one NUL byte; several messages may share a
  write and a message may be split across reads.
- Every response starts with `command` (echo of the request) and `code` (`0`).
- Invalid JSON, a missing command field and unknown commands produce no response at all.
- The input buffer drops its oldest megabyte above 2 MiB; the baseline also cleared the output
  buffer above 2 MiB.

Commands kept from the baseline: `pmu-status`, `pmu-fw-version-get`,
`schedule-power-event-set`, `schedule-power-event-get`, `charger-on-auto-start-set`,
`charger-on-auto-start-get`.

## Configuration

`/etc/pcat-manager.conf` (a read failure terminates the daemon):

- `[PowerManager]`: `SerialDevice`, `SerialBaud`, `AutoShutdownVoltageGeneral`,
  `AutoShutdownVoltageLTE`, `AutoShutdownVoltage5G` (only 3000 to 3699 are accepted),
  `LEDHighVoltage`, `LEDMediumVoltage`, `LEDLowVoltage`, `LEDWorkLowVoltage`, `StartupVoltage`,
  `ChargerLimitVoltage`, `ChargerFastVoltage`, `BatteryFullThreshold`,
  `BatteryChargeDetectionThreshold`, `BatteryDischargeTableNormal`, `BatteryDischargeTable5G`,
  `BatteryChargeTable`.
- `[Debug]`: `OutputLog`.

`/etc/pcat-manager-userdata.conf` (missing file means defaults; saving rewrites the whole file):

- `[Schedule]`: `EnableBits<i>`, `Date<i>` as `YYYYMMDD`, `Time<i>` as `HHMM`, `DOWBits<i>`,
  `Action<i>`; the iteration stops at the first missing `EnableBits`.
- `[General]`: `ChargerOnAutoStart`, `ChargerOnAutoStartTimeout`.

Battery curves need at least eleven strictly decreasing values, otherwise the built-in curve is
used. Day-of-week bits use bit 0 for Sunday.
