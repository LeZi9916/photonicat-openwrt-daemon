# CPU scheduler

The daemon can drive the CPU frequency domain itself: it selects the frequency, brings cores online
and offline, predicts the load so that it can act before the work arrives, and applies its own
thermal curve. The scheduler is **disabled by default**; nothing about the PMU link, the control
socket or the kernel governor changes until it is enabled.

## What the scheduler takes over

| Kernel knob | Without the scheduler | With the scheduler enabled |
|---|---|---|
| `scaling_governor` | `schedutil` | `userspace`; the daemon writes `scaling_setspeed` |
| `scaling_min_freq` / `scaling_max_freq` | kernel defaults | `MinFreqKHz` / `MaxFreqKHz` |
| `cpu*/online` | every core online | between `MinOnlineCores` and `MaxOnlineCores` |
| passive thermal trips of `cpu-thermal` | 70 °C and 75 °C | raised to `KernelPassiveTripCelsius` |

Three things are never touched:

- the **critical** thermal trip (95 °C on the Photonicat v1), so the emergency power-off of the
  kernel keeps working;
- the `mode` attribute of a thermal zone, because disabling a zone also disables its critical trip;
- `emul_temp`, because an emulated temperature blinds the kernel.

The device this was designed for has no `user_space` thermal governor (`available_policies` only
offers `step_wise` and `power_allocator`) and `cdev0_trip_point` is read-only, so "disable the
kernel thermal throttling" is implemented by raising the passive trips instead of unbinding the
cooling device.

## Why 1416 MHz is the sweet spot

The Photonicat v1 reports one frequency domain for all four Cortex-A55 cores, so the frequency is
shared and only the core count can be changed per core. The supply voltages the device actually
applies (read from `/sys/kernel/debug/opp/cpu0/opp:*/supply-0/u_volt_target`) are:

| Frequency | Voltage | V² | Energy per instruction | Throughput |
|---|---|---|---|---|
| 408 – 1416 MHz | 900 mV | 0.810 | baseline | up to 1416 MHz |
| 1608 MHz | 975 mV | 0.951 | +17.4 % | +13.6 % |
| 1800 MHz | 1050 mV | 1.103 | +36.1 % | +27.1 % |
| 1992 MHz | 1150 mV | 1.323 | +63.3 % | +40.7 % |

Energy per instruction grows with the square of the voltage, so the highest frequency that still
runs at the lowest voltage is the efficiency knee: **1416 MHz**. Every step above it costs more
energy per instruction than it returns in throughput, which is why `SkipInefficientFrequencies=1`
keeps only the lowest frequency, the knee and the maximum. With the default limits the candidate
set is therefore `{408000, 1416000, 1992000}` kHz.

The voltage table is read at run time, so a board with a different table is handled without a code
change; `VoltageTableMicrovolts` overrides it and `docs/platform-support.md` lists what was verified.

## Control loop

Every `SampleIntervalMs` the scheduler:

1. reads `/proc/stat` and derives the utilization of every online core;
2. turns it into a work rate (`busy fraction × current frequency`) and predicts it with double
   exponential smoothing `PredictionHorizonMs` ahead;
3. raises the demand when a core is pegged (at least 95 % busy) while more processes are runnable
   than cores are online, because the utilization of the online cores hides the queued work;
4. reads the temperatures every `ThermalIntervalMs` and evaluates the thermal curves;
5. builds the ladder of `(frequency, cores)` steps that the limits and the thermal caps allow;
6. picks the cheapest step that serves the predicted work rate at `TargetUtilization`;
7. writes `scaling_setspeed` and, when the core count changes, `cpu*/online`;
8. publishes an immutable status snapshot and refreshes the heartbeat file.

Escalation is immediate, because a missed demand costs latency. De-escalation needs the lower step
to stay sufficient for `DownHoldMs`, and a core change needs `CoreCooldownMs` since the last one.
Cores are taken offline from the highest index down and brought online from the lowest index up;
CPU0 stays online unless `AllowCpu0Offline=1`.

The ladder is ordered by cost:

1. `MinFreqKHz` with `MinOnlineCores`;
2. every allowed frequency up to the knee with `MinOnlineCores`;
3. the knee with more cores, up to `MaxOnlineCores`;
4. every allowed frequency above the knee with `MaxOnlineCores`.

## Thermal management

`Curve` maps a temperature to the highest frequency the scheduler may select, `CoreCurve` maps it
to the highest number of online cores. A limit tightens as soon as its point is reached and is
released only after the temperature fell `HysteresisCelsius` below that point.

