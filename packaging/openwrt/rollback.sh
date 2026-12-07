#!/bin/sh
# Restore the baseline pcat-manager-v1 installation from a deploy backup.
#
# Usage: rollback.sh [backup-directory]
#
# Without an argument the most recent directory below /root/pcat-rollback is used.

BACKUP=${1:-}
if [ -z "$BACKUP" ]; then
	BACKUP=$(ls -dt /root/pcat-rollback/*/ 2>/dev/null | head -1)
fi

[ -n "$BACKUP" ] || { echo "[rollback] no backup directory found"; exit 1; }

BASELINE_IPK=$(ls "$BACKUP"/pcat-manager-v1_*.ipk 2>/dev/null | head -1)

log() {
	echo "[rollback] $*"
}

log "stopping the running daemon without the PMU reboot handshake"
killall -USR1 pcat-manager 2>/dev/null
sleep 1
killall -TERM pcat-manager 2>/dev/null
sleep 2
killall -KILL pcat-manager 2>/dev/null

log "removing photonicat-manager"
opkg remove photonicat-manager >/dev/null 2>&1

if [ -n "$BASELINE_IPK" ] && opkg install "$BASELINE_IPK"; then
	log "reinstalled $BASELINE_IPK"
else
	log "opkg install failed, restoring the files from $BACKUP"
	cp -a "$BACKUP/pcat-manager.bin" /usr/bin/pcat-manager
	cp -a "$BACKUP/pcat-manager.init" /etc/init.d/pcat-manager
	chmod 755 /usr/bin/pcat-manager /etc/init.d/pcat-manager
	/etc/init.d/pcat-manager enable
	/etc/init.d/pcat-manager start
fi

if [ -f "$BACKUP/pcat-manager.conf" ]; then
	cp -a "$BACKUP/pcat-manager.conf" /etc/pcat-manager.conf
fi

if [ -f "$BACKUP/pcat-manager-userdata.conf" ]; then
	cp -a "$BACKUP/pcat-manager-userdata.conf" /etc/pcat-manager-userdata.conf
fi

/etc/init.d/rpcd restart >/dev/null 2>&1
sleep 3

if pidof pcat-manager >/dev/null 2>&1; then
	log "the baseline daemon is running"
	exit 0
fi

log "WARNING: the baseline daemon is not running"
exit 1
