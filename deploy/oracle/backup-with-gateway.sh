#!/bin/sh
# Keep the previous active state, including on backup failure or interruption.
set -eu
restart_gateway=0
cleanup() {
    result=$?
    trap - EXIT HUP INT TERM
    if [ "$restart_gateway" -eq 1 ]; then
        if ! /usr/bin/systemctl start trobot-whatsapp.service; then
            echo 'T.Robot backup: gateway restart failed.' >&2
            result=1
        fi
    fi
    exit "$result"
}
trap cleanup EXIT
trap 'exit 1' HUP INT TERM
if /usr/bin/systemctl is-active --quiet trobot-whatsapp.service; then
    restart_gateway=1
    /usr/bin/systemctl stop trobot-whatsapp.service
fi
/usr/bin/python3 /opt/trobot/ops/backup.py
# needrestart no longer restarts T.Robot: load replaced system libraries here, at a quiet hour.
web_pid=$(/usr/bin/systemctl show trobot.service -p MainPID --value)
if [ "${web_pid:-0}" -gt 0 ] && /usr/bin/grep -Eq ' /(usr/)?lib/.*\(deleted\)$' "/proc/$web_pid/maps"; then
    /usr/bin/systemctl try-restart trobot.service || echo 'T.Robot backup: website restart failed.' >&2
fi
