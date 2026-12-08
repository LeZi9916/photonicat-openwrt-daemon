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

Every `SampleIntervalMs` the scheduler checks the active governor and restore point, reads the online
CPU mask and derives the workload from `/proc/stat`. The sum of each online CPU's busy fraction
multiplied by the observed frequency gives the measured work rate. Double exponential smoothing
projects demand `PredictionHorizonMs` ahead. If any core is at least 95% busy and more tasks are
runnable than cores are online, the scheduler also accounts for the queued work. It evaluates
thermal limits every `ThermalIntervalMs`.

Frequency decisions use the allowed operating points at the current online core count. Raising the
frequency can respond to a single load sample. Lowering it requires a sufficient lower frequency
for `DownHoldMs`. Effective frequency and core-count bounds are applied independently, so frequency
drift alone can never bypass the core hold or cooldown.

- **Online.** When the measured work rate exceeds the current core count's capacity at the
  highest allowed frequency, or a core is saturated with work queued, wait for `CoreUpHoldMs` of
  continuous evidence. Then choose the cheapest eligible step that adds cores and serves demand
  from the efficiency ladder.
- **Offline.** Remove one core after `CoreDownHoldMs` of continuous demand below
  `0.8 × TargetUtilization` of the remaining cores' capacity at the efficiency knee. Both the
  measured and predicted work rates must fit. If the current frequency is insufficient at the
  lower core count, first raise it and wait until that frequency is observed.
- **Cooldown.** `CoreCooldownMs` starts on a confirmed online-mask change. Topology changes reset
  the load baseline and predictor. Unusable observations reset pending windows. Normal core
  changes share the same cooldown. Explicit core-count bounds and the thermal core ceiling apply
  immediately, including when load counters are unavailable.

Cores come online from the lowest index up and go offline from the highest index down. CPU0 stays
online unless `AllowCpu0Offline=1`. The scheduler publishes an immutable status snapshot every
iteration and refreshes the heartbeat about once per second.

See the [field observations and acceptance plan](cpu-hotplug-optimization.md) for the measured
baseline and the remaining device checks.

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
| `DownHoldMs` | `2000` | time a lower frequency must stay sufficient |
| `CoreUpHoldMs` | `500` | time measured demand must require more cores before a normal core-up |
| `CoreDownHoldMs` | `15000` | time the remaining cores must have enough spare capacity before a normal core-down |
| `CoreCooldownMs` | `3000` | minimum time since the last confirmed online-mask change before a normal core change |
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

The scheduler saves the governor, frequency limits, online cores and writable noncritical trips
before takeover, and publishes the first heartbeat before the restore point appears. Both files
are replaced atomically. It confirms the `userspace` governor and initial frequency write before
raising kernel thermal thresholds. It restores the saved state on disable or startup after a crash.

The scheduler stops normal control and reports `control-lost` if the governor changes, the restore
point disappears, the heartbeat cannot be refreshed for five seconds, or three consecutive speed
writes fail. It preserves a governor already selected outside the daemon. Failed recovery leaves
its restore point available for retry. Missing
temperature readings pause load-based decisions, retain previously measured thermal limits and
return thermal throttling to the kernel while readings recover.

`/usr/libexec/pcat-cpu-restore` participates in recovery:

- The init script starts `--watchdog` mode. A stale heartbeat is subject to the 15-second timeout.
  A missing or invalid heartbeat is given the same timeout from first observation of the restore
  point. The watcher rechecks the input files before applying settings and before cleanup.
- The init script stops the watchdog and gives the daemon the first opportunity to restore its
  state. It runs manual recovery after confirming the daemon has stopped.
- Running the script by hand also restores the state after an unclean shutdown.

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

On 2026-12-08, the packaged device was observed using `schedutil` with recent `scaling_setspeed`
errors, frequent online-mask changes and a mismatch between reported and actual passive trips.
See the [field observations and verification plan](cpu-hotplug-optimization.md) for the sampling
counts and the conditions for a healthy `userspace` comparison.

## Verified with the 0.2.0 package

Package 0.2.0 shipped this policy to the device. After the upgrade the daemon holds `userspace`,
`scaling_setspeed` is writable and the status carries no error:

- 151 s of idle sampling at 100 ms showed no online-mask change, against 36 changes in 93 s of the
  0.1.0 baseline;
- four busy loops for four seconds raised the mask from two to four cores in one decision and then
  let it fall one core at a time, about 15 s apart, which is the core-down hold plus the cooldown;
- the frequency followed the load in the same run and returned to 408 MHz after it stopped.
