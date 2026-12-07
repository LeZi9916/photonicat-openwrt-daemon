# Packaging

`build_packages.py` builds the OpenWrt packages for the daemon. It produces both formats used by
OpenWrt:

| Format | Manager | File name |
|---|---|---|
| `ipk` | opkg | `photonicat-manager_<version>_<arch>.ipk` |
| `apk` | apk-tools | `photonicat-manager-<version>.apk` |

The OpenWrt package format is **ipk**; `ipa` is the iOS format and is not used here.

## Requirements

- Python 3.9 or newer. Only the standard library is used, so the script runs on Linux, macOS and
  Windows and does not need `ar`, `tar`, `gzip` or `apk` on the build host.
- The published NativeAOT binaries for `linux-arm64`. The script rejects anything that is not an
  AArch64 ELF file.

## Usage

```sh
python3 packaging/build_packages.py \
    --daemon artifacts/aot/daemon/pcat-manager \
    --rpcd artifacts/aot/rpcd/pcat \
    --version 0.1.0 \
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
| `/etc/init.d/pcat-manager` | 0755 | init script |
| `/etc/pcat-manager.conf` | 0644 | configuration, declared as a conffile |

## Metadata

The default package name is `photonicat-manager` and the default version is `0.1.0`. The package
declares `Replaces: pcat-manager-v1` and `Conflicts: pcat-manager-v1`, because it installs the same
paths as the package currently on the device. Use `--no-replace` when the old package has already
been removed.

The init script deviates from the one shipped with the baseline package in two ways:

- `stop()` sends `SIGUSR1` before stopping, so stopping the service does not start the PMU reboot
  handshake and reboot the device.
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
ar t dist/photonicat-manager_0.1.0_aarch64_generic.ipk
tar -tzf control.tar.gz
tar -tzf data.tar.gz
```

## Installing on the device

```sh
scp dist/photonicat-manager_0.1.0_aarch64_generic.ipk photonicat-openwrt:/tmp/
ssh photonicat-openwrt 'opkg install /tmp/photonicat-manager_0.1.0_aarch64_generic.ipk'
```

For apk, the package is unsigned, so the target needs
`apk add --allow-untrusted photonicat-manager-0.1.0.apk`.

## Limitations

- `conffiles` is an opkg concept; apk-tools does not honour it, so an upgrade overwrites
  `/etc/pcat-manager.conf`.
- The built-in apk writer is verified structurally only. Confirm the package with `apk add` on a
  test system before relying on it.
- The `arch` value follows OpenWrt naming (`aarch64_generic`); adjust it with `--arch` when the
  target feed uses a different name.
- A revision suffix can be added through the version, for example `--version 0.1.0-r1`.
