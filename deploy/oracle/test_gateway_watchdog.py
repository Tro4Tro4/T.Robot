"""Offline watchdog checks: no WhatsApp connections or real systemd actions."""
import contextlib
import importlib.util
import io
import json
import pathlib
import subprocess
import tempfile
import unittest
from unittest.mock import patch

ROOT = pathlib.Path(__file__).resolve().parent
SPEC = importlib.util.spec_from_file_location('gateway_watchdog', ROOT / 'gateway-watchdog.py')
dog = importlib.util.module_from_spec(SPEC)
SPEC.loader.exec_module(dog)
GROUP, OTHER = '12345@g.us', '99999@g.us'
ROWS = [('connection', 'event', GROUP, 'actor', 3, '2026-12-24')]
SECRET = 'a' * 64


class WatchdogTests(unittest.TestCase):
    def setUp(self):
        self.stack = contextlib.ExitStack()
        self.addCleanup(self.stack.close)
        # In memory: thousands of quick file replacements hit transient antivirus locks on Windows.
        self.saved = '{}'
        self.stack.enter_context(patch.object(dog, 'load', side_effect=lambda: json.loads(self.saved)))
        self.stack.enter_context(patch.object(dog, 'store', side_effect=lambda value: setattr(self, 'saved', json.dumps(value))))
        self.stack.enter_context(patch.object(dog.resume, 'token', return_value=SECRET))
        self.rows = self.stack.enter_context(patch.object(dog.resume, 'binding', return_value=ROWS))
        self.registered = self.stack.enter_context(patch.object(dog.resume, 'registered', return_value=True))
        self.stack.enter_context(patch.object(dog.resume, 'request', side_effect=self.gateway))
        self.stack.enter_context(patch.object(dog.subprocess, 'run', side_effect=self.systemctl))
        self.output = self.stack.enter_context(contextlib.redirect_stdout(io.StringIO()))
        self.units = {dog.GATEWAY: 'active', dog.RESUME: 'inactive', dog.BACKUP: 'inactive'}
        self.health = {'status': 'connected', 'activeGroupIds': [GROUP]}
        self.requests, self.actions = [], []
        self.exit_status, self.available = '0', [GROUP, OTHER]

    def systemctl(self, args, **kwargs):
        if args[1] == 'show':
            return subprocess.CompletedProcess(args, 0, (self.exit_status if 'ExecMainStatus' in args else self.units[args[2]]) + '\n')
        self.actions.append(tuple(args[1:]))
        return subprocess.CompletedProcess(args, 0, '')

    def gateway(self, secret, path, payload=None):
        self.assertEqual(SECRET, secret)
        if self.health is None:
            raise ConnectionRefusedError(SECRET)
        if path == '/groups' and payload is None:
            return {'groups': [{'id': group} for group in self.available]}
        if path != '/health':
            self.requests.append((path, payload))
        return self.health

    def started(self, unit):
        return sum(action[0] in ('start', 'restart') and action[-1] == unit for action in self.actions)

    def test_healthy_connection_is_left_alone(self):
        dog.watch(0)
        self.assertEqual(([], [], ''), (self.actions, self.requests, self.output.getvalue()))

    def test_failed_or_stopped_service_is_started_even_after_the_start_limit(self):
        for state in ('failed', 'inactive'):
            with self.subTest(state=state):
                self.actions.clear()
                dog.store({})
                self.units[dog.GATEWAY] = state
                dog.watch(0)
                self.assertEqual([('reset-failed', dog.GATEWAY, dog.RESUME), ('start', '--no-block', dog.GATEWAY)], self.actions)

    def test_never_interferes_with_backup_transitions_or_running_recovery(self):
        self.health = {'status': 'disconnected'}
        for unit, state in [(dog.BACKUP, 'activating'), (dog.GATEWAY, 'activating'),
                            (dog.GATEWAY, 'deactivating'), (dog.RESUME, 'activating')]:
            with self.subTest(unit=unit, state=state), patch.dict(self.units, {unit: state}):
                dog.watch(0)
                self.assertEqual(([], []), (self.actions, self.requests))

    def test_backup_starting_during_the_check_prevents_the_action(self):
        self.units[dog.GATEWAY] = 'failed'
        with patch.object(dog, 'busy', side_effect=[False, True]):
            dog.watch(0)
        self.assertEqual([], self.actions)

    def test_missing_approval_or_session_never_connects(self):
        self.health = {'status': 'disconnected'}
        self.rows.return_value = []
        dog.watch(0)
        self.rows.return_value = ROWS
        self.registered.return_value = False
        dog.watch(0)
        self.assertEqual(([], []), (self.actions, self.requests))

    def test_disconnected_gateway_is_cleared_and_recovered(self):
        for health in ({'status': 'disconnected'}, {'status': 'error', 'errorCode': 'reconnect_exhausted'}):
            with self.subTest(health=health):
                self.actions.clear(), self.requests.clear(), dog.store({})
                self.health = health
                dog.watch(0)
                self.assertEqual([('/disconnect', {})], self.requests)
                self.assertEqual(1, self.started(dog.RESUME))

    def test_waits_for_own_reconnection_and_for_manual_pairing(self):
        for health in ({'status': 'disconnected', 'reconnecting': True}, {'status': 'qr'},
                       {'status': 'error', 'errorCode': 'session_logged_out'},
                       {'status': 'error', 'errorCode': 'auth_state_unavailable'}):
            with self.subTest(health=health):
                dog.store({})
                self.health = health
                for now in (0, 120, 3600):
                    dog.watch(now)
                self.assertEqual(([], []), (self.actions, self.requests))

    def test_refused_session_is_not_retried_after_the_recovery_cleared_the_error(self):
        self.health, self.exit_status = {'status': 'disconnected', 'errorCode': None}, str(dog.resume.MANUAL_SETUP)
        for now in range(0, 7200, 120):
            dog.watch(now)
        self.assertEqual(([], []), (self.actions, self.requests))
        self.assertIn('serve_collegamento_manuale', self.output.getvalue())
        self.assertEqual(1, self.output.getvalue().count('ATTENZIONE'))

    def test_only_a_stuck_connection_attempt_is_restarted(self):
        self.health = {'status': 'connecting'}
        for now in range(0, 840, 120):
            dog.watch(now)
        self.health = {'status': 'disconnected', 'reconnecting': True}
        dog.watch(840)
        self.health = {'status': 'connecting'}
        for now in range(960, 1860, 120):
            dog.watch(now)
        self.assertEqual([], self.actions)
        dog.watch(1860)
        self.assertEqual(1, self.started(dog.GATEWAY))

    def test_missing_group_is_reactivated_only_when_it_is_back(self):
        self.rows.return_value = [*ROWS, ('c2', 'e2', OTHER, 'actor', 1, '2026-12-24')]
        self.health = {'status': 'connected', 'activeGroupIds': [GROUP], 'unavailableGroupIds': [OTHER]}
        self.available = [GROUP]
        dog.watch(0)
        self.assertEqual([], self.requests)
        self.available = [GROUP, OTHER]
        dog.watch(120)
        self.assertEqual([('/groups', {'groupIds': [GROUP, OTHER]})], self.requests)

    def test_outage_does_not_inherit_the_backoff_of_a_missing_group(self):
        self.rows.return_value = [*ROWS, ('c2', 'e2', OTHER, 'actor', 1, '2026-12-24')]
        self.health = {'status': 'connected', 'activeGroupIds': [GROUP], 'unavailableGroupIds': [OTHER]}
        self.available = [GROUP]
        for now in range(0, 14400, 120):
            dog.watch(now)
        self.units[dog.GATEWAY] = 'failed'
        dog.watch(14400)
        self.assertEqual(1, self.started(dog.GATEWAY))
        for now in range(14520, 15120, 120):
            dog.watch(now)
        self.assertEqual(2, self.output.getvalue().count('ATTENZIONE'))

    def test_group_disabled_during_the_check_is_not_reactivated(self):
        self.health = {'status': 'connected', 'activeGroupIds': []}
        self.rows.side_effect = [ROWS, []]
        dog.watch(0)
        self.assertEqual([], self.requests)

    def test_connected_but_deaf_gateway_gets_only_the_approved_groups(self):
        self.rows.return_value = [*ROWS, ('c2', 'e2', OTHER, 'actor', 1, '2026-12-24')]
        dog.watch(0)
        self.assertEqual([('/groups', {'groupIds': [GROUP, OTHER]})], self.requests)
        self.assertEqual([], self.actions)

    def test_unreachable_process_restarts_only_when_it_persists(self):
        self.health = None
        dog.watch(0)
        self.assertEqual([], self.actions)
        dog.watch(120)
        self.assertIn(('restart', '--no-block', dog.GATEWAY), self.actions)

    def test_backoff_grows_is_capped_and_resets_after_recovery(self):
        self.units[dog.GATEWAY] = 'failed'
        times = []
        for now in range(0, 6 * 3600, 120):
            count = self.started(dog.GATEWAY)
            dog.watch(now)
            if self.started(dog.GATEWAY) > count:
                times.append(now)
        self.assertEqual([0, 120, 360, 840, 1800], times[:5])
        self.assertTrue(all(b - a == 1800 for a, b in zip(times[5:], times[6:])))
        self.units[dog.GATEWAY] = 'active'
        dog.watch(22000)
        self.assertEqual({}, dog.load())

    def test_one_alert_after_ten_minutes_and_recovery_is_reported_without_identifiers(self):
        self.units[dog.GATEWAY] = 'failed'
        for now in range(0, 1800, 120):
            dog.watch(now)
        self.units[dog.GATEWAY] = 'active'
        dog.watch(1800)
        text = self.output.getvalue()
        self.assertEqual(1, text.count('ATTENZIONE'))
        self.assertEqual(1, text.count('rilevato servizio_fermo'))
        self.assertIn('ripristinato dopo 30 minuti', text)
        self.assertNotIn(GROUP, text)

    def test_failed_action_keeps_the_backoff_and_hides_details(self):
        self.health = {'status': 'disconnected'}
        with patch.object(dog, 'reconnect', side_effect=RuntimeError(SECRET)), patch.object(dog.time, 'time', return_value=0):
            self.assertEqual(1, dog.main())
        self.assertEqual(1, dog.load()['attempts'])
        self.assertNotIn(SECRET, self.output.getvalue())


