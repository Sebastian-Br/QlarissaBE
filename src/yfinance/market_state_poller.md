## Exchange market-state history

A small poller (`src/yfinance/market_state_poller.py`) observes each exchange's market state (`PREPRE`, `PRE`, `REGULAR`,
`POST`, `POSTPOST`, `CLOSED`) via yfinance and reports it to the backend. The backend keeps at most
`ExchangeHistory:MaxObservationsPerExchange` (default 10,000) observations per exchange and the frontend shows the latest 10.

Timestamps are **observation times**: the time the poller saw a state, not the exact moment the exchange changed state.
The true transition happened at some point between the previous observation and the recorded one.

### Endpoints

| Method / route | Auth | Notes |
| --- | --- | --- |
| `POST /api/Exchange/RecordMarketState` | `X-Api-Key` service key only (user JWTs are rejected) | Body `{"exchangeShortName":"NMS","state":"REGULAR","observedAtUtc":"2026-01-01T12:00:00Z"}`. `200 {"recorded":true}` stored; `200 {"recorded":false}` same as latest state (idempotent retry); `400` invalid input (state must be the exact upper-case name, timestamp UTC with offset 0 and not more than 5 minutes ahead); `401` missing/invalid key; `404` unknown exchange (exchanges are never created here); `409` older than the latest recorded observation. |
| `GET /api/Exchange/GetMarketStateHistory?shortName=NMS&count=10` | user JWT | Newest first. `count` defaults to 10, allowed 1-100. `404` for unknown exchanges. |

Writes for one exchange are serialized with a row lock inside a transaction, so concurrent pollers/retries neither
duplicate a state nor exceed the retention cap.

### Service API key setup

The key is a shared secret between backend and poller. It is **never** committed and never put in `appsettings*.json`.

1. Generate a key (at least 32 bytes; the backend refuses to start with a shorter configured key):
   ```powershell
   [Convert]::ToBase64String([Security.Cryptography.RandomNumberGenerator]::GetBytes(48))
   ```
2. Provide it through environment variables (or a secret store/user-secrets for the backend):
   - Backend: `ServiceAuth__ApiKey=<key>`
   - Poller: `QLARISSA_SERVICE_API_KEY=<key>`
3. If the backend has no key configured, `RecordMarketState` fails closed with `401`.
4. Use HTTPS outside of local development. The backend rejects service credentials over plain HTTP from non-loopback
   addresses, and the poller refuses a non-HTTPS, non-loopback `QLARISSA_BACKEND_URL`. Behind a TLS-terminating proxy,
   configure forwarded headers so the backend sees HTTPS.
5. Do not log or echo the key; the poller and backend never do.

### Key rotation

1. Generate a new key.
2. Update `ServiceAuth__ApiKey` for the backend and restart it. Until the poller is updated, it receives `401` (observations
   are not acknowledged and are retried each cycle; nothing is lost beyond the observation delay).
3. Update `QLARISSA_SERVICE_API_KEY` for the poller and restart it. It re-posts the first valid observation per exchange
   after startup; the backend deduplicates unchanged states.
4. Revoke the old key from wherever it was stored.

### Running the poller

Uses the existing `src/yfinance/environment.yml` environment (`Qlarissa_yfinance`).

```powershell
cd src\yfinance
$env:QLARISSA_SERVICE_API_KEY = '<key>'    # required
$env:QLARISSA_BACKEND_URL = 'http://localhost:5105'   # optional (default https://127.0.0.1:5105)

# If the backend runs with the 'https' launch profile (TLS on port 5105 or 7145) use https and trust its dev certificate:
# $env:QLARISSA_BACKEND_URL = 'https://localhost:5105'
# dotnet dev-certs https --export-path .\devcert.pem --format Pem --no-password   (public certificate; do not commit)
# $env:QLARISSA_CA_BUNDLE = 'C:\path\to\devcert.pem'
$env:MARKET_STATE_POLL_INTERVAL_MINUTES = '15'          # optional, whole minutes, default 15; must divide 60 (1,2,3,4,5,6,10,12,15,20,30,60)
$env:MARKET_STATE_POLL_DELAY_SECONDS = '15'             # optional, default 15; seconds after each UTC boundary, >= 0 and < interval (one cycle also runs immediately at startup)
.\start_market_state_poller.bat
```

The exchange mapping (exchange short name as stored in the backend's `Exchanges` table -> representative ticker) is read from `src\yfinance\market_state_exchanges.json`, configured by the `EXCHANGES_FILE` constant at the top of `market_state_poller.py` (change it to use another file; relative paths resolve against the script directory, not the working directory). Create it by copying `market_state_exchanges.example.json`, which is only a placeholder and is never loaded implicitly: if the configured file is missing the poller refuses to start.

Behaviour: state is kept in memory only and the backend is never read. After startup the first valid observation per
exchange is posted, afterwards only changes. In-memory state is updated only after the backend acknowledged with `200`.
Failures (network, 5xx) are retried with bounded delays and again on the next cycle; errors for one exchange do not stop
the others; `Ctrl+C`/`SIGTERM` stops cleanly.

Tests: `python -m unittest test_market_state_poller` from `src\yfinance` (mocked HTTP/yfinance/time).