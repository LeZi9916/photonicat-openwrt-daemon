# Compatibility with the baseline

The baseline is the `v1` branch of `photonicat/rockchip_rk3568_pcat_manager` at commit `6f16e4a`.
This document lists every intentional deviation, its reason, its scope and how to reproduce it.

## Removed features

| Removed | Reason | Impact |
|---|---|---|
| Modem management (`modem-manager`, libusb detection, `quectel-cm` supervision, modem GPIO through libgpiod, rfkill switching, 5G failure reset) | Owned by LuCI and mwan3 | The five socket commands `modem-status-get`, `modem-rfkill-mode-set`, `modem-network-setup`, `modem-network-get` and `network-route-mode-get` no longer exist. Nobody powers the modem on any more: that has to be covered by another service. |
| Routing policy (interface polling through ubus, mwan3 status and restart, ping based connectivity check, route mode) | Owned by mwan3 | The daemon never brings interfaces up or down and never restarts mwan3. |
| `[Hardware]` and `[Modem]` configuration keys, `Debug/ModemExternalExecStdoutLog` | Only used by the removed features | The keys are ignored; an existing configuration file keeps working. |

## Added behaviour

| Added | Reason | Impact |
|---|---|---|
| `[PowerManager] ModemPowerClass` (0, 1, 2; default 0) | The baseline derived the modem power class from the USB modem to pick the discharge curve and the shutdown voltage | Configure the class explicitly; otherwise the general shutdown voltage and the normal discharge curve are used. |
| Socket command `net-status-led-set` | The baseline drove the network status LED from the route mode, which no longer exists | The LED is only changed on request; the daemon never drives it automatically. |
| rpcd exec plugin (`/usr/libexec/rpcd/pcat`) | LuCI needs a ubus object | New deployment artefact; see `docs/operations.md`. |
| CPU scheduler with load prediction, core hotplug and its own thermal curve | The kernel governor reacts after the fact and cannot use the device specific efficiency knee | Disabled by default; when enabled it takes `scaling_governor` over (`userspace`) and raises the passive kernel thermal trips. The critical trip, the zone `mode` and `emul_temp` are never touched. See `docs/cpu-scheduler.md`. |
| `/etc/pcat-manager-cpu.conf` and `/usr/libexec/pcat-cpu-restore` | The scheduler needs its own configuration and a restore path that survives a crash | New conffile and new binary; the watchdog is started and stopped by the init script. |
| Six socket commands for the scheduler and their ubus methods | LuCI has to read and adjust the scheduler | `cpu-scheduler-*` and `cpu-thermal-*`; a rejected request answers `ok: 0` and an `error`, unlike the baseline commands that stay silent. |

## Behaviour that changed on purpose

| Change | Baseline | Now | Reason |
|---|---|---|---|
| Serial port configuration | libc helpers `tcgetattr`, `cfmakeraw`, `cfsetispeed`, `cfsetospeed`, `tcsetattr` | kernel `ioctl(TCGETS/TCSETS)` with the kernel termios layout | musl and glibc use different `struct termios` layouts; on the tested device the libc call failed with `EINVAL`. The resulting settings are identical. |
| Log levels on standard error | informational and more severe levels | informational and more severe levels | The first implementation inverted the comparison and dropped warnings and errors when file logging was off; fixed and covered by tests. |
| Schedule `action` default | The variable was declared outside the loop and never initialised, so a missing `action` inherited the previous element | Every element starts with `action = false` | The baseline behaviour is undefined for the first element. |
| Shutdown evaluation flag | The match flag was never reset inside the loop | The first matching entry triggers the shutdown and the loop stops | The baseline relied on idempotence; the observable result is the same. |
| Frame parser garbage handling | One garbage byte stayed in the buffer | All bytes before the next start-of-frame byte are dropped | Avoids a slowly growing buffer. |
| Serial write result | The write result variable was uninitialised when the loop broke before the first write | The result is always defined | Removes a spurious port close. |
| User configuration save | Saving reported success even when the write failed | `Save` returns `false` and the caller logs a warning | Makes failures visible. |
| Output buffer limit | The per connection output buffer was cleared above 2 MiB | Responses are written immediately, so the buffer cannot grow | No client visible difference for realistic responses. |
| Response write chunking | Responses were written in 4096 byte chunks | Responses are written in one call | No client visible difference. |

