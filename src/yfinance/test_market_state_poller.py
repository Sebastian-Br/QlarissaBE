import json
import os
import tempfile
import threading
import unittest
from datetime import datetime, timedelta, timezone
from pathlib import Path
from unittest import mock

import requests

import market_state_poller as mp

NOW = datetime(2026, 1, 1, 12, 0, tzinfo=timezone.utc)


class FakeResponse:
    def __init__(self, status):
        self.status_code = status


class FakeSession:
    def __init__(self, *outcomes):
        self.outcomes = list(outcomes)
        self.calls = []

    def post(self, url, json=None, headers=None, timeout=None):
        self.calls.append((url, json, headers))
        outcome = self.outcomes.pop(0) if self.outcomes else 200
        if isinstance(outcome, Exception):
            raise outcome
        return FakeResponse(outcome)


def make_poller(states, session, exchanges=None, stop=None):
    settings = mp.Settings("k" * 40, "http://127.0.0.1:5105", 15, 15.0, exchanges or {"NMS": "AAPL", "LSE": "SHEL.L"})
    stop = stop or threading.Event()
    poller = mp.Poller(settings, session, fetch_state=lambda ticker: states[ticker] if not callable(states[ticker]) else states[ticker](),
                       now=lambda: NOW, stop=stop)
    return poller, stop


class PollerTests(unittest.TestCase):
    def setUp(self):
        patcher = mock.patch.object(mp, "RETRY_DELAYS_SECONDS", (0.0, 0.0))
        patcher.start()
        self.addCleanup(patcher.stop)

    def test_first_observation_posted_then_only_changes(self):
        states = {"AAPL": "PRE", "SHEL.L": "CLOSED"}
        session = FakeSession()
        poller, _ = make_poller(states, session)

        poller.poll_once()
        poller.poll_once()  # unchanged: nothing posted
        states["AAPL"] = "REGULAR"
        poller.poll_once()

        posted = [(c[1]["exchangeShortName"], c[1]["state"]) for c in session.calls]
        self.assertEqual(posted, [("NMS", "PRE"), ("LSE", "CLOSED"), ("NMS", "REGULAR")])
        self.assertEqual(session.calls[0][1]["observedAtUtc"], "2026-01-01T12:00:00.000000Z")
        self.assertEqual(session.calls[0][2], {"X-Api-Key": "k" * 40})
        self.assertTrue(session.calls[0][0].endswith("/api/Exchange/RecordMarketState"))

    def test_restart_reposts_first_observation_without_reading_backend(self):
        session = FakeSession()
        for _ in range(2):
            poller, _ = make_poller({"AAPL": "PRE", "SHEL.L": "PRE"}, session)
            poller.poll_once()
        self.assertEqual(len(session.calls), 4)  # two exchanges per fresh process
        self.assertFalse(hasattr(session, "get"))

    def test_memory_updates_only_after_acknowledgement_and_retries_resend_same_body(self):
        session = FakeSession(requests.ConnectionError("boom"), 503, 200)
        poller, _ = make_poller({"AAPL": "PRE"}, session, exchanges={"NMS": "AAPL"})

        poller.poll_once()

        self.assertEqual(len(session.calls), 3)
        self.assertEqual(len({json.dumps(c[1], sort_keys=True) for c in session.calls}), 1)
        self.assertEqual(poller.acknowledged, {"NMS": "PRE"})

    def test_unacknowledged_state_is_not_remembered_and_is_retried_next_cycle(self):
        session = FakeSession(500, 500, 500, 500, 200)
        poller, _ = make_poller({"AAPL": "PRE"}, session, exchanges={"NMS": "AAPL"})

        poller.poll_once()
        self.assertEqual(poller.acknowledged, {})
        poller.poll_once()
        self.assertEqual(poller.acknowledged, {"NMS": "PRE"})

    def test_rejections_are_not_retried_or_remembered(self):
        for status in (400, 401, 404, 409):
            session = FakeSession(status)
            poller, _ = make_poller({"AAPL": "PRE"}, session, exchanges={"NMS": "AAPL"})
            poller.poll_once()
            self.assertEqual(len(session.calls), 1, status)
            self.assertEqual(poller.acknowledged, {}, status)

    def test_invalid_or_missing_state_is_ignored_and_other_exchanges_continue(self):
        def boom():
            raise RuntimeError("yfinance down")

        for bad in (None, "", "regular", "OPEN", boom):
            session = FakeSession()
            poller, _ = make_poller({"AAPL": bad, "SHEL.L": "POST"}, session)
            poller.poll_once()
            self.assertEqual([c[1]["exchangeShortName"] for c in session.calls], ["LSE"])
            self.assertEqual(poller.acknowledged, {"LSE": "POST"})

    def test_stop_interrupts_retry_backoff_and_run_loop(self):
        stop = threading.Event()
        session = FakeSession(500, 500, 500)
        poller, _ = make_poller({"AAPL": "PRE"}, session, exchanges={"NMS": "AAPL"}, stop=stop)
        stop.set()
        poller.run()
        self.assertEqual(session.calls, [])


