# photonicat-openwrt-daemon

A C# / .NET 11 daemon for the Photonicat v1 board that talks to the PMU microcontroller
(Renesas RA2E1) over a serial port and exposes the result to OpenWrt through a Unix domain socket
and an rpcd plugin for LuCI.

The behaviour baseline is the `v1` branch of
[photonicat/rockchip_rk3568_pcat_manager](https://github.com/photonicat/rockchip_rk3568_pcat_manager)
(commit `6f16e4a`). Modem management and network routing are intentionally **not** implemented;
they are owned by LuCI and mwan3.

## Layout

| Path | Contents |
|---|---|
| `src/Photonicat.OpenWrt.Pmu.Protocol` | Frame codec, CRC-16/MODBUS, payload layouts, battery gauge |
| `src/Photonicat.OpenWrt.Pmu.Transport` | POSIX serial port and the stop-and-wait link layer |
| `src/Photonicat.OpenWrt.Pmu` | PMU manager: start-up sequence, heartbeat, status, schedule, shutdown |
| `src/Photonicat.OpenWrt.Config` | Key file reader and the two configuration models |
| `src/Photonicat.OpenWrt.Control` | Unix socket control server, command dispatcher, client |
| `src/Photonicat.OpenWrt.Daemon` | Process entry point, signals, logging, link pump |
| `src/Photonicat.OpenWrt.Rpcd` | rpcd exec plugin exposing the `pcat` ubus object |
| `tests/` | Unit tests mirroring `src/`, plus socket level tests |
| `packaging/openwrt/` | procd init script and a sample configuration |
| `docs/` | Baseline specification, design, compatibility, platform support, operations |

## Build and test

```sh
dotnet build Photonicat.OpenWrt.sln
dotnet test --solution Photonicat.OpenWrt.sln
dotnet format Photonicat.OpenWrt.sln --verify-no-changes
```

Publish the NativeAOT binaries for the target:

```sh
dotnet publish src/Photonicat.OpenWrt.Daemon -c Release -r linux-arm64
dotnet publish src/Photonicat.OpenWrt.Rpcd -c Release -r linux-arm64
```

The publish step needs a Linux arm64 toolchain (or a cross toolchain) and must be verified on the
target; see [docs/platform-support.md](docs/platform-support.md).

## Documentation

- [docs/baseline-v1.md](docs/baseline-v1.md) — protocol and payload specification of the baseline
- [docs/design.md](docs/design.md) — assemblies, data flow and threading
- [docs/compatibility.md](docs/compatibility.md) — intentional deviations from the baseline
- [docs/platform-support.md](docs/platform-support.md) — what is verified where, and what is not
- [docs/operations.md](docs/operations.md) — installation, signals, ubus methods, configuration