At `EmergencyCelsius` the scheduler drops to the lowest step and **restores the kernel thermal
trips**, so the kernel throttles again; it takes the throttling back once the temperature fell
below `EmergencyCelsius - HysteresisCelsius`.

## Parameters

The file is `/etc/pcat-manager-cpu.conf`; a missing file and every invalid value fall back to the
defaults, and the reason is logged. Values are validated against the device: frequencies are
clamped to the available operating points, core counts to the present cores, and an inverted range
is rejected.

### `[Scheduler]`

| Key | Default | Meaning |
|---|---|---|
| `Enable` | `0` | `1` starts the scheduler with the daemon |
| `MinFreqKHz` | `0` | lowest frequency; `0` uses the device minimum |
| `MaxFreqKHz` | `0` | highest frequency; `0` uses the device maximum |
| `MinOnlineCores` | `1` | lowest number of online cores |
| `MaxOnlineCores` | `0` | highest number of online cores; `0` uses every present core |
| `AllowCpu0Offline` | `0` | `1` allows taking CPU0 offline |
| `SampleIntervalMs` | `100` | control loop interval, 50 to 1000 |
| `TargetUtilization` | `75` | utilization the scheduler aims for, in percent |
| `IdleUtilization` | `10` | below this the lowest step is enough |
| `DownHoldMs` | `2000` | time a lower step must stay sufficient |
| `CoreCooldownMs` | `3000` | minimum time between two core changes |
| `PredictionHorizonMs` | `200` | how far ahead the predictor looks |
| `EwmaAlpha` | `0.5` | smoothing factor of the level |
| `TrendBeta` | `0.2` | smoothing factor of the trend |
| `SpikeThreshold` | `25` | overshoot that bypasses the hold times, in percentage points |
| `SkipInefficientFrequencies` | `1` | keep only the floor, the knee and the maximum |
| `VoltageTableMicrovolts` | empty | `frequencyHz:microvolts` pairs that override the device |
| `OnBatteryMaxFreqKHz` | `0` | frequency cap while on battery; `0` disables it |

### `[Thermal]`

| Key | Default | Meaning |
|---|---|---|
| `Enabled` | `1` | `1` applies the thermal curves |
| `Zones` | `cpu-thermal;gpu-thermal` | zones to read; the highest reading applies |
| `IntervalMs` | `1000` | temperature reading interval, 200 to 5000 |
| `Curve` | `55:1992000;62:1416000;68:1104000;72:816000;76:600000;80:408000` | temperature to frequency curve |
| `CoreCurve` | `78:2;84:1` | temperature to core count curve; may be empty |
| `HysteresisCelsius` | `3` | temperature a point must fall below before it is released |
| `EmergencyCelsius` | `88` | hands the throttling back to the kernel; must stay below the critical trip |
| `KernelThermal` | `Raise` | `Raise` moves the passive kernel trips out of the way, `Keep` leaves them alone |
| `KernelPassiveTripCelsius` | `90` | temperature the passive trips are raised to |

A curve holds one to eight `celsius:value` points with strictly rising temperatures and
non-increasing values. `KernelThermal=Raise` requires `Enabled=1`.

## Control socket commands

| Command | Request fields | Response fields |
|---|---|---|
| `cpu-scheduler-status-get` | – | `enabled`, `governor`, `kernel-thermal`, `kernel-thermal-raised`, `current-freq-khz`, `target-freq-khz`, `min-freq-khz`, `max-freq-khz`, `sweet-spot-freq-khz`, `online-cpus`, `target-online-cores`, `cpu-utilization`, `measured-work-rate-khz`, `predicted-work-rate-khz`, `temperature-celsius`, `thermal-max-freq-khz`, `thermal-max-online-cores`, `thermal-emergency`, `last-decision`, `last-error`, `tick-count`, `updated-at-unix-ms` |
| `cpu-scheduler-config-get` | – | every `[Scheduler]` key plus `available-frequencies-khz`, `available-governors`, `device-min-freq-khz`, `device-max-freq-khz`, `transition-latency-ns`, `present-cpus`, `sweet-spot-freq-khz`, `can-change-governor`, `can-set-speed`, `can-hotplug`, `op-points` |
| `cpu-scheduler-config-set` | any `[Scheduler]` key in kebab case, for example `min-freq-khz` | `ok`, and `error` when `ok` is `0` |
| `cpu-thermal-config-get` | – | every `[Thermal]` key plus `thermal-zone-types`, `thermal-policies`, `can-write-trip-temperatures`, `critical-trip-celsius` |
| `cpu-thermal-config-set` | any `[Thermal]` key in kebab case, for example `thermal-curve` | `ok`, and `error` when `ok` is `0` |
| `cpu-scheduler-enable-set` | `state` | `ok`, and `error` when `ok` is `0` |