def utc(*args):
    return datetime(*args, tzinfo=timezone.utc)


class ScheduleTests(unittest.TestCase):
    def test_next_run_is_next_boundary_plus_delay(self):
        self.assertEqual(mp.next_run_time(utc(2026, 1, 1, 12, 7, 3), 15, 15), utc(2026, 1, 1, 12, 15, 15))
        self.assertEqual(mp.next_run_time(utc(2026, 1, 1, 12, 0, 0), 15, 15), utc(2026, 1, 1, 12, 0, 15))  # not immediate
        self.assertEqual(mp.next_run_time(utc(2026, 1, 1, 12, 0, 20), 15, 15), utc(2026, 1, 1, 12, 15, 15))

    def test_exactly_on_scheduled_time_moves_to_next_slot(self):
        self.assertEqual(mp.next_run_time(utc(2026, 1, 1, 12, 15, 15), 15, 15), utc(2026, 1, 1, 12, 30, 15))

    def test_boundary_crossing_between_slots(self):
        self.assertEqual(mp.next_run_time(utc(2026, 1, 1, 12, 14, 59, 999000), 15, 15), utc(2026, 1, 1, 12, 15, 15))

    def test_other_divisors(self):
        self.assertEqual(mp.next_run_time(utc(2026, 1, 1, 12, 7, 0), 1, 0), utc(2026, 1, 1, 12, 8, 0))
        self.assertEqual(mp.next_run_time(utc(2026, 1, 1, 12, 7, 0), 5, 10), utc(2026, 1, 1, 12, 10, 10))
        self.assertEqual(mp.next_run_time(utc(2026, 1, 1, 12, 7, 0), 20, 0), utc(2026, 1, 1, 12, 20, 0))
        self.assertEqual(mp.next_run_time(utc(2026, 1, 1, 12, 31, 0), 30, 5), utc(2026, 1, 1, 13, 0, 5))
        self.assertEqual(mp.next_run_time(utc(2026, 1, 1, 12, 31, 0), 60, 0), utc(2026, 1, 1, 13, 0, 0))

    def test_zero_delay_runs_on_boundary(self):
        self.assertEqual(mp.next_run_time(utc(2026, 1, 1, 12, 14, 0), 15, 0), utc(2026, 1, 1, 12, 15, 0))

    def test_hour_day_and_year_rollover(self):
        self.assertEqual(mp.next_run_time(utc(2026, 1, 1, 12, 50, 0), 15, 15), utc(2026, 1, 1, 13, 0, 15))
        self.assertEqual(mp.next_run_time(utc(2026, 1, 1, 23, 50, 0), 15, 15), utc(2026, 1, 2, 0, 0, 15))
        self.assertEqual(mp.next_run_time(utc(2026, 12, 31, 23, 59, 59), 15, 15), utc(2027, 1, 1, 0, 0, 15))

    def test_non_utc_input_is_normalized(self):
        plus2 = timezone(timedelta(hours=2))
        self.assertEqual(mp.next_run_time(datetime(2026, 1, 1, 14, 7, tzinfo=plus2), 15, 15), utc(2026, 1, 1, 12, 15, 15))


class FakeClock:
    """now() and an interruptible stop.wait() driven by simulated time."""

    def __init__(self, start, stop_after_waits=None):
        self.current = start
        self.waits = []
        self.stop_after_waits = stop_after_waits
        self.stop = self

    def now(self):
        return self.current

    def is_set(self):
        return self.stopped

    stopped = False

    def set(self):
        self.stopped = True

    def wait(self, seconds):
        self.waits.append(seconds)
        self.current += timedelta(seconds=seconds)
        if self.stop_after_waits is not None and len(self.waits) >= self.stop_after_waits:
            self.stopped = True
        return self.stopped


