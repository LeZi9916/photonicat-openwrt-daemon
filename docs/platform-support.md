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
| Unit tests | `dotnet run --project tests/<project>` for each of the six test projects | 198 tests, 0 failures, 3 skipped |
| Formatting | `dotnet format Photonicat.OpenWrt.sln --verify-no-changes` | clean |
| Diff hygiene | `git diff --check` | clean |

The three skipped tests are the socket level tests: they need a writable, short path for the Unix
domain socket, which the build sandbox does not provide.

`dotnet test --solution Photonicat.OpenWrt.sln` is configured through the `test` section of
`global.json` to use the Microsoft.Testing.Platform runner. It could not be executed in the build
sandbox because the sandbox blocks named pipes, which the test host uses for its connection to
`dotnet test`; the same test assemblies were executed directly instead.

## Not verified

The following items need a Linux arm64 environment or the device itself. None of them was executed,
and a successful build does not imply that they work.

- NativeAOT publish and linking for `linux-arm64`, and the resulting binary size.
- Real serial traffic: frame timing, the three retries, port recovery and the heartbeat.
- The status report layout of the current PMU firmware, in particular offsets 15 to 19. The
  baseline daemon and the kernel module disagree about them; the daemon follows the baseline.
- `settimeofday` behaviour and the PMU clock synchronisation.
- Consumers of `/run/state/namespaces/Battery` and `/dev/fake_battery`.
- The rpcd plugin against a real rpcd and ubus, including the blob message type numbers used in the
  `list` output.
- The procd init script.
- The shutdown and reboot handshakes and the SIGTERM and SIGUSR1 behaviour.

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
