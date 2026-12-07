"""Polls yfinance for exchange market states and reports changes to the Qlarissa backend.

State is kept in memory only: the first valid observation per exchange after startup is posted, afterwards only changes.
The in-memory state is updated only after the backend acknowledged the POST (HTTP 200). The backend is never read.

Configuration (environment variables; the API key is never read from files or arguments):
    QLARISSA_SERVICE_API_KEY            required, same secret as the backend's ServiceAuth__ApiKey
    QLARISSA_BACKEND_URL                optional, default https://127.0.0.1:5105 (HTTPS required unless loopback)
    QLARISSA_CA_BUNDLE                  optional, PEM file to trust for HTTPS (e.g. the exported ASP.NET Core dev certificate)
    MARKET_STATE_POLL_INTERVAL_MINUTES  optional, whole minutes, default 15; must be positive and divide 60 evenly
    MARKET_STATE_POLL_DELAY_SECONDS     optional, default 15; seconds after each UTC-aligned interval boundary, >= 0 and < the interval

Polls run once immediately at startup, then at UTC boundary + delay (e.g. 12:00:15, 12:15:15, ...); missed slots are skipped.

"""
from __future__ import annotations

import ipaddress
import json
import logging
import os
import signal
import sys
import threading
from dataclasses import dataclass
import math
from datetime import datetime, timedelta, timezone
from pathlib import Path
from typing import Callable, Optional
from urllib.parse import urlparse

import requests

LOG = logging.getLogger("market_state_poller")

VALID_STATES = frozenset({"PREPRE", "PRE", "REGULAR", "POST", "POSTPOST", "CLOSED"})
DEFAULT_INTERVAL_MINUTES = 15
DEFAULT_DELAY_SECONDS = 15.0
DEFAULT_BACKEND_URL = "https://127.0.0.1:5105"
# Exchange mapping file: CHANGE THIS CONSTANT to use another file. A relative path is resolved against this script's
# directory (never the working directory). Copy market_state_exchanges.example.json to this name and adjust it; the
# example itself is a placeholder and is never loaded.
EXCHANGES_FILE = "market_state_exchanges.json"
SCRIPT_DIR = Path(__file__).resolve().parent


def resolve_exchanges_file(configured: str = EXCHANGES_FILE) -> Path:
    path = Path(configured)
    return path if path.is_absolute() else SCRIPT_DIR / path
RETRY_DELAYS_SECONDS = (1.0, 2.0, 4.0)
REQUEST_TIMEOUT_SECONDS = 10


class ConfigurationError(Exception):
    pass


@dataclass(frozen=True)
class Settings:
    api_key: str
    backend_url: str
    interval_minutes: int
    delay_seconds: float
    exchanges: dict[str, str]  # exchange short name -> representative ticker


def _is_loopback(host: str) -> bool:
    if host == "localhost":
        return True
    try:
        return ipaddress.ip_address(host).is_loopback
    except ValueError:
        return False


def load_exchanges(path: Path) -> dict[str, str]:
    try:
        data = json.loads(path.read_text(encoding="utf-8"))
    except (OSError, json.JSONDecodeError) as error:
        raise ConfigurationError(f"Cannot read exchange mapping '{path}': {error}") from error
    if not isinstance(data, dict) or not data:
        raise ConfigurationError("Exchange mapping must be a non-empty JSON object of shortName -> ticker.")
    for name, ticker in data.items():
        if not isinstance(ticker, str) or not ticker.strip() or not name.strip() or name != name.strip():
            raise ConfigurationError(f"Invalid exchange mapping entry '{name}'.")
    return {name: ticker.strip() for name, ticker in data.items()}


def _parse_interval_minutes(raw: Optional[str]) -> int:
    if raw is None:
        return DEFAULT_INTERVAL_MINUTES
    text = raw.strip()
    if not text.isascii() or not text.isdigit() or int(text) < 1 or 60 % int(text) != 0:
        raise ConfigurationError("MARKET_STATE_POLL_INTERVAL_MINUTES must be a positive whole number of minutes that divides 60 evenly (1, 2, 3, 4, 5, 6, 10, 12, 15, 20, 30 or 60).")
    return int(text)


