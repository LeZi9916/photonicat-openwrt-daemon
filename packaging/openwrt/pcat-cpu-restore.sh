#!/bin/sh
# Restore the CPU state the daemon changed, or watch its heartbeat and restore it on a timeout.
#
# The daemon writes a KEY=value restore point before it takes the CPU frequency domain over and
# removes it again when it restores the state itself. This script does the same from the outside:
# the init script starts it in watchdog mode, and it puts the kernel back when the daemon died
# without cleaning up.
#
# Usage: pcat-cpu-restore [--watchdog [timeout-seconds]]

STATE=${PCAT_CPU_STATE:-/tmp/pcat-cpu-scheduler-state.json}
HEARTBEAT=${PCAT_CPU_HEARTBEAT:-/tmp/pcat-cpu-scheduler.heartbeat}
POLICY=${PCAT_CPU_POLICY:-/sys/devices/system/cpu/cpufreq/policy0}
CPUROOT=${PCAT_CPU_ROOT:-/sys/devices/system/cpu}
THERMAL=${PCAT_CPU_THERMAL:-/sys/class/thermal}
INTERVAL=5

log() {
	echo "[pcat-cpu-restore] $*" >&2
}

find_zone() {
	for candidate in "$THERMAL"/thermal_zone*; do
		[ -r "$candidate/type" ] || continue
		if [ "$(cat "$candidate/type" 2>/dev/null)" = "$1" ]; then
			echo "$candidate"
			return 0
		fi
	done

	return 1
}

restore() {
	[ -f "$STATE" ] || return 0

	governor=$(sed -n 's/^GOVERNOR=//p' "$STATE" 2>/dev/null)
	minimum=$(sed -n 's/^MIN_FREQ_KHZ=//p' "$STATE" 2>/dev/null)
	maximum=$(sed -n 's/^MAX_FREQ_KHZ=//p' "$STATE" 2>/dev/null)
	online=$(sed -n 's/^ONLINE_CPUS=//p' "$STATE" 2>/dev/null)

	sed -n 's/^TRIP=//p' "$STATE" 2>/dev/null | while read -r zone index celsius; do
		[ -n "$zone" ] || continue
		directory=$(find_zone "$zone") || continue
		type=$(cat "$directory/trip_point_${index}_type" 2>/dev/null)

		# The critical trip is the last line of defence and is never written.
		[ "$type" = "critical" ] && continue

		echo $((celsius * 1000)) > "$directory/trip_point_${index}_temp" 2>/dev/null
	done

	if [ -n "$governor" ]; then
		echo "$governor" > "$POLICY/scaling_governor" 2>/dev/null
	fi

	if [ -n "$minimum" ]; then
		echo "$minimum" > "$POLICY/scaling_min_freq" 2>/dev/null
	fi

	if [ -n "$maximum" ]; then
		echo "$maximum" > "$POLICY/scaling_max_freq" 2>/dev/null
	fi

	for directory in "$CPUROOT"/cpu[0-9]*; do
		[ -w "$directory/online" ] || continue
		index=${directory##*/cpu}
		want=0

		for entry in $online; do
			[ "$entry" = "$index" ] && want=1
		done

		echo "$want" > "$directory/online" 2>/dev/null
	done

	rm -f "$STATE" "$HEARTBEAT"
	log "restored the CPU state from $STATE"
}

watchdog() {
	timeout=${1:-15}

	while true; do
		sleep "$INTERVAL"
		[ -f "$STATE" ] || continue

		if [ ! -f "$HEARTBEAT" ]; then
			log "the daemon heartbeat is missing; restoring the CPU state"
			restore
			exit 0
		fi

		stamp=$(cat "$HEARTBEAT" 2>/dev/null)

		case "$stamp" in
			''|*[!0-9]*) stamp=0 ;;
		esac

		now=$(date +%s)
		age=$((now - stamp / 1000))

		if [ "$age" -gt "$timeout" ]; then
			log "the daemon heartbeat is $age seconds old; restoring the CPU state"
			restore
			exit 0
		fi
	done
}

case "$1" in
	--watchdog)
		watchdog "$2"
		;;
	*)
		restore
		;;
esac
