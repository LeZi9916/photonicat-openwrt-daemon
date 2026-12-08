# Packaging

There are two ways to build the OpenWrt packages for the daemon:

| Way | Use it when |
|---|---|
| `packaging/openwrt/Makefile` | the package is built inside an OpenWrt SDK or buildroot and selected in `menuconfig` |
| `packaging/build_packages.py` | already published binaries are packaged by hand, without an OpenWrt SDK |

The Makefile publishes both NativeAOT binaries with the OpenWrt cross toolchain, so it needs the
.NET SDK on the build host and no separate cross build. See `docs/platform-support.md` for the
verified SDK build, the `--target=<triple>` linker wrapper and the resulting package metadata.

## Build with the OpenWrt SDK

```sh
mkdir -p package/photonicat-manager
cp <repo>/packaging/openwrt/{Makefile,pcat-manager.init,pcat-manager.conf,aot-link-wrapper.sh} \
    package/photonicat-manager/
echo 'CONFIG_PACKAGE_photonicat-manager=y' >> .config
make defconfig
make package/photonicat-manager/compile
```

The package directory needs these four files next to each other; the Makefile installs the init
script and the configuration from its own directory and builds the wrapper into
`$(PKG_BUILD_DIR)`.

## Build with build_packages.py

`build_packages.py` builds the OpenWrt packages for the daemon. It produces both formats used by
OpenWrt:

| Format | Manager | File name |
|---|---|---|
| `ipk` | opkg | `photonicat-manager_<version>_<arch>.ipk` |
| `apk` | apk-tools | `photonicat-manager-<version>.apk` |

The OpenWrt package format is **ipk**; `ipa` is the iOS format and is not used here.

## ipk layout

An ipk is a gzip compressed tar archive with three members:

```
./debian-binary      "2.0\n"
./data.tar.gz        payload, directories first as directory members
./control.tar.gz     control, conffiles, postinst, prerm
```

The classic `ar` layout is **not** accepted by the opkg on the tested device
(`opkg version d038e5b6d155784575f62a66a8bb7e874173e92e (2022-02-24)`); it fails with
`pkg_init_from_file: Malformed package file`. Directory members have to be real directory entries:
writing them as empty files makes opkg fail with `wfopen: /usr: Is a directory`.

## Requirements

- Python 3.9 or newer. Only the standard library is used, so the script runs on Linux, macOS and
  Windows and does not need `ar`, `tar`, `gzip` or `apk` on the build host.
- The published NativeAOT binaries for `linux-arm64`. The script rejects anything that is not an
  AArch64 ELF file. The binaries must link against the libc soname of the target, which is
  `libc.so` on OpenWrt; see `docs/platform-support.md` for the cross build that was verified.

## Usage

```sh
python3 packaging/build_packages.py \
    --daemon artifacts/aot/daemon/pcat-manager \
    --rpcd artifacts/aot/rpcd/pcat \
    --version 0.2.0 \
    --arch aarch64_generic \
    --out dist \
    --verify
```

Useful options:

| Option | Meaning |
|---|---|
| `--format ipk,apk` | formats to build (default both) |
| `--depends libc` | comma separated dependencies |
| `--replaces pcat-manager-v1` | package this one replaces; also declared as `Conflicts` |
| `--no-replace` | do not declare `Replaces` and `Conflicts` |
| `--source-date-epoch <n>` | fixed timestamp for reproducible output |
| `--verify` | print the member list, the control metadata and the apk data hash |

When `apk` is on the `PATH`, the apk package is produced with `apk mkpkg`; otherwise the built-in
writer emits the two gzip segments itself.

## Installed files

| Path | Mode | Contents |
|---|---|---|
| `/usr/bin/pcat-manager` | 0755 | daemon binary |
| `/usr/libexec/rpcd/pcat` | 0755 | rpcd exec plugin (ubus object `pcat`) |
| `/usr/libexec/pcat-cpu-restore` | 0755 | restores the CPU state the scheduler changed; also runs as a watchdog |
| `/etc/init.d/pcat-manager` | 0755 | init script |
| `/etc/pcat-manager.conf` | 0644 | configuration, declared as a conffile |
| `/etc/pcat-manager-cpu.conf` | 0644 | CPU scheduler configuration (`Enable=0`), declared as a conffile |