def _parse_delay_seconds(raw: Optional[str], interval_minutes: int) -> float:
    try:
        delay = DEFAULT_DELAY_SECONDS if raw is None else float(raw)
    except ValueError as error:
        raise ConfigurationError("MARKET_STATE_POLL_DELAY_SECONDS must be a number.") from error
    if not math.isfinite(delay) or delay < 0 or delay >= interval_minutes * 60:
        raise ConfigurationError("MARKET_STATE_POLL_DELAY_SECONDS must be at least 0 and shorter than the polling interval.")
    return delay


def next_run_time(now: datetime, interval_minutes: int, delay_seconds: float) -> datetime:
    """First UTC-aligned boundary + delay strictly after now. Boundaries are multiples of the interval from the start of
    the UTC hour (the interval divides 60), so they also align across hour and day rollovers."""
    now = now.astimezone(timezone.utc)
    boundary = now.replace(minute=0, second=0, microsecond=0) + timedelta(minutes=(now.minute // interval_minutes) * interval_minutes)
    candidate = boundary + timedelta(seconds=delay_seconds)
    while candidate <= now:
        boundary += timedelta(minutes=interval_minutes)
        candidate = boundary + timedelta(seconds=delay_seconds)
    return candidate


def load_settings(env: Optional[dict[str, str]] = None, exchanges_file: Optional[str] = None) -> Settings:
    env = os.environ if env is None else env
    api_key = env.get("QLARISSA_SERVICE_API_KEY", "")
    if not api_key:
        raise ConfigurationError("QLARISSA_SERVICE_API_KEY is not set.")

    backend_url = env.get("QLARISSA_BACKEND_URL", DEFAULT_BACKEND_URL).rstrip("/")
    parsed = urlparse(backend_url)
    if parsed.scheme not in ("http", "https") or not parsed.hostname:
        raise ConfigurationError("QLARISSA_BACKEND_URL must be an http(s) URL.")
    if parsed.scheme != "https" and not _is_loopback(parsed.hostname):
        raise ConfigurationError("QLARISSA_BACKEND_URL must use HTTPS unless it points at a loopback address.")

    interval = _parse_interval_minutes(env.get("MARKET_STATE_POLL_INTERVAL_MINUTES"))
    delay = _parse_delay_seconds(env.get("MARKET_STATE_POLL_DELAY_SECONDS"), interval)

    exchanges = load_exchanges(resolve_exchanges_file(EXCHANGES_FILE if exchanges_file is None else exchanges_file))
    return Settings(api_key, backend_url, interval, delay, exchanges)


def describe_failure(error: Exception, backend_url: str) -> str:
    """Sanitized, actionable hint; never includes headers, bodies or the API key."""
    if isinstance(error, requests.exceptions.SSLError):
        return ("TLS verification failed. Trust the backend certificate by pointing QLARISSA_CA_BUNDLE at its exported "
                "PEM file (e.g. the ASP.NET Core dev certificate), or use a certificate from a trusted CA.")
    if isinstance(error, requests.exceptions.ConnectionError):
        if backend_url.lower().startswith("http://"):
            return ("Connection was closed or refused. If the backend listens with TLS on this port (launch profile "
                    "'https'), set QLARISSA_BACKEND_URL to the https:// address; otherwise check it is running.")
        return "Connection was closed or refused. Check the backend is running on this host and port."
    if isinstance(error, requests.exceptions.Timeout):
        return "The backend did not answer in time."
    return ""


def fetch_market_state(ticker: str) -> Optional[str]:
    import yfinance as yf

    state = yf.Ticker(ticker).info.get("marketState")
    return state if isinstance(state, str) else None


class Poller:
    def __init__(
        self,
        settings: Settings,
        session: requests.Session,
        fetch_state: Callable[[str], Optional[str]] = fetch_market_state,
        now: Callable[[], datetime] = lambda: datetime.now(timezone.utc),
        stop: Optional[threading.Event] = None,
    ) -> None:
        self._settings = settings
        self._session = session
        self._fetch_state = fetch_state
        self._now = now
        self._stop = stop or threading.Event()
        # Last state the backend acknowledged during this process lifetime. Never initialised from the backend.
        self._acknowledged: dict[str, str] = {}

    @property
    def acknowledged(self) -> dict[str, str]:
        return dict(self._acknowledged)

    def poll_once(self) -> None:
        for exchange, ticker in self._settings.exchanges.items():
            if self._stop.is_set():
                return
            try:
                self._poll_exchange(exchange, ticker)
            except Exception:  # one exchange must never stop the others
                LOG.exception("Polling %s failed", exchange)

    def _poll_exchange(self, exchange: str, ticker: str) -> None:
        observed_at = self._now()
        state = self._fetch_state(ticker)
        if state not in VALID_STATES:
            LOG.warning("Ignoring unusable market state %r for %s (%s)", state, exchange, ticker)
            return
        if self._acknowledged.get(exchange) == state:
            return
        if self._post(exchange, state, observed_at):
            self._acknowledged[exchange] = state

    def _post(self, exchange: str, state: str, observed_at: datetime) -> bool:
        body = {
            "exchangeShortName": exchange,
            "state": state,
            "observedAtUtc": observed_at.astimezone(timezone.utc).strftime("%Y-%m-%dT%H:%M:%S.%fZ"),
        }
        url = f"{self._settings.backend_url}/api/Exchange/RecordMarketState"
        # The same body is resent on retries; the backend deduplicates equal consecutive states.
        for attempt in range(len(RETRY_DELAYS_SECONDS) + 1):
            try:
                response = self._session.post(
                    url, json=body, headers={"X-Api-Key": self._settings.api_key}, timeout=REQUEST_TIMEOUT_SECONDS)
            except requests.RequestException as error:
                LOG.warning("POST for %s to %s failed (%s). %s", exchange, self._settings.backend_url,
                            type(error).__name__, describe_failure(error, self._settings.backend_url))
            else:
                status = response.status_code
                if status == 200:
                    return True
                if status == 409:
                    LOG.warning("Backend holds a newer state for %s; will observe again next cycle.", exchange)
                    return False
                if status in (400, 401, 404):
                    LOG.error("Backend rejected %s state %s with HTTP %s; not retrying this cycle.", exchange, state, status)
                    return False
                LOG.warning("POST for %s returned HTTP %s", exchange, status)
            if attempt < len(RETRY_DELAYS_SECONDS) and not self._stop.wait(RETRY_DELAYS_SECONDS[attempt]):
                continue
            break
        return False

    def run(self) -> None:
        s = self._settings
        LOG.info("Polling %d exchange(s) every %d min at UTC boundary + %gs; backend %s",
                 len(s.exchanges), s.interval_minutes, s.delay_seconds, s.backend_url)
        # One cycle right at startup, independent of the schedule; the schedule below is computed after it finishes,
        # so starting exactly on a scheduled time does not poll twice.
        if not self._stop.is_set():
            self.poll_once()
        while not self._stop.is_set():
            target = next_run_time(self._now(), s.interval_minutes, s.delay_seconds)
            while True:
                remaining = (target - self._now()).total_seconds()
                if remaining <= 0:
                    break
                if self._stop.wait(remaining):
                    return
            if self._stop.is_set():
                return
            self.poll_once()


def main() -> int:
    logging.basicConfig(level=logging.INFO, format="%(asctime)s %(levelname)s %(message)s")
    try:
        settings = load_settings()
    except ConfigurationError as error:
        LOG.error("%s", error)
        return 2

    stop = threading.Event()
    for sig in (signal.SIGINT, signal.SIGTERM):
        signal.signal(sig, lambda *_: stop.set())
    with requests.Session() as session:
        ca_bundle = os.environ.get("QLARISSA_CA_BUNDLE")
        if ca_bundle:
            if not os.path.isfile(ca_bundle):
                LOG.error("QLARISSA_CA_BUNDLE does not point to an existing file.")
                return 2
            session.verify = ca_bundle
        Poller(settings, session, stop=stop).run()
    LOG.info("Stopped.")
    return 0


if __name__ == "__main__":
    sys.exit(main())
