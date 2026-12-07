#!/bin/sh
# Verify that the installed photonicat-manager answers on ubus and keeps the PMU link alive.
#
# Usage: verify.sh

fail() {
	echo "[verify] FAILED: $*"
	exit 1
}

try=0
while [ "$try" -lt 15 ]; do
	if pidof pcat-manager >/dev/null 2>&1 &&
		ubus -t 5 call pcat pmu_status 2>/dev/null | grep -q battery-voltage; then
		break
	fi
	try=$((try + 1))
	sleep 2
done

[ "$try" -lt 15 ] || fail "ubus call pcat pmu_status did not answer"

ubus -t 5 call pcat pmu_fw_version_get 2>/dev/null | grep -q version ||
	fail "ubus call pcat pmu_fw_version_get did not answer"

# The CPU scheduler must answer and must be off: this check never enables it.
ubus -t 5 call pcat cpu_scheduler_status_get 2>/dev/null | grep -q '"enabled"' ||
	fail "ubus call pcat cpu_scheduler_status_get did not answer"

[ "$(cat /sys/devices/system/cpu/cpufreq/policy0/scaling_governor 2>/dev/null)" != "userspace" ] ||
	fail "the CPU scheduler took the frequency domain over"

[ ! -f /tmp/pcat-cpu-scheduler-state.json ] ||
	fail "a scheduler restore point is left behind"

[ -c /dev/ttyS4 ] || fail "/dev/ttyS4 is missing"
grep -q capacity /dev/fake_battery 2>/dev/null || fail "/dev/fake_battery was not updated"
[ -d /run/state/namespaces/Battery ] || fail "the battery mirrors are missing"

sleep 5
pidof pcat-manager >/dev/null 2>&1 || fail "the daemon exited after the checks"

echo "[verify] ok"
