# Design

## Assemblies

| Assembly | Responsibility | Depends on |
|---|---|---|
| `Photonicat.OpenWrt.Pmu.Protocol` | Frame encode and decode, CRC-16/MODBUS, payload layouts, battery curves and gauge. Pure functions, no I/O. | – |
| `Photonicat.OpenWrt.Pmu.Transport` | `ISerialPort` abstraction, the POSIX termios implementation and the stop-and-wait link layer. | Protocol |
| `Photonicat.OpenWrt.Pmu` | `PmuManager`: start-up sequence, heartbeat, status handling, host mirrors, schedule evaluation, shutdown and reboot handshakes. | Protocol, Transport, Config |
| `Photonicat.OpenWrt.Config` | Key file reader and writer, main and user configuration models with the baseline validation rules. | – |
| `Photonicat.OpenWrt.CpuScheduler` | CPU frequency control, core hotplug, load prediction, thermal curves, restore point and heartbeat. | Config |
| `Photonicat.OpenWrt.Control` | NUL framed message reader, response builder, command dispatcher, Unix socket server and client. | Config, CpuScheduler, Pmu, Protocol |
| `Photonicat.OpenWrt.Daemon` | Entry point, logger, link pump, tick loop, signal handling. | all of the above |
| `Photonicat.OpenWrt.Rpcd` | rpcd exec plugin that maps ubus methods to control socket commands. | Control |

Namespaces mirror the directory and assembly names under `Photonicat.OpenWrt.*`.

## Data flow

```
serial port ──► PmuLink ──► PmuManager ──► host mirrors (statefs, /dev/fake_battery)
                  ▲              │
                  │              └──► ShutdownRequested ──► daemon ──► poweroff
                  │
        commands ─┴── PmuManager ◄── ControlCommandDispatcher ◄── ControlServer ◄── rpcd plugin
```

- `PmuLink` owns the byte stream: it accumulates reads in `PmuFrameReader`, matches
  acknowledgements, retries and hands frames addressed to the host to `PmuManager`.
- `PmuManager` turns frames into state and side effects, and turns configuration and control
  commands into outgoing frames. It never blocks and never writes to the port itself.
- `ControlServer` accepts connections, splits requests on the NUL byte, and asks
  `ControlResponseBuilder` for a response. Handlers return a deferred action that runs after the
  response has been written, which preserves the "answer first, act later" behaviour of the
  baseline setters.
- The rpcd plugin is a separate process: it translates ubus arguments into a control socket
  request and prints the response object.
- The CPU scheduler is optional and off by default. When it is enabled it owns the frequency
  domain: `/proc/stat` feeds the load predictor, the predictor and the thermal curves feed the
  policy engine, and the engine writes `scaling_setspeed`, `cpu*/online` and the passive thermal
  trips. It publishes an immutable status snapshot that the control commands read.

## Threading and timing

- The link state machine is driven by `PmuLinkPump` on a dedicated long running thread. Each
  iteration calls `PmuLink.ProcessOnce()` and then waits in `poll()` for readability, writability
  or the suggested timeout, so no protocol code blocks and no busy loop is created.
- `PcatDaemon` runs a `PeriodicTimer` that calls `PmuManager.Tick()` once per second: port
  recovery, charger timestamp refresh, heartbeat and shutdown evaluation.
- The control server uses one task per connection; command handlers are synchronous because they
  only touch cached state and enqueue frames.
- Protocol timing uses the monotonic timestamp of `TimeProvider`; wall clock reads are only used
  for the PMU clock synchronisation and the schedule comparison. Both are injectable, which is how
  the tests stay deterministic.
- The CPU scheduler runs its own loop on a dedicated task and takes its timing from the same
  injectable `TimeProvider`; `Tick()` is public so the tests drive it without a timer. It never
  blocks the link pump or the control socket, and it restores the kernel state before any PMU
  handshake starts.

## NativeAOT

- No reflection based serialization: JSON is read with `JsonDocument` and written with
  `Utf8JsonWriter`.
- Native calls use source generated `LibraryImport` declarations; the only unsafe code is the
  termios block and the read and write calls.
- `IsAotCompatible` and `IsTrimmable` are enabled for every library so the trim and AOT analyzers
  run during a normal build.
- Logging uses a hand written `ILoggerProvider`; the daemon does not take a dependency on the
  concrete logging package.

## Testing

- `tests/` mirrors `src/`. Protocol, link, manager, configuration and dispatcher behaviour is
  covered by unit tests with a fake serial port, a fake link, a fake host and an injected clock.
- Socket level tests start the real server and client; they skip themselves when the platform
  cannot host a Unix domain socket.
- `tests/Photonicat.OpenWrt.TestSupport` holds the deterministic clock shared by the test projects.
