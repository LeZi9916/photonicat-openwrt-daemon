#!/bin/sh
# Run from the repository root with sh tests/packaging/pcat-cpu-restore-test.sh.
set -e

script=packaging/openwrt/pcat-cpu-restore.sh
root=$(mktemp -d)
trap 'rm -rf -- "$root"' EXIT

fail() {
	printf '%s\n' "$scenario: $*" >&2
	exit 1
}

setup() {
	scenario=$1
	PCAT_CPU_STATE=$root/$scenario/state
	PCAT_CPU_HEARTBEAT=$root/$scenario/heartbeat
	PCAT_CPU_POLICY=$root/$scenario/policy
	PCAT_CPU_ROOT=$root/$scenario/cpu
	PCAT_CPU_THERMAL=$root/$scenario/thermal
	zone=$PCAT_CPU_THERMAL/thermal_zone0
	mkdir -p "$PCAT_CPU_POLICY" "$PCAT_CPU_ROOT/cpu0" "$PCAT_CPU_ROOT/cpu1" "$zone"
	printf '%s\n' userspace > "$PCAT_CPU_POLICY/scaling_governor"
	printf '%s\n' 800000 > "$PCAT_CPU_POLICY/scaling_min_freq"
	printf '%s\n' 1000000 > "$PCAT_CPU_POLICY/scaling_max_freq"
	printf '%s\n' 1 > "$PCAT_CPU_ROOT/cpu0/online"
	printf '%s\n' 0 > "$PCAT_CPU_ROOT/cpu1/online"
	printf '%s\n' cpu > "$zone/type"
	printf '%s\n' passive > "$zone/trip_point_0_type"
	printf '%s\n' 90000 > "$zone/trip_point_0_temp"
	printf '%s\n' critical > "$zone/trip_point_1_type"
	printf '%s\n' 95000 > "$zone/trip_point_1_temp"
	printf '%s\n' GOVERNOR=ondemand MIN_FREQ_KHZ=1200000 MAX_FREQ_KHZ=1800000 \
		'ONLINE_CPUS=0 1 ' 'TRIP=cpu 0 70' 'TRIP=cpu 1 75' > "$PCAT_CPU_STATE"
}

assert_pending() {
	[ -f "$PCAT_CPU_STATE" ] || fail 'restore point was removed before a valid timeout'
	[ "$(command cat "$PCAT_CPU_POLICY/scaling_governor")" = userspace ] || fail 'governor was restored too soon'
	[ "$(command cat "$zone/trip_point_0_temp")" = 90000 ] || fail 'thermal trip was restored too soon'
}

assert_restored() {
	[ ! -e "$PCAT_CPU_STATE" ] && [ ! -e "$PCAT_CPU_HEARTBEAT" ] || fail 'restore files remain'
	[ "$(command cat "$PCAT_CPU_POLICY/scaling_governor")" = ondemand ] || fail 'governor was not restored'
	[ "$(command cat "$PCAT_CPU_POLICY/scaling_min_freq")" = 1200000 ] || fail 'lower frequency limit was not restored'
	[ "$(command cat "$PCAT_CPU_POLICY/scaling_max_freq")" = 1800000 ] || fail 'upper frequency limit was not restored'
	[ "$(command cat "$PCAT_CPU_ROOT/cpu1/online")" = 1 ] || fail 'CPU1 stayed offline'
	[ "$(command cat "$zone/trip_point_0_temp")" = 70000 ] || fail 'passive thermal trip was not restored'
	[ "$(command cat "$zone/trip_point_1_temp")" = 95000 ] || fail 'critical thermal trip was changed'
}

