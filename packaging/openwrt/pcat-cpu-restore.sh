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

restore_point_id() {
	# Include the inode so an atomic replacement of the same contents resets the timer.
	[ -f "$STATE" ] && ls -din -- "$STATE" 2>/dev/null || :
}

read_heartbeat() {
	[ -f "$HEARTBEAT" ] && cat "$HEARTBEAT" 2>/dev/null || :
}

restore_inputs_match() {
	[ "$(restore_point_id)" = "$1" ] &&
		[ "$(cat "$STATE" 2>/dev/null)" = "$3" ] &&
		[ "$(read_heartbeat)" = "$2" ]
}

restore_value() {
	[ "$(cat "$1" 2>/dev/null)" = "$2" ] && return 0
	if ! (printf '%s\n' "$2" > "$1") 2>/dev/null; then
		log "could not restore $1"
		return 1
	fi
}

restore_trips() {
	local failed=0
	local zone index celsius directory type

	while read -r zone index celsius; do
		[ -n "$zone" ] || continue
		directory=$(find_zone "$zone") || { failed=1; continue; }
		case "$index" in
			''|*[!0-9]*) failed=1; continue ;;
		esac
		case "${celsius#-}" in
			''|*[!0-9]*) failed=1; continue ;;
		esac
		type=$(cat "$directory/trip_point_${index}_type" 2>/dev/null) || { failed=1; continue; }

		# The critical trip is the last line of defence and is never written.
		[ "$type" = "critical" ] && continue

		restore_value "$directory/trip_point_${index}_temp" "$((celsius * 1000))" || failed=1
	done <<-EOF
	$1
	EOF

	return "$failed"
}

restore_cpus() {
	local failed=0
	local online=$1
	local directory index entry

	case "$online" in
		*[!0-9\ ]*) return 1 ;;
		*[0-9]*) ;;
		*) return 1 ;;
	esac

	# A truncated or invalid list must never cause the script to offline the CPUs.
	for entry in $online; do
		[ -d "$CPUROOT/cpu$entry" ] || return 1
	done

	for entry in $online; do
		directory=$CPUROOT/cpu$entry
		[ -e "$directory/online" ] || continue
		restore_value "$directory/online" 1 || failed=1
	done

	# Keep the currently online CPUs if any requested CPU could not be brought online.
	[ "$failed" -eq 0 ] || return 1

	for directory in "$CPUROOT"/cpu[0-9]*; do
		[ -e "$directory/online" ] || continue
		index=${directory##*/cpu}
		case " $online " in
			*" $index "*) continue ;;
		esac
		restore_value "$directory/online" 0 || failed=1
	done

	return "$failed"
}

restore() {
	local failed=0
	local snapshot governor minimum maximum online trips current_maximum

	[ -n "$1" ] || return 0
	snapshot=$(cat "$STATE" 2>/dev/null) || return 1
	governor=$(printf '%s\n' "$snapshot" | sed -n 's/^GOVERNOR=//p')
	minimum=$(printf '%s\n' "$snapshot" | sed -n 's/^MIN_FREQ_KHZ=//p')
	maximum=$(printf '%s\n' "$snapshot" | sed -n 's/^MAX_FREQ_KHZ=//p')
	online=$(printf '%s\n' "$snapshot" | sed -n 's/^ONLINE_CPUS=//p')
	trips=$(printf '%s\n' "$snapshot" | sed -n 's/^TRIP=//p')

	# A daemon may have refreshed its heartbeat or replaced or removed the point during polling.
	restore_inputs_match "$1" "$2" "$snapshot" || return 1
	[ -z "$3" ] || log "$3; restoring the CPU state"

	restore_trips "$trips" || failed=1
	if [ -n "$governor" ]; then
		restore_value "$POLICY/scaling_governor" "$governor" || failed=1
	fi

	current_maximum=$(cat "$POLICY/scaling_max_freq" 2>/dev/null)
	if [ -n "$maximum" ] && [ "$minimum" -gt "$current_maximum" ] 2>/dev/null; then
		restore_value "$POLICY/scaling_max_freq" "$maximum" || failed=1
		maximum=
	fi
	if [ -n "$minimum" ]; then
		restore_value "$POLICY/scaling_min_freq" "$minimum" || failed=1
	fi
	if [ -n "$maximum" ]; then
		restore_value "$POLICY/scaling_max_freq" "$maximum" || failed=1
	fi

	restore_cpus "$online" || failed=1
	if [ "$failed" -ne 0 ]; then
		log "CPU state restoration is incomplete; keeping $STATE"
		return 1
	fi

	restore_inputs_match "$1" "$2" "$snapshot" || return 1
	rm -f "$STATE" "$HEARTBEAT" || return 1
	log "restored the CPU state from $STATE"
}

watchdog() {
	local timeout=${1:-15}
	local observed_state= observed_for=0
	local state_id stamp now age reason

	while true; do
		sleep "$INTERVAL"
		state_id=$(restore_point_id)
		if [ -z "$state_id" ]; then
			observed_state=
			continue
		fi

		# Count elapsed polling intervals from the first observation of this restore point.
		if [ "$observed_state" = "$state_id" ]; then
			observed_for=$((observed_for + INTERVAL))
		else
			observed_state=$state_id
			observed_for=0
		fi

		stamp=$(read_heartbeat)
		# The daemon writes a positive Unix timestamp in milliseconds with at most 15 digits.
		case "$stamp" in
			''|0*|*[!0-9]*|????????????????*)
				age=$observed_for
				reason="the daemon heartbeat is missing or invalid and the restore point was observed $age seconds ago"
				;;
			*)
				now=$(date +%s)
				age=$((now - stamp / 1000))
				reason="the daemon heartbeat is $age seconds old"
				;;
		esac

		if [ "$age" -gt "$timeout" ] && restore "$state_id" "$stamp" "$reason"; then
			return 0
		fi
	done
}

case "$1" in
	--watchdog)
		watchdog "$2"
		;;
	*)
		restore "$(restore_point_id)" "$(read_heartbeat)"
		;;
esac
