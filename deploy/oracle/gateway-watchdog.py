#!/usr/bin/python3
"""Keep the approved WhatsApp connection alive; never pair, send or alter application data."""
import importlib.util
import json
import pathlib
import subprocess
import time

ROOT = pathlib.Path(__file__).resolve().parent
SPEC = importlib.util.spec_from_file_location('gateway_resume', ROOT / 'resume-gateway.py')
resume = importlib.util.module_from_spec(SPEC)
SPEC.loader.exec_module(resume)

STATE = pathlib.Path('/run/trobot-whatsapp-watchdog/state.json')
GATEWAY = 'trobot-whatsapp.service'
RESUME = 'trobot-whatsapp-resume.service'
BACKUP = 'trobot-backup.service'
DEGRADED = 'gruppi_non_disponibili'
FIRST_DELAY, MAXIMUM_DELAY = 120, 1800
# Faults that are normal for a short time: act only when the same one persists.
GRACE = {'gateway_non_risponde': 90, 'connessione_in_corso': 900}
ALERT_AFTER = 600


def systemctl(*args, check=True):
    return subprocess.run(['/usr/bin/systemctl', *args], check=check, capture_output=True, text=True, timeout=30)


def unit_state(unit):
    return systemctl('show', unit, '-p', 'ActiveState', '--value').stdout.strip()


def load():
    try:
        value = json.loads(STATE.read_text())
        return value if isinstance(value, dict) else {}
    except (OSError, ValueError):
        return {}


def store(value):
    pending = STATE.with_suffix('.tmp')
    pending.write_text(json.dumps(value))
    pending.replace(STATE)


def inspect(wanted, secret):
    """Return (fault, action). (None, None) is healthy; a fault without action only waits."""
    if unit_state(GATEWAY) != 'active':
        return 'servizio_fermo', start_gateway
    try:
        health = resume.request(secret, '/health')
    except Exception:
        return 'gateway_non_risponde', restart_gateway
    status = health.get('status')
    if status == 'connected':
        active = set(health.get('activeGroupIds') or [])
        if wanted <= active:
            return None, None
        unavailable = set(health.get('unavailableGroupIds') or [])
        if wanted <= active | unavailable:
            return DEGRADED, lambda: activate_groups(wanted, secret, wanted - active)
        return 'gruppi_non_attivi', lambda: activate_groups(wanted, secret)
    if status == 'connecting':
        return 'connessione_in_corso', restart_gateway
    if health.get('reconnecting') is True:
        return 'riconnessione_in_corso', None
    # The recovery disconnects after a refused session, which clears the gateway error code.
    if (status == 'qr' or health.get('errorCode') in resume.MANUAL_ERRORS
            or systemctl('show', RESUME, '-p', 'ExecMainStatus', '--value').stdout.strip() == str(resume.MANUAL_SETUP)):
        return 'serve_collegamento_manuale', None
    return 'non_connesso', lambda: reconnect(secret)


def activate_groups(wanted, secret, missing=None):
    # Every PUT discards commands in progress: do it only if a missing group is really back.
    if missing is not None:
        available = {group.get('id') for group in resume.request(secret, '/groups').get('groups') or []}
        if not missing & available:
            return
    if {row[2] for row in resume.binding()} == wanted:
        resume.request(secret, '/groups', {'groupIds': sorted(wanted)})


def start_gateway():
    # Failed units and exhausted start limits would otherwise refuse the start. Recovery follows via Wants=.
    systemctl('reset-failed', GATEWAY, RESUME, check=False)
    systemctl('start', '--no-block', GATEWAY)


def restart_gateway():
    systemctl('reset-failed', GATEWAY, RESUME, check=False)
    systemctl('restart', '--no-block', GATEWAY)


def reconnect(secret):
    # Recovery requires a clean disconnected gateway without previously active groups.
    resume.request(secret, '/disconnect', {})
    systemctl('reset-failed', RESUME, check=False)
    systemctl('start', '--no-block', RESUME)


def busy():
    return (unit_state(BACKUP) in ('active', 'activating', 'deactivating')
            or unit_state(GATEWAY) in ('activating', 'deactivating', 'reloading')
            or unit_state(RESUME) in ('activating', 'deactivating'))


def watch(now):
    if busy():
        return
    rows = resume.binding()
    if not rows or not resume.registered():
        # Nothing approved to restore: pairing and activation stay explicit user actions.
        store({})
        return
    state = load()
    fault, action = inspect({row[2] for row in rows}, resume.token())
    if fault is None:
        if state.get('since') is not None:
            print(f"T.Robot watchdog: ripristinato dopo {max(0, int(now - state['since'])) // 60} minuti.")
        store({})
        return
    # A real outage must not inherit the long delays and the alert of a single missing group.
    if state.get('since') is None or (state.get('fault') == DEGRADED and fault != DEGRADED):
        state = {'since': now, 'attempts': 0, 'next': now}
    if state.get('fault') != fault:
        print(f'T.Robot watchdog: rilevato {fault}.')
        state.update(fault=fault, fault_since=now)
    if now - state['since'] >= ALERT_AFTER and not state.get('alerted'):
        # <3> is the journal error priority, so an external notifier can select it.
        print('<3>T.Robot watchdog: ATTENZIONE, bot non pienamente operativo da oltre 10 minuti.')
        state['alerted'] = True
    waiting = now - state['fault_since'] < GRACE.get(fault, 0)
    if action is None or waiting or now < state['next']:
        store(state)
        return
    state['attempts'] += 1
    # Slightly early, so the two-minute timer does not skip a whole cycle.
    state['next'] = now + min(FIRST_DELAY * 2 ** min(state['attempts'] - 1, 10), MAXIMUM_DELAY) - 15
    # Saved before acting: a failing action must not bypass the backoff.
    store(state)
    if busy():
        return
    print(f"T.Robot watchdog: tentativo {state['attempts']} per {fault}.")
    action()


def main():
    try:
        watch(time.time())
        return 0
    except Exception:
        # Fixed text only: exceptions may contain identifiers or configuration.
        print('<3>T.Robot watchdog: controllo non riuscito.')
        return 1


if __name__ == '__main__':
    raise SystemExit(main())