class StateFileTests(unittest.TestCase):
    def test_state_survives_between_runs_and_a_damaged_file_is_ignored(self):
        with tempfile.TemporaryDirectory() as directory, patch.object(dog, 'STATE', pathlib.Path(directory) / 'state.json'):
            self.assertEqual({}, dog.load())
            dog.store({'attempts': 2})
            self.assertEqual({'attempts': 2}, dog.load())
            dog.STATE.write_text('{broken')
            self.assertEqual({}, dog.load())


class UnitTests(unittest.TestCase):
    def test_units_wait_for_backup_and_keep_backoff_between_runs(self):
        service = (ROOT / 'trobot-whatsapp-watchdog.service').read_text()
        timer = (ROOT / 'trobot-whatsapp-watchdog.timer').read_text()
        self.assertIn('trobot-backup.service', service.split('After=')[1].splitlines()[0])
        self.assertIn('RuntimeDirectoryPreserve=yes', service)
        self.assertNotIn('\nLockPersonality', service)
        self.assertIn('OnUnitInactiveSec=2min', timer)

    def test_keepalive_is_local_read_only_and_runs_every_11_to_18_minutes(self):
        service = (ROOT / 'trobot-keepalive.service').read_text()
        timer = (ROOT / 'trobot-keepalive.timer').read_text()
        command = next(line for line in service.splitlines() if line.startswith('ExecStart='))
        self.assertTrue(command.endswith(' https://localhost:5443/Access/Login'))
        self.assertNotIn('--data', command)
        self.assertNotIn('--insecure', command)
        self.assertNotIn('User=root', service)
        self.assertIn('OnUnitInactiveSec=11min', timer)
        self.assertIn('RandomizedDelaySec=7min', timer)
        self.assertNotIn('FixedRandomDelay', timer)

    def test_website_memory_protection_matches_its_slice(self):
        google = ROOT.parent / 'google'
        self.assertIn('[Service]\nMemoryLow=220M', (google / 'trobot-memory.conf').read_text())
        self.assertIn('[Slice]\nMemoryLow=220M', (google / 'system-slice-memory.conf').read_text())

    def test_recovery_unit_outlives_its_internal_waits(self):
        unit = (ROOT / 'trobot-whatsapp-resume.service').read_text()
        limit = int(unit.split('TimeoutStartSec=')[1].splitlines()[0])
        self.assertGreater(limit, dog.resume.WEB_WAIT + dog.resume.GATEWAY_WAIT + dog.resume.CONNECT_WAIT)


if __name__ == '__main__':
    unittest.main()