## Metadata

The default package name is `photonicat-manager` and the default version is `0.2.0`. The package
declares `Replaces: pcat-manager-v1` and `Conflicts: pcat-manager-v1`, because it installs the same
paths as the package currently on the device. Use `--no-replace` when the old package has already
been removed.

The package built by `packaging/openwrt/Makefile` differs in two ways:

- It declares `Conflicts: pcat-manager-v1` only. The OpenWrt control file has no `Replaces` field.
- It depends on `libc` and `libgcc`. The binaries link against `libgcc_s.so.1`, which the
  `libgcc1` package of the target provides. `build_packages.py` uses `--depends libc` by default
  because the device it was tested on already has `libgcc1` installed.

The init script deviates from the one shipped with the baseline package in three ways:

- `start()` passes `-D`, like the baseline, so `start-stop-daemon` returns instead of waiting for a
  foreground daemon.
- `stop()` sends `SIGUSR1` with `service_signal` before stopping, so stopping the service does not
  start the PMU reboot handshake and reboot the device. It does not use `killall pcat-manager`,
  because the shell that runs the init script has the process name `pcat-manager` and would be
  killed by its own `killall`.
- `shutdown()` touches `/tmp/pcat-shutdown.tmp`, which is the name the daemon looks for. The
  baseline init script on the tested device uses `/tmp/pcat-manager-shutdown.tmp`, which the daemon
  ignores.

## Verification

`--verify` re-reads the archives and prints:

- the ipk members (`debian-binary`, `control.tar.gz`, `data.tar.gz`), the control file and the
  data file list;
- the apk gzip segments, `.PKGINFO`, the data file list and whether `datahash` matches the data
  segment.

The structure can also be checked with independent tools:

```sh
ar t dist/photonicat-manager_0.2.0_aarch64_generic.ipk
tar -tzf control.tar.gz
tar -tzf data.tar.gz
```

## Installing on the device

`packaging/openwrt` also holds the device side scripts:

| Script | Purpose |
|---|---|
| `deploy.sh` | back up, stop the baseline, smoke test the new binaries, remove `pcat-manager-v1`, install the package, restart rpcd and verify; it rolls back on any failure |
| `verify.sh` | check the daemon process, the ubus object `pcat` and the host mirrors |
| `rollback.sh` | reinstall `pcat-manager-v1` from a backup directory and restore the configuration |

```sh
scp dist/photonicat-manager_0.2.0_aarch64_generic.ipk photonicat-openwrt:/tmp/
scp artifacts/aot/daemon/pcat-manager artifacts/aot/rpcd/pcat photonicat-openwrt:/tmp/pcat-aot-src/
scp packaging/openwrt/deploy.sh packaging/openwrt/verify.sh packaging/openwrt/rollback.sh photonicat-openwrt:/root/pcat-deploy/
ssh photonicat-openwrt 'sh /root/pcat-deploy/deploy.sh /tmp/photonicat-manager_0.2.0_aarch64_generic.ipk /tmp/pcat-aot-src/pcat-manager /tmp/pcat-aot-src/pcat'
```

The smoke test runs the new daemon and plugin from `/tmp` while the baseline package is still
installed, so a binary that cannot start leaves the device on the baseline. Every backup is kept
below `/root/pcat-rollback/<timestamp>`; `deploy.sh` prints the matching rollback command, and
`rollback.sh` without an argument uses the newest backup.

For apk, the package is unsigned, so the target needs
`apk add --allow-untrusted photonicat-manager-0.2.0.apk`.

## Limitations

- `conffiles` is an opkg concept; apk-tools does not honour it, so an upgrade overwrites
  `/etc/pcat-manager.conf`.
- The built-in apk writer is verified structurally only. Confirm the package with `apk add` on a
  test system before relying on it.
- The `arch` value follows OpenWrt naming (`aarch64_generic`); adjust it with `--arch` when the
  target feed uses a different name.
- A revision suffix can be added through the version, for example `--version 0.2.0-r1`.