class RunLoopTests(unittest.TestCase):
    def make(self, clock, on_poll):
        settings = mp.Settings("k" * 40, "http://127.0.0.1:5105", 15, 15.0, {"NMS": "AAPL"})
        poller = mp.Poller(settings, FakeSession(), now=clock.now, stop=clock)
        poller.poll_once = lambda: on_poll(clock)
        return poller

    def test_polls_immediately_then_at_scheduled_times(self):
        clock = FakeClock(utc(2026, 1, 1, 12, 7, 3))
        polls = []

        def on_poll(c):
            polls.append(c.current)
            if len(polls) == 4:
                c.set()

        self.make(clock, on_poll).run()
        self.assertEqual(polls, [utc(2026, 1, 1, 12, 7, 3), utc(2026, 1, 1, 12, 15, 15), utc(2026, 1, 1, 12, 30, 15), utc(2026, 1, 1, 12, 45, 15)])

    def test_start_exactly_on_scheduled_time_polls_once(self):
        clock = FakeClock(utc(2026, 1, 1, 12, 15, 15))
        polls = []

        def on_poll(c):
            polls.append(c.current)
            if len(polls) == 2:
                c.set()

        self.make(clock, on_poll).run()
        self.assertEqual(polls, [utc(2026, 1, 1, 12, 15, 15), utc(2026, 1, 1, 12, 30, 15)])

    def test_overrun_skips_missed_slots_without_catch_up(self):
        clock = FakeClock(utc(2026, 1, 1, 12, 0, 0))
        polls = []

        def on_poll(c):
            polls.append(c.current)
            if len(polls) == 1:
                c.current += timedelta(minutes=40)  # startup poll overran two whole slots
            else:
                c.set()

        self.make(clock, on_poll).run()
        self.assertEqual(polls, [utc(2026, 1, 1, 12, 0, 0), utc(2026, 1, 1, 12, 45, 15)])

    def test_clock_jump_forward_does_not_trigger_storm(self):
        clock = FakeClock(utc(2026, 1, 1, 12, 0, 0))
        polls = []

        def on_poll(c):
            polls.append(c.current)
            if len(polls) == 2:
                c.current += timedelta(hours=5)
            elif len(polls) == 3:
                c.set()

        self.make(clock, on_poll).run()
        self.assertEqual(polls, [utc(2026, 1, 1, 12, 0, 0), utc(2026, 1, 1, 12, 0, 15), utc(2026, 1, 1, 17, 15, 15)])

    def test_shutdown_during_wait_exits_after_startup_poll(self):
        clock = FakeClock(utc(2026, 1, 1, 12, 7, 3), stop_after_waits=1)
        polls = []
        self.make(clock, lambda c: polls.append(c.current)).run()
        self.assertEqual(polls, [utc(2026, 1, 1, 12, 7, 3)])

    def test_stop_before_start_polls_nothing(self):
        clock = FakeClock(utc(2026, 1, 1, 12, 7, 3))
        clock.set()
        polls = []
        self.make(clock, lambda c: polls.append(c.current)).run()
        self.assertEqual(polls, [])

    def test_early_wake_keeps_waiting_until_target(self):
        clock = FakeClock(utc(2026, 1, 1, 12, 0, 0))
        calls = []

        def early_wait(seconds):
            calls.append(seconds)
            clock.current += timedelta(seconds=min(seconds, 4))  # wakes early
            if len(calls) > 20:
                clock.set()
            return clock.stopped

        clock.wait = early_wait
        polls = []

        def on_poll(c):
            polls.append(c.current)
            if len(polls) == 2:
                c.set()

        self.make(clock, on_poll).run()
        self.assertEqual(polls, [utc(2026, 1, 1, 12, 0, 0), utc(2026, 1, 1, 12, 0, 15)])