The scheduler commands validate and apply before they answer, so `ok` and `error` describe what
really happened; the baseline commands keep their deferred behaviour. A successful `set` also
rewrites `/etc/pcat-manager-cpu.conf`.

## ubus methods and the LuCI ACL

| Method | Maps to |
|---|---|
| `pcat cpu_scheduler_status_get` | `cpu-scheduler-status-get` |
| `pcat cpu_scheduler_config_get` | `cpu-scheduler-config-get` |
| `pcat cpu_scheduler_config_set` | `cpu-scheduler-config-set` |
| `pcat cpu_thermal_config_get` | `cpu-thermal-config-get` |
| `pcat cpu_thermal_config_set` | `cpu-thermal-config-set` |
| `pcat cpu_scheduler_enable_set` | `cpu-scheduler-enable-set` |

The ACL of `luci-app-photonicat-manager` lives in that package, not in this repository. To expose
the new methods to LuCI, add the read methods to its `read.ubus.pcat` list and the setters to
`write.ubus.pcat`:

```json
{
	"luci-app-photonicat-manager": {
		"read": {
			"ubus": {
				"pcat": [
					"cpu_scheduler_status_get",
					"cpu_scheduler_config_get",
					"cpu_thermal_config_get"
				]
			}
		},
		"write": {
			"ubus": {
				"pcat": [
					"cpu_scheduler_config_set",
					"cpu_thermal_config_set",
					"cpu_scheduler_enable_set"
				]
			}
		}
	}
}
```

## Restore and failsafe

The scheduler snapshots the governor, the frequency limits, the online cores and the passive trips
before it changes anything and writes them to `/tmp/pcat-cpu-scheduler-state.json`. It restores
them when it is disabled, when the daemon stops and when the daemon starts again after a crash.

`/usr/libexec/pcat-cpu-restore` does the same from the outside:

- the init script starts it in `--watchdog` mode, which restores the state when the heartbeat file
  `/tmp/pcat-cpu-scheduler.heartbeat` is missing or older than 15 seconds;
- `stop()` kills the watchdog and runs the script once before it stops the daemon;
- running it by hand restores the state of a daemon that was killed with `SIGKILL`.

## Risks

With `KernelThermal=Raise` the daemon owns the throttling. If it dies, the watchdog restores the
kernel trips; if the watchdog is not installed, only the critical trip at 95 °C is left. Keep the
watchdog installed whenever the scheduler is enabled, and prefer `KernelThermal=Keep` while you
are still testing a new curve.

## Verified on the device

The scheduler was verified on a Photonicat v1 with a throwaway host that drives
`CpuSchedulerService` against the real sysfs, procfs and thermal sources; it never touches the PMU,
the control socket or rpcd. All 34 checks passed:

- the capabilities read 1416000 kHz as the knee and the supply voltages of every operating point;
- enabling switched `scaling_governor` to `userspace`, raised both passive trips to 90 °C, left the
  critical trip at 95 °C and wrote the restore point;
- an idle system stepped down from four cores to two while CPU0 stayed online;
- four busy loops raised the frequency to 1992000 kHz with all cores online, and the frequency and
  core count came back down after the load stopped;
- a thermal curve capped the frequency, and the emergency threshold restored the kernel trips,
  dropped to the lowest frequency and left only CPU0 online; the trips were raised again after the
  temperature fell;
- disabling restored the governor, both limits, all cores and all three trips and removed the
  restore point;
- after `SIGKILL` the watchdog restored the same state once the heartbeat was 17 seconds old.

Four cores at 1992000 kHz pushed the CPU zone to about 70 °C within seconds, which is above the
original passive trip of the kernel; with `KernelThermal=Raise` the curve of the daemon is the only
thing that limits the frequency in that range.

Not verified: the package installation of the new files. The daemon, the rpcd plugin, the init
script, `/etc/pcat-manager-cpu.conf` and `/usr/libexec/pcat-cpu-restore` were installed by hand
and the device was rebooted; `opkg` still reports the previous version.

The daemon integration was verified afterwards on the running daemon: `cpu_scheduler_config_get`
answers, `cpu_scheduler_enable_set` with `{"state":1}` switched the governor to `userspace`, raised
both passive trips and wrote the restore point, `cpu_scheduler_status_get` reported the sweet spot
of 1416000 kHz, and disabling restored the governor, the limits, the cores and all three trips.