run_watchdog() (
	# Replace wall time and polling with deterministic steps. Source the public entry point so
	# function overrides also work on BusyBox installations that prefer their own applets.
	poll=0
	due=$1
	sleep() {
		poll=$((poll + 1))
		[ "$poll" -le "$due" ] || fail 'watchdog missed the expected timeout'
		assert_pending
		case "$scenario:$poll" in
			state-replaced:3)
				command cat "$PCAT_CPU_STATE" > "$PCAT_CPU_STATE.new"
				mv -f "$PCAT_CPU_STATE.new" "$PCAT_CPU_STATE"
				;;
			stale-refreshed:2|missing-refreshed:5)
				[ "$(command cat "$PCAT_CPU_HEARTBEAT")" = 1700000000000 ] || fail 'new heartbeat was removed'
				printf '%s\n' 1699999970000 > "$PCAT_CPU_HEARTBEAT"
				;;
		esac
	}
	date() {
		printf '%s\n' 1700000000
	}
	cat() {
		# Install a newer heartbeat while the watchdog reads the point to be restored.
		if [ "$1" = "$PCAT_CPU_STATE" ]; then
			case "$scenario:$poll" in
				stale-point-replaced:1)
					command cat "$PCAT_CPU_STATE" > "$PCAT_CPU_STATE.new"
					mv -f "$PCAT_CPU_STATE.new" "$PCAT_CPU_STATE"
					;;
				stale-refreshed:1|missing-refreshed:4)
					printf '%s\n' 1700000000000 > "$PCAT_CPU_HEARTBEAT.new"
					mv -f "$PCAT_CPU_HEARTBEAT.new" "$PCAT_CPU_HEARTBEAT"
					;;
			esac
		fi
		command cat "$@"
	}

	set -- --watchdog 10
	. "$script" || fail 'watchdog returned an error'
	[ "$poll" -eq "$due" ] || fail "watchdog restored on poll $poll instead of $due"
	assert_restored
)

setup missing
run_watchdog 4
setup invalid
printf '%s\n' 999999999999999999999999999999 > "$PCAT_CPU_HEARTBEAT"
run_watchdog 4
setup state-replaced
run_watchdog 6
setup stale
printf '%s\n' 1699999970000 > "$PCAT_CPU_HEARTBEAT"
run_watchdog 1
setup stale-point-replaced
printf '%s\n' 1699999970000 > "$PCAT_CPU_HEARTBEAT"
run_watchdog 2
setup stale-refreshed
printf '%s\n' 1699999970000 > "$PCAT_CPU_HEARTBEAT"
run_watchdog 2
setup missing-refreshed
run_watchdog 5

setup incomplete-restore
rm "$PCAT_CPU_POLICY/scaling_max_freq"
mkdir "$PCAT_CPU_POLICY/scaling_max_freq"
(set --; . "$script") && fail 'manual restore reported success after a failed write'
[ -f "$PCAT_CPU_STATE" ] || fail 'restore point was discarded after a failed write'
rmdir "$PCAT_CPU_POLICY/scaling_max_freq"
printf '%s\n' 1000000 > "$PCAT_CPU_POLICY/scaling_max_freq"
(set --; . "$script")
assert_restored

setup corrupt-cpu-list
sed 's/^ONLINE_CPUS=.*/ONLINE_CPUS=/' "$PCAT_CPU_STATE" > "$PCAT_CPU_STATE.new"
mv -f "$PCAT_CPU_STATE.new" "$PCAT_CPU_STATE"
(set --; . "$script") && fail 'manual restore accepted a corrupt CPU list'
[ "$(command cat "$PCAT_CPU_ROOT/cpu0/online")" = 1 ] || fail 'CPU0 was put offline'
[ -f "$PCAT_CPU_STATE" ] || fail 'unusable restore point was discarded'

setup core-replacement
sed 's/^ONLINE_CPUS=.*/ONLINE_CPUS=1/' "$PCAT_CPU_STATE" > "$PCAT_CPU_STATE.new"
mv -f "$PCAT_CPU_STATE.new" "$PCAT_CPU_STATE"
rm "$PCAT_CPU_ROOT/cpu1/online"
mkdir "$PCAT_CPU_ROOT/cpu1/online"
(set --; . "$script") && fail 'manual restore reported success after an online write failed'
[ "$(command cat "$PCAT_CPU_ROOT/cpu0/online")" = 1 ] || fail 'CPU0 was offlined when CPU1 failed'
[ -f "$PCAT_CPU_STATE" ] || fail 'restore point was discarded after an online write failed'
rmdir "$PCAT_CPU_ROOT/cpu1/online"
printf '%s\n' 0 > "$PCAT_CPU_ROOT/cpu1/online"
(
	cat() {
		if [ "$1" = "$PCAT_CPU_ROOT/cpu0/online" ]; then
			command cat "$PCAT_CPU_ROOT/cpu1/online" > "$root/cpu1-during-cpu0-restore"
		fi
		command cat "$@"
	}
	set --
	. "$script"
)
[ "$(command cat "$root/cpu1-during-cpu0-restore")" = 1 ] || fail 'CPU0 was offlined before CPU1 came online'
[ "$(command cat "$PCAT_CPU_ROOT/cpu0/online")" = 0 ] || fail 'CPU0 stayed online after CPU1 came online'
assert_restored

printf '%s\n' 'CPU restore watchdog tests passed'
