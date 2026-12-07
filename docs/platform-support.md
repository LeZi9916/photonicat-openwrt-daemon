# Platform support and verification

## Targets

| Aspect | Value |
|---|---|
| Target platform | Linux arm64 (RK3568), OpenWrt |
| Runtime | NativeAOT, single file per executable |
| Development host | Windows with the .NET 11 SDK |
| Target framework | `net11.0` |

## Preconditions on the target

1. **The `photonicat-pm` kernel module must not be loaded.** It is a serdev driver for the same
   UART: it takes the port away from user space, sends its own heartbeat and watchdog frames and
   registers its own power-off and restart handlers. The daemon owns the port instead.
2. The daemon runs as root: it opens `/dev/ttyS4`, writes `/dev/fake_battery`, creates
   `/run/state/namespaces/Battery` and calls `settimeofday`, which needs `CAP_SYS_TIME`.
3. `pcat-factory-reset.sh` must exist when the PMU requests a factory reset.

## Verified in this repository

| Check | Command | Result |
|---|---|---|
| Build | `dotnet build Photonicat.OpenWrt.sln` | 0 warnings, 0 errors |
| Unit tests | `dotnet run --project tests/<project>` for each of the seven test projects | 210 tests, 0 failures, 3 skipped |
| Formatting | `dotnet format Photonicat.OpenWrt.sln --verify-no-changes` | clean |
| Diff hygiene | `git diff --check` | clean |

The three skipped tests are the socket level tests: they need a writable, short path for the Unix
domain socket, which the build sandbox does not provide.

`dotnet test --solution Photonicat.OpenWrt.sln` is configured through the `test` section of
`global.json` to use the Microsoft.Testing.Platform runner. It could not be executed in the build
sandbox because the sandbox blocks named pipes, which the test host uses for its connection to
`dotnet test`; the same test assemblies were executed directly instead.

## Verified on a Photonicat v1 device

Device: `photonicatWrt 25.02.0`, target `rockchip/armv8`, kernel 6.12.28, musl libc, aarch64.
The daemon was published as a self-contained, trimmed `linux-musl-arm64` build and run from
`/tmp`; the baseline daemon was stopped first with `SIGUSR1` and `SIGTERM`, which leaves the PMU
watchdog disabled and therefore does not reboot the device.

| Check | Result |
|---|---|
| Binary starts on musl | yes; a missing configuration exits with code 1 like the baseline |
| Serial port | opened `/dev/ttyS4` at 115200 baud |
| Start-up sequence | schedule, charger auto start, voltage thresholds, firmware version, power-on event, watchdog |
| Firmware version | `RA2E1240103000` read from the PMU |
| Wall clock | host clock set from the PMU clock on the first status report |
| Status reports | parsed continuously; `pmu-status` and the mirrors agree (`battery-voltage` 4283 mV, mirror `Voltage` 4283000) |
| Host mirrors | `/run/state/namespaces/Battery/*` and `/dev/fake_battery` rewritten by the daemon |
| Heartbeat and watchdog | device stayed up for the whole session (uptime kept increasing, no log warnings) |
| Control socket | all seven commands answered over `/tmp/pcat-manager.sock` |
| ubus | `ubus list pcat`, `ubus call pcat pmu_status`, `pmu_fw_version_get`, the two getters and all three setters answered; deferred actions ran after the response and `/etc/pcat-manager-userdata.conf` was written |
| Shutdown handshake | a scheduled shutdown event raised the shutdown request, the stand-in `poweroff` was started, `SIGUSR1` and `SIGTERM` started the sequence and the PMU acknowledged `HOST_REQUEST_SHUTDOWN` within two seconds |
| Complete power-off | with the real `poweroff` the init system sent `SIGTERM`, the daemon ran the handshake (`PMU accepted the shutdown request`), the system powered down and the scheduled power-on entry brought the device back at the programmed minute |
| Power cut and recovery | the PMU cut host power about two minutes after a request the host did not honour; the device came back at the programmed time through the scheduled power-on entry pushed with `schedule-power-event-set`, and the init script restored the baseline daemon |
| Reboot handshake | `SIGTERM` without `SIGUSR1` started the sequence, the PMU acknowledged `WATCHDOG_TIMEOUT_SET`, the daemon exited and the PMU watchdog reset the host; the baseline daemon came back on its own |
| Plugin against the baseline | the rpcd plugin answered `ubus call pcat pmu_status` while the baseline C daemon owned the control socket |

## Not verified

The following items still need a Linux arm64 environment or the device itself. None of them was
executed, and a successful build does not imply that they work.

- NativeAOT publish and linking for `linux-arm64`, and the resulting binary size. The device test
  used a self-contained, trimmed build because NativeAOT cannot be cross-compiled from Windows.
- `PMU_REQUEST_FACTORY_RESET`, which runs `pcat-factory-reset.sh` and erases the PMU data flash.
- The procd init script and the permanent installation paths.
- Long running stability of the shutdown and reboot paths beyond the single runs above.

## Suggested verification order on the device

1. Install the binaries and the init script, keep the old daemon stopped, and confirm that
   `photonicat-pm.ko` is not loaded.
2. Start the daemon with `[Debug] OutputLog=1` and check that the start-up sequence, the firmware
   version and the periodic status reports appear in `/tmp/pcat-manager.log`.
3. Verify `/sys`-independent mirrors: `cat /run/state/namespaces/Battery/*` and
   `cat /dev/fake_battery` while the battery state changes.
4. Run `ubus call pcat pmu_status` and the other methods listed in `docs/operations.md`.
5. Exercise a scheduled power-on and a charger-on auto start timeout.
6. Verify the shutdown handshake by sending SIGUSR1 and then SIGTERM, and the reboot handshake by
   sending SIGTERM alone.
