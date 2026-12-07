#!/bin/sh
# Replace pcat-manager-v1 with photonicat-manager on a Photonicat v1 device.
#
# The script takes a full backup, smoke tests the new binaries while the baseline package is
# still installed, and rolls back automatically when any step or the final verification fails.
# A failed smoke test therefore leaves the device on the baseline daemon.
#
# Usage: deploy.sh <package.ipk> <daemon-binary> <rpcd-binary> [baseline-package.ipk]

PKG=$1
DAEMON=$2
RPDC=$3
BASELINE_IPK=${4:-/root/pcat-backup/pcat-manager-v1_1.0.16-18_aarch64_generic.ipk}

SELF_DIR=$(dirname "$0")
STAMP=$(date +%Y%m%d-%H%M%S)
BACKUP=/root/pcat-rollback/$STAMP

log() {
	echo "[deploy] $*"
}

die() {
	log "FAILED: $*"
	log "rolling back to the baseline daemon"
	sh "$SELF_DIR/rollback.sh" "$BACKUP" || log "the rollback reported an error"
	exit 1
}

restore_baseline() {
	killall -USR1 pcat-manager 2>/dev/null
	sleep 1
	killall -TERM pcat-manager 2>/dev/null
	sleep 2
	killall -KILL pcat-manager 2>/dev/null
	/etc/init.d/pcat-manager start 2>/dev/null
}

[ -f "$PKG" ] || { echo "missing package $PKG"; exit 1; }
[ -f "$DAEMON" ] || { echo "missing daemon binary $DAEMON"; exit 1; }
[ -f "$RPDC" ] || { echo "missing rpcd plugin $RPDC"; exit 1; }
[ -f "$BASELINE_IPK" ] || { echo "missing baseline package $BASELINE_IPK"; exit 1; }

if lsmod | grep -q '^photonicat_pm'; then
	echo "the photonicat-pm kernel module is loaded; unload it first"
	exit 1
fi

log "backing up the baseline installation into $BACKUP"
mkdir -p "$BACKUP"
cp -a /usr/bin/pcat-manager "$BACKUP/pcat-manager.bin"
cp -a /etc/init.d/pcat-manager "$BACKUP/pcat-manager.init"
cp -a /etc/pcat-manager.conf "$BACKUP/pcat-manager.conf"
if [ -f /etc/pcat-manager-userdata.conf ]; then
	cp -a /etc/pcat-manager-userdata.conf "$BACKUP/pcat-manager-userdata.conf"
fi
opkg status pcat-manager-v1 > "$BACKUP/pcat-manager-v1.status" 2>&1
cp -a "$BASELINE_IPK" "$BACKUP/$(basename "$BASELINE_IPK")"
sha256sum /usr/bin/pcat-manager > "$BACKUP/pcat-manager.sha256"

log "stopping the baseline daemon without the PMU reboot handshake"
killall -USR1 pcat-manager 2>/dev/null
sleep 1
/etc/init.d/pcat-manager stop 2>/dev/null
sleep 1
if pidof pcat-manager >/dev/null 2>&1; then
	die "the baseline daemon is still running"
fi

log "smoke testing the new binaries"
mkdir -p /tmp/pcat-aot
cp -f "$DAEMON" /tmp/pcat-aot/pcat-manager
cp -f "$RPDC" /tmp/pcat-aot/pcat
chmod 755 /tmp/pcat-aot/pcat-manager /tmp/pcat-aot/pcat

/tmp/pcat-aot/pcat-manager -D
sleep 8

if ! pidof pcat-manager >/dev/null 2>&1; then
	restore_baseline
	die "the new daemon did not start"
fi

if ! echo '{}' | /tmp/pcat-aot/pcat call pmu_status 2>/dev/null | grep -q battery-voltage; then
	restore_baseline
	die "the new daemon did not answer on the control socket"
fi

log "smoke test passed, stopping the test instance"
killall -USR1 pcat-manager 2>/dev/null
sleep 1
killall -TERM pcat-manager 2>/dev/null
sleep 2
killall -KILL pcat-manager 2>/dev/null
sleep 1
if pidof pcat-manager >/dev/null 2>&1; then
	die "the test instance did not stop"
fi

log "removing pcat-manager-v1"
opkg remove pcat-manager-v1 || die "opkg remove pcat-manager-v1 failed"

log "installing $PKG"
opkg install "$PKG" || die "opkg install failed"

/etc/init.d/rpcd restart 2>/dev/null || log "the rpcd restart failed"

log "verifying the installation"
sh "$SELF_DIR/verify.sh" || die "the verification failed"

log "photonicat-manager is installed and verified"
log "rollback: sh $SELF_DIR/rollback.sh $BACKUP"
