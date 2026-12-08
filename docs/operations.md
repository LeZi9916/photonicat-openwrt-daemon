# Operations

## Installation

| Artefact | Target path |
|---|---|
| `pcat-manager` (NativeAOT) | `/usr/bin/pcat-manager` |
| `pcat` (NativeAOT, rpcd plugin) | `/usr/libexec/rpcd/pcat` |
| CPU restore watchdog | `/usr/libexec/pcat-cpu-restore` |
| init script | `/etc/init.d/pcat-manager` (mode 755) |
| configuration | `/etc/pcat-manager.conf` |
| CPU scheduler configuration | `/etc/pcat-manager-cpu.conf` (the scheduler is off in it) |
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

An upgrade with `opkg install` keeps `/etc/pcat-manager.conf` and `/etc/pcat-manager-cpu.conf`
because both are conffiles. When the shipped file changed, opkg writes the new default next to it
as `<name>-opkg`; merge any new keys into the live file and delete that copy. Since 0.2.0 the CPU
configuration has `CoreUpHoldMs` and `CoreDownHoldMs`, which default to 500 ms and 15000 ms when
absent.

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
| `cpu-scheduler-status-get` | – | state of the scheduler, see `docs/cpu-scheduler.md` |
| `cpu-scheduler-config-get` | – | scheduler options and device capabilities |
| `cpu-scheduler-config-set` | any `[Scheduler]` key in kebab case | `ok`, `error` |
| `cpu-thermal-config-get` | – | thermal options and thermal capabilities |
| `cpu-thermal-config-set` | any `[Thermal]` key in kebab case | `ok`, `error` |
| `cpu-scheduler-enable-set` | `state` | `ok`, `error` |

Unknown commands, invalid JSON and a missing `command` field are answered with silence, so clients
must time out on their own. At most six power-on and six shutdown events are kept. The scheduler
commands are the exception to the silence rule: a rejected request is answered with `ok: 0` and an
`error` string.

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
| `pcat cpu_scheduler_status_get` | – | `cpu-scheduler-status-get` |
| `pcat cpu_scheduler_config_get` | – | `cpu-scheduler-config-get` |
| `pcat cpu_scheduler_config_set` | scheduler keys | `cpu-scheduler-config-set` |
| `pcat cpu_thermal_config_get` | – | `cpu-thermal-config-get` |
| `pcat cpu_thermal_config_set` | thermal keys | `cpu-thermal-config-set` |
| `pcat cpu_scheduler_enable_set` | `state` | `cpu-scheduler-enable-set` |

Example: `ubus call pcat pmu_status`.

## Host state mirrors

| Path | Contents |
|---|---|
| `/run/state/namespaces/Battery/ChargePercentage` | battery percentage with six decimals |
| `/run/state/namespaces/Battery/Voltage` | battery voltage in microvolts |
| `/run/state/namespaces/Battery/OnBattery` | `1` on battery, `0` on charger |
| `/dev/fake_battery` | `charging = 0\|1` and `capacity0 = <percentage>` |

The mirrors are rewritten on every status report, and a missing device or directory is ignored.

## CPU scheduler

The scheduler is off by default. `/etc/pcat-manager-cpu.conf` holds its parameters and
`docs/cpu-scheduler.md` describes the model, the sweet spot and the risks. Enable and disable it at
run time:

```sh
ubus call pcat cpu_scheduler_enable_set '{"state":1}'
ubus call pcat cpu_scheduler_status_get
ubus call pcat cpu_scheduler_enable_set '{"state":0}'
```

Enabling switches `scaling_governor` to `userspace`, applies the configured frequency and core
limits and raises the passive thermal trips; disabling restores everything the scheduler found.
The state to restore is kept in `/tmp/pcat-cpu-scheduler-state.json` and the heartbeat in
`/tmp/pcat-cpu-scheduler.heartbeat`. `/usr/libexec/pcat-cpu-restore` restores the state by hand
and runs as a watchdog from the init script.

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
| `cpu-scheduler-enable-set` answers `ok: 0` | the `error` field; `the kernel does not offer the userspace governor` means the device cannot be taken over |
| The scheduler does not raise the kernel thermal trips | `cpu_thermal_config_get` reports `can-write-trip-temperatures`; the daemon logs a warning and keeps the kernel throttling |
| A frequency is not applied | the daemon logs a warning when `scaling_setspeed` cannot be written; check the thermal cap in `cpu_scheduler_status_get` |
| The device stays on a pinned frequency after a crash | run `/usr/libexec/pcat-cpu-restore`; the watchdog does the same when the heartbeat goes stale |
| Charge limit or schedule lost after a PMU reset | the daemon re-applies the schedule at start-up; the charge limit is not part of this baseline |
