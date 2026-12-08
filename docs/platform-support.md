# Platform support and verification

## Targets

| Aspect | Value |
|---|---|
| Target platform | Linux arm64 (RK3568), OpenWrt |
| Runtime | NativeAOT, single file per executable |
| Development host | Windows with the .NET 11 SDK |
| NativeAOT build host | WSL2, Alpine 3.24.4 on x86_64, with an aarch64 musl sysroot |
| Target framework | `net11.0` |

## Preconditions on the target

1. **The `photonicat-pm` kernel module must not be loaded.** It is a serdev driver for the same
   UART: it takes the port away from user space, sends its own heartbeat and watchdog frames and
   registers its own power-off and restart handlers. The daemon owns the port instead.
2. The daemon runs as root: it opens `/dev/ttyS4`, writes `/dev/fake_battery`, creates
   `/run/state/namespaces/Battery` and calls `settimeofday`, which needs `CAP_SYS_TIME`.
3. `pcat-factory-reset.sh` must exist when the PMU requests a factory reset.

## NativeAOT cross build

NativeAOT links natively, so the binaries were published inside WSL2 on an Alpine 3.24.4 x86_64
distribution (`.NET SDK 11.0.100`, `clang 22.1.3`, `ld.lld`). The steps that were used:

```sh
# 1. an aarch64 musl sysroot from the Alpine mirror
apk --root /opt/aarch64-sysroot --keys-dir /etc/apk/keys \
    --repositories-file /etc/apk/repositories --arch aarch64 --initdb --no-cache \
    --allow-untrusted add musl-dev gcc libstdc++ zlib-dev

# 2. OpenWrt names its libc "libc.so", the Alpine sysroot names it "libc.musl-aarch64.so.1".
#    Replace the soname in a copy of the sysroot libc, otherwise the binaries ask for a
#    library that does not exist on the device.
#    (one occurrence of "libc.musl-aarch64.so.1\0" becomes "libc.so" padded with NUL bytes)

# 3. publish
dotnet publish src/Photonicat.OpenWrt.Daemon/Photonicat.OpenWrt.Daemon.csproj \
    -c Release -r linux-musl-arm64 -p:PublishAot=true \
    -p:SysRoot=/opt/aarch64-sysroot -p:LinkerFlavor=lld \
    -p:CompressSymbols=false -p:StripSymbols=false -o out/daemon
```

`StripSymbols=false` is used because the host `objcopy` only handles x86 targets; the binaries keep
their debug information. `CompressSymbols=false` avoids a linker that has to support `-gz=zlib`.

Results of the published binaries:

| Check | Value |
|---|---|
| Type | ELF 64-bit LSB pie executable, ARM aarch64 |
| Interpreter | `/lib/ld-musl-aarch64.so.1` |
| Needed library | `libc.so` |
| Missing global symbols against the device `/lib/libc.so` | none (`nm -D` on both sides) |
| Size | 12.1 MB daemon, 9.6 MB rpcd plugin, both unstripped |

## OpenWrt build system integration

`packaging/openwrt/Makefile` builds the package inside an OpenWrt SDK or buildroot, so the daemon
can be selected in `menuconfig` and built together with the rest of the image. The Makefile
publishes both NativeAOT binaries with the OpenWrt cross toolchain, which means the binaries are
linked against the toolchain libc and need no sysroot patch.

Verified with `openwrt-sdk-25.12.6-rockchip-armv8_gcc-14.3.0_musl.Linux-x86_64` (sha256
`2a45cbfa7e6cce588d006039205afba03bd242e90d2df4dc442920716a642ce0`) on an Ubuntu 24.04.1 x86_64
host with `.NET SDK 11.0.100`:

```sh
# in the package directory of the SDK
mkdir -p package/photonicat-manager
cp <repo>/packaging/openwrt/{Makefile,pcat-manager.init,pcat-manager.conf,aot-link-wrapper.sh} \
    package/photonicat-manager/
echo 'CONFIG_PACKAGE_photonicat-manager=y' >> .config
make defconfig
make package/photonicat-manager/compile
```

Two details are specific to this combination:

- The ILCompiler adds `--target=<triple>` to the compiler and linker command when the build host
  and the target architecture differ. The OpenWrt gcc is a cross compiler already and rejects that
  option, so the publish runs through `aot-link-wrapper.sh`, which removes it and forwards every
  other argument. An empty `TargetTriple` does not suppress it.
- `PKG_SOURCE_URL` and `PKG_SOURCE_VERSION` are not passed on the command line of a full `make`,
  because every package inherits command line variables and the toolchain packages would then try
  to download from the same URL. Override them in the package Makefile or in `rules.mk` instead.

Results of the SDK build:

| Check | Value |
|---|---|
| Package formats | `photonicat-manager_0.1.0-r1_aarch64_generic.ipk` and `photonicat-manager-0.1.0-r1.apk` |
| Type | ELF 64-bit LSB pie executable, ARM aarch64, stripped by `rstrip.sh` |
| Interpreter | `/lib/ld-musl-aarch64.so.1` |
| Needed libraries | `libc.so`, `libgcc_s.so.1` |
| Dependency scan | `pkginfo/photonicat-manager.missing` is not created; both libraries are provided |
| Control metadata | `Depends: libc, libgcc1`, `Conflicts: pcat-manager-v1`, conffile `/etc/pcat-manager.conf` |
| Size | 2.97 MB daemon, 2.38 MB rpcd plugin |
| Installed on the device | `opkg install` upgraded to `0.1.0-r1`; `ubus call pcat pmu_status`, `pmu_fw_version_get`, the host mirrors and `packaging/openwrt/verify.sh` all passed |

