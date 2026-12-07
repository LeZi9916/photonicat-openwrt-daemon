# Operations

## Installation

| Artefact | Target path |
|---|---|
| `pcat-manager` (NativeAOT) | `/usr/bin/pcat-manager` |
| `pcat` (NativeAOT, rpcd plugin) | `/usr/libexec/rpcd/pcat` |
| init script | `/etc/init.d/pcat-manager` (mode 755) |
| configuration | `/etc/pcat-manager.conf` |
| user configuration | `/etc/pcat-manager-userdata.conf` (created on demand) |

The supported way is the ipk package built by `packaging/build_packages.py`; it installs all of
the files above, enables the init script and starts the daemon. `packaging/openwrt/deploy.sh`
performs the replacement of `pcat-manager-v1` with a backup, a smoke test and an automatic
rollback, and `packaging/openwrt/rollback.sh` restores the baseline package. See
`packaging/README.md`.

For a manual installation, publish both binaries as described in `docs/platform-support.md`, copy
them to the paths above, install `packaging/openwrt/pcat-manager.init` and start the service:

```sh
/etc/init.d/pcat-manager enable
/etc/init.d/pcat-manager start
```

The rpcd plugin registers the ubus object `pcat` as soon as the file exists in
`/usr/libexec/rpcd`; restart rpcd if the object does not appear.

## Signals

| Signal | Effect |
|---|---|
| `SIGTERM` | Starts the shutdown handshake when a shutdown was requested or `/tmp/pcat-shutdown.tmp` exists; otherwise starts the reboot handshake; stops the daemon only when the watchdog was disabled first. |
| `SIGUSR1` | Disables the PMU watchdog and remembers that state. Send it before stopping the service, otherwise the device reboots. |
| `SIGINT` (Ctrl+C) | Stops the daemon without a PMU handshake. |

Safe stop:

```sh
/etc/init.d/pcat-manager stop
```

The init script sends `SIGUSR1` through `service_signal`, which matches the executable path. Do not
use `killall pcat-manager` inside an init script: the shell that runs the script has the process
name `pcat-manager` and would be killed as well, so the stop would never reach `service_stop`.

## Control socket

Path `/tmp/pcat-manager.sock`, JSON requests and responses terminated by a NUL byte. A request is
one object with a `command` field; the response echoes `command` and adds `code` (`0`).

| Command | Request fields | Response fields |
|---|---|---|
| `pmu-status` | – | `battery-voltage`, `charger-voltage`, `on-battery`, `charge-percentage` (scaled by 100), `board-temperature` |
| `pmu-fw-version-get` | – | `version` |
| `schedule-power-event-set` | `event-list` with `action`, `enabled`, `enable-bits`, `year`, `month`, `day`, `hour`, `minute` (local time), `dow-bits` | – |
| `schedule-power-event-get` | – | `event-list` |
| `charger-on-auto-start-set` | `state`, `timeout` | – |
| `charger-on-auto-start-get` | – | `state`, `timeout`, `countdown` |
| `net-status-led-set` | `on-time`, `off-time`, `repeat` | – |

Unknown commands, invalid JSON and a missing `command` field are answered with silence, so clients
must time out on their own. At most six power-on and six shutdown events are kept.

## ubus methods

| Method | Arguments | Maps to |
|---|---|---|
| `pcat pmu_status` | – | `pmu-status` |
| `pcat pmu_fw_version_get` | – | `pmu-fw-version-get` |
| `pcat schedule_power_event_get` | – | `schedule-power-event-get` |
| `pcat schedule_power_event_set` | `event_list` | `schedule-power-event-set` |
| `pcat charger_on_auto_start_get` | – | `charger-on-auto-start-get` |
| `pcat charger_on_auto_start_set` | `state`, `timeout` | `charger-on-auto-start-set` |
| `pcat net_status_led_set` | `on_time`, `off_time`, `repeat` | `net-status-led-set` |

Example: `ubus call pcat pmu_status`.

## Host state mirrors

| Path | Contents |
|---|---|
| `/run/state/namespaces/Battery/ChargePercentage` | battery percentage with six decimals |
| `/run/state/namespaces/Battery/Voltage` | battery voltage in microvolts |
| `/run/state/namespaces/Battery/OnBattery` | `1` on battery, `0` on charger |
| `/dev/fake_battery` | `charging = 0\|1` and `capacity0 = <percentage>` |

The mirrors are rewritten on every status report, and a missing device or directory is ignored.

## Logging

Levels are `DEBUG`, `INFO`, `WARNING` and `ERROR`. Informational and higher levels go to standard
error, which procd forwards to the system log. With `[Debug] OutputLog=1` every level is also
written to `/tmp/pcat-manager.log`, which is truncated at start-up.

## Configuration migration

- `[Hardware]` and `[Modem]` keys in `/etc/pcat-manager.conf` are ignored; remove them at your
  convenience.
- `/etc/pcat-manager-userdata.conf` is rewritten as a whole on the next save, which drops the
  `[Modem]` section. Move the APN and credentials to uci before the first save.
- Set `[PowerManager] ModemPowerClass` to `1` or `2` for LTE or 5G devices; the default `0` selects
  the general shutdown voltage and the normal discharge curve.
- The battery curves need eleven strictly decreasing values; anything else falls back to the
  built-in curve and is logged.

## Troubleshooting

| Symptom | Check |
|---|---|
| No status updates | `[PowerManager] SerialDevice`, permissions, and that `photonicat-pm.ko` is not loaded |
| `pmu-fw-version-get` returns an empty string | the PMU did not answer the start-up request; check the serial wiring |
| Device reboots when the service is stopped | send `SIGUSR1` before stopping |
| The service does not stop | the init script has to use `service_signal`; `killall pcat-manager` inside an init script also kills the script itself |
| ubus object `pcat` is missing | the plugin file in `/usr/libexec/rpcd`, and whether rpcd was restarted |
| Charge limit or schedule lost after a PMU reset | the daemon re-applies the schedule at start-up; the charge limit is not part of this baseline |