## Behaviour kept even though it looks like a defect

- The socket returns nothing for invalid JSON, a missing command and unknown commands.
- `charge-percentage` is scaled by one hundred, while the statefs file holds the unclamped
  percentage with six decimals.
- The statefs and `/dev/fake_battery` files are rewritten on every status report, and
  `/dev/fake_battery` is written twice.
- The board temperature reads `-40` when a status report does not carry the temperature field.
- `charger-on-auto-start` accepts any timeout, and `countdown` may be negative.
- Day-of-week bits are stored and returned unchanged while the comparison runs in UTC, so a
  schedule configured in local time can be off by one day across a timezone boundary.
- SIGTERM without a preceding SIGUSR1 starts the reboot handshake, so stopping the service
  reboots the device.

## Findings from the device test

- The PMU cuts host power roughly two minutes after `HOST_REQUEST_SHUTDOWN` when the host does not
  power down on its own. With the real `poweroff` the init system sends `SIGTERM`, the daemon
  completes the handshake and the system powers down cleanly; both variants were observed.
- A scheduled power-on entry pushed with `schedule-power-event-set` is a working recovery
  mechanism: the device powered itself back on at the programmed minute. Use it before any test
  that can cut power.
- `SIGTERM` without a preceding `SIGUSR1` starts the reboot handshake, and the PMU watchdog resets
  the host after the daemon exits. Stopping the service therefore reboots the device, exactly like
  the baseline.
- The rpcd plugin also works while the baseline C daemon owns the control socket, so the control
  protocol is compatible in both directions.
- The init script on the tested device touches `/tmp/pcat-manager-shutdown.tmp` before stopping the
  daemon, while the baseline source and this daemon look for `/tmp/pcat-shutdown.tmp`. A system
  shutdown therefore does not start the PMU handshake unless the two names match. The daemon keeps
  the baseline path; align the init script or extend the check when a controlled shutdown matters.
- The PMU firmware on the tested device reports `RA2E1240103000`, which predates every command the
  v2 branch gates by firmware version. Only the v1 command set is used, so nothing is lost.
- Stopping the baseline daemon needs `SIGUSR1` first; otherwise the PMU watchdog resets the host
  within about five seconds.

## CPU core hotplug optimization

The optional CPU scheduler now uses separate confirmation windows for frequency and core count.
Older configurations use the 500 ms core-up and 15 s core-down defaults. Existing commands and
status fields remain available. `target-freq-khz` shows the current request, including a request
whose write failed. A governor change or persistent control write failures can disable scheduling
at runtime. Thermal and configured limits still apply promptly. See the [field observations and
verification plan](cpu-hotplug-optimization.md) for the planned comparison under healthy `userspace`
control.

On the optional scheduler, the `measured-work-rate-khz` field now reports only work from CPU time
counters. The previous implementation could inflate both measured and predicted work when a single
`procs_running` snapshot showed a surplus. A sustained single-core hotspot can bring one spare core
online. With spare online capacity, a single hotspot primarily affects the shared frequency. See
[cpu-scheduler.md](cpu-scheduler.md) for thresholds and the field workload that exposed the change.

On Linux, the daemon now takes an exclusive runtime lock before it opens the PMU or changes the
socket or scheduler state. Starting a second copy while the init service is running returns a
nonzero status. `pcat-manager --version` prints the version and exits without starting the daemon.
Previously, the unknown version flag fell through to normal startup and could disrupt the running
service. This protection applies to binaries that use the runtime lock, so stop older versions
through the init script before upgrading.

## Reproducing the differences

- Unit tests pin the changed and the kept behaviour; `dotnet test --solution Photonicat.OpenWrt.sln`
  (or `dotnet run --project tests/<project>`) shows them.
- The baseline sources are not part of this repository. Clone the `v1` branch of the upstream
  repository at commit `6f16e4a` to compare `src/pmu-manager.c`, `src/controller.c` and
  `src/main.c` with the assemblies listed in `docs/design.md`.