The OpenWrt ipk control file has no `Replaces` field, so only `Conflicts: pcat-manager-v1` is
declared. The package built by `packaging/build_packages.py` declares both, because it is installed
by hand over the baseline package.

## Verified with the 0.2.0 package on the device

The 0.2.0 package carries the separated frequency and core policy. It was cross built with the same
OpenWrt SDK and cross toolchain, packaged by `packaging/build_packages.py`, and installed over
`0.1.0-r1` on the device:

| Check | Result |
|---|---|
| Package | `photonicat-manager_0.2.0_aarch64_generic.ipk`, sha256 `89c1439e…509fdb`, `Version: 0.2.0` |
| Binaries | ELF 64-bit LSB pie executable, ARM aarch64, interpreter `/lib/ld-musl-aarch64.so.1` |
| Upgrade | `opkg install` upgraded the package in place and kept `/etc/pcat-manager.conf`; the CPU configuration was preserved and given the new hold keys |
| Service | the init script enabled and started the daemon, and the `--watchdog` restore script was started with it |
| PMU link | `pmu_status` reports the battery voltage and `pmu_fw_version_get` answers `RA2E1240103000` |
| CPU scheduler | `cpu_scheduler_config_get` reports `core-up-hold-ms=500`, `core-down-hold-ms=15000` and `core-cooldown-ms=3000`; the daemon holds `userspace` and reports no error |
| Idle behaviour | 151 s of sampling at 100 ms: one governor sample per read, `userspace` every time, no online-mask change, 15 status reads without an error |
| Burst behaviour | four busy loops for four seconds: the mask went from two to four cores in one decision, then fell back one core about 15 s apart, so the escalation is immediate and the de-escalation keeps its hold and cooldown |

The package maintainer scripts must keep LF line endings: a CRLF copy made opkg treat the conffile
names as paths with a trailing carriage return and made the postinst unrunnable. `.gitattributes`
now pins `packaging/openwrt/postinst`, `prerm` and `conffiles` to LF.

## Verified in this repository

| Check | Command | Result |
|---|---|---|
| Build | `dotnet build Photonicat.OpenWrt.sln` | 0 warnings, 0 errors |
| Unit tests | `dotnet run --project tests/<project>` for each of the eight test projects | 334 tests, 0 failures, 3 skipped |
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

## Verified with the installed NativeAOT package

The same device, after replacing `pcat-manager-v1` with `photonicat-manager 0.1.0` through
`packaging/openwrt/deploy.sh`:

| Check | Result |
|---|---|
| Smoke test before touching the packages | the NativeAOT daemon started from `/tmp` and answered `pmu_status` through the NativeAOT rpcd plugin |
| Package removal and install | `opkg remove pcat-manager-v1` and `opkg install photonicat-manager_0.1.0_aarch64_generic.ipk` succeeded |
| Installed binaries | `/usr/bin/pcat-manager` and `/usr/libexec/rpcd/pcat` match the published sha256 sums |
| ubus after an rpcd restart | `pmu_status`, `pmu_fw_version_get`, `schedule_power_event_get` and `charger_on_auto_start_get` answered |
| Host mirrors | `/run/state/namespaces/Battery/*` and `/dev/fake_battery` rewritten by the installed daemon |
| Init script | `start`, `stop` and `restart` through `/etc/init.d/pcat-manager` stop and start the daemon; `stop` disables the PMU watchdog first, so the device does not reboot |
| Autostart | `/etc/rc.d/S09pcat-manager` and `/etc/rc.d/K89pcat-manager` are in place |
| Rollback | `packaging/openwrt/rollback.sh` reinstalled `pcat-manager-v1 1.0.16-18`, restored the configuration and started the baseline daemon again; the deployment was then repeated successfully |

## Not verified

The following items still need a Linux arm64 environment or the device itself. None of them was
executed, and a successful build does not imply that they work.

- `PMU_REQUEST_FACTORY_RESET`, which runs `pcat-factory-reset.sh` and erases the PMU data flash.
- A full reboot with the installed package: the init script was verified with `start`, `stop` and
  `restart`, but the device was not rebooted after the installation.
- Long running stability of the shutdown and reboot paths beyond the single runs above.
- The apk package on a target with apk-tools; only the ipk was installed.
- The SDK build on another architecture: only `aarch64_generic` was built. The architecture
  mapping in `packaging/openwrt/Makefile` covers `arm64`, `arm`, `x86`, `x64`, `ppc64le` and
  `riscv64`, and the unsupported case is rejected by `Build/Compile`, but none of the other
  mappings was executed.
- The CPU scheduler on a device. `docs/cpu-scheduler.md` lists the 34 checks that passed with a
  throwaway host driving the scheduler against the real sysfs, procfs and thermal sources, and the
  ubus checks that passed on the running daemon afterwards. The package installation of the new
  files was not executed: the files were installed by hand and the device was rebooted.
- The power saving of the scheduler. `time_in_state`, the temperatures and the battery runtime were
  not measured, so the sweet spot is derived from the supply voltages the device reports, not from
  a measured curve. Only the temperature under a four core load at 1992000 kHz was observed
  (about 70 °C).
- RK3568B2 boards. The device used here reports `rockchip,rk3568`; the scheduler reads the
  operating points and their voltages at run time, but a B2 board was not available.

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