class SettingsTests(unittest.TestCase):
    def mapping(self, content='{"NMS": "AAPL"}'):
        directory = tempfile.TemporaryDirectory()
        self.addCleanup(directory.cleanup)
        path = Path(directory.name) / "ex.json"
        path.write_text(content, encoding="utf-8")
        return str(path)

    def env(self, **overrides):
        base = {"QLARISSA_SERVICE_API_KEY": "k" * 40}
        base.update(overrides)
        return base

    def test_defaults(self):
        settings = mp.load_settings(self.env(), self.mapping())
        self.assertEqual((settings.interval_minutes, settings.delay_seconds), (15, 15.0))
        self.assertEqual(settings.backend_url, "https://127.0.0.1:5105")
        self.assertEqual(settings.exchanges, {"NMS": "AAPL"})

    def test_interval_is_configurable_and_validated(self):
        for good in ("1", "5", "10", "30", "60"):
            self.assertEqual(mp.load_settings(self.env(MARKET_STATE_POLL_INTERVAL_MINUTES=good), self.mapping()).interval_minutes, int(good))
        for bad in ("abc", "0", "-5", "7", "45", "90", "1.5", "nan", ""):
            with self.assertRaises(mp.ConfigurationError, msg=bad):
                mp.load_settings(self.env(MARKET_STATE_POLL_INTERVAL_MINUTES=bad), self.mapping())

    def test_delay_is_configurable_and_validated(self):
        load = lambda **e: mp.load_settings(self.env(**e), self.mapping())
        self.assertEqual(load(MARKET_STATE_POLL_DELAY_SECONDS="0").delay_seconds, 0)
        self.assertEqual(load(MARKET_STATE_POLL_DELAY_SECONDS="899.5").delay_seconds, 899.5)
        for bad in ("-1", "900", "abc", "nan", "inf"):
            with self.assertRaises(mp.ConfigurationError, msg=bad):
                load(MARKET_STATE_POLL_DELAY_SECONDS=bad)
        with self.assertRaises(mp.ConfigurationError):  # shorter than a 5 minute interval
            load(MARKET_STATE_POLL_INTERVAL_MINUTES="5", MARKET_STATE_POLL_DELAY_SECONDS="300")

    def test_api_key_is_required_and_only_from_environment(self):
        with self.assertRaises(mp.ConfigurationError):
            mp.load_settings({}, self.mapping())

    def test_https_required_for_non_loopback_backend(self):
        with self.assertRaises(mp.ConfigurationError):
            mp.load_settings(self.env(QLARISSA_BACKEND_URL="http://example.com"), self.mapping())
        self.assertEqual(mp.load_settings(self.env(QLARISSA_BACKEND_URL="https://example.com/"), self.mapping()).backend_url, "https://example.com")
        mp.load_settings(self.env(QLARISSA_BACKEND_URL="http://localhost:5000"), self.mapping())

    def test_invalid_mapping_is_rejected(self):
        for content in ("{}", "[]", "not json", '{"NMS": ""}', '{" NMS": "AAPL"}', '{"NMS": 5}'):
            with self.assertRaises(mp.ConfigurationError, msg=content):
                mp.load_settings(self.env(), self.mapping(content))

    def test_default_mapping_file_is_resolved_next_to_the_script_not_the_working_directory(self):
        expected = Path(mp.__file__).resolve().parent / "market_state_exchanges.json"
        self.assertEqual(mp.resolve_exchanges_file(), expected)
        other = tempfile.TemporaryDirectory()
        self.addCleanup(other.cleanup)
        self.addCleanup(os.chdir, os.getcwd())
        os.chdir(other.name)
        self.assertEqual(mp.resolve_exchanges_file(), expected)
        self.assertEqual(mp.resolve_exchanges_file("sub/x.json"), expected.parent / "sub" / "x.json")

    def test_relative_constant_loads_from_script_directory_from_another_cwd(self):
        name = "_test_exchanges_tmp.json"
        path = Path(mp.__file__).resolve().parent / name
        path.write_text('{"NMS": "AAPL"}', encoding="utf-8")
        self.addCleanup(path.unlink)
        other = tempfile.TemporaryDirectory()
        self.addCleanup(other.cleanup)
        self.addCleanup(os.chdir, os.getcwd())
        os.chdir(other.name)
        with mock.patch.object(mp, "EXCHANGES_FILE", name):
            self.assertEqual(mp.load_settings(self.env()).exchanges, {"NMS": "AAPL"})

    def test_absolute_path_is_used_as_is(self):
        absolute = self.mapping()
        self.assertEqual(mp.resolve_exchanges_file(absolute), Path(absolute))

    def test_missing_mapping_file_fails_and_example_is_never_loaded_implicitly(self):
        with mock.patch.object(mp, "EXCHANGES_FILE", "_does_not_exist.json"):
            with self.assertRaises(mp.ConfigurationError):
                mp.load_settings(self.env())
        self.assertNotEqual(mp.resolve_exchanges_file(), Path(mp.__file__).with_name("market_state_exchanges.example.json"))
        mp.load_exchanges(Path(mp.__file__).with_name("market_state_exchanges.example.json"))

class DiagnosticsTests(unittest.TestCase):
    def test_hints_are_actionable(self):
        self.assertIn("https://", mp.describe_failure(requests.exceptions.ConnectionError("x"), "http://127.0.0.1:5105"))
        self.assertIn("QLARISSA_CA_BUNDLE", mp.describe_failure(requests.exceptions.SSLError("x"), "https://localhost:5105"))

    def test_post_failure_log_names_target_but_not_key(self):
        session = mock.Mock()
        session.post.side_effect = requests.exceptions.ConnectionError("boom")
        settings = mp.Settings("SECRETKEY" + "k" * 40, "http://127.0.0.1:5105", 15, 15.0, {"NMS": "AAPL"})
        stop = threading.Event()
        stop.wait = lambda timeout=None: True
        poller = mp.Poller(settings, session, fetch_state=lambda t: "PRE", stop=stop)
        with self.assertLogs(mp.LOG, "WARNING") as logs:
            poller.poll_once()
        text = "\n".join(logs.output)
        self.assertIn("http://127.0.0.1:5105", text)
        self.assertIn("https://", text)
        self.assertNotIn("SECRETKEY", text)


if __name__ == "__main__":
    unittest.main()
