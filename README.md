# QlarissaBE

## PyFinance history data

The Python market-data endpoint serializes missing history values as the JSON string `"NaN"`. When the market is open, the client first discards the unfinished last history row. It then logs and discards any remaining row containing a non-finite numeric value, including its associated dividend or split. Deploy the updated Python endpoint alongside the client: bare `NaN` is not valid JSON and cannot be read by `System.Text.Json`.

## Python service supervision

Supervision is **on by default** (`PythonServices:Enabled` defaults to `true`): the backend supervises `search_api.py`, `marketdata_api.py` and `market_state_poller.py` (in `src\yfinance`) through a hosted service. It launches the scripts directly with the configured interpreter (no `.bat` files). Opt out explicitly with `PythonServices:Enabled=false` (e.g. `PythonServices__Enabled=false`) when the Python services run elsewhere. Test hosts do this explicitly.

| Setting (`PythonServices:`) | Meaning |
|---|---|
| `PythonExecutable` | **Required, not committed.** Python interpreter (e.g. the `Qlarissa_yfinance` env's `python.exe`). Set it with the standard environment configuration binding: `PythonServices__PythonExecutable` (e.g. `setx PythonServices__PythonExecutable <path>` as a user variable, then restart the backend and the IDE/shell that launches it), or user-secrets / a command-line argument. Relative paths resolve against the content root. |
| `ScriptDirectory` | Directory holding the scripts; also the child working directory. Default `../yfinance` (repository layout); override for published deployments. |
| `SearchApi:Enabled`, `MarketDataApi:Enabled`, `MarketStatePoller:Enabled` | Per-service toggles (default `true`). |
| `ConsoleMode` | `Auto` (default): separate console windows only for an interactive Windows Development run, else headless with child output forwarded to the backend log as `[service] line`. `Separate` / `Headless` force a mode. |
| `InitialRestartDelay`, `MaxRestartDelay`, `StableRunTime`, `ShutdownTimeout` | Crash restarts use doubling backoff (2 s up to 60 s); a run of at least `StableRunTime` resets it. |

Behaviour:
- Startup fails with an explicit message listing every problem if the interpreter, script directory or scripts are missing, delays are not positive, `Separate` is used off Windows, or a supervised API's BaseUrl is not local.
- The two Flask APIs start immediately; the poller starts only after the backend is listening. The poller's configuration (`QLARISSA_SERVICE_API_KEY`, `QLARISSA_BACKEND_URL`, `QLARISSA_CA_BUNDLE`, interval, delay; see `src\yfinance\market_state_poller.md`) comes from the ambient environment, which the child inherits; the backend neither maps nor validates it. A missing key makes the poller exit with code 2, which stops the backend (see below).
- The scripts own their ports (`app.run` in each script) and the backend passes no ports or URLs. For the port-conflict probe it reuses the host and port of `PyFinance:SearchAPI:BaseUrl` / `MarketDataAPI:BaseUrl`, which must therefore be local (a remote URL is rejected; disable that service with `PythonServices:SearchApi:Enabled=false`). If the BaseUrl port differs from the script's port, the probe checks the wrong port and the backend's calls fail, so keep them equal.
- A required port already in use is a **startup failure**: the backend refuses to start with a clear error before launching anything (and stops with exit code 1 if it happens later). The existing process is never adopted, touched or killed.
- Crashes are restarted with backoff, but the poller exiting with code 2 (configuration error) is treated as fatal: it is logged critically and the backend stops with exit code 1 rather than running without the required poller.
- The Flask reloader is disabled (`use_reloader=False`) so each service is a single owned process. Standalone `.bat` runs therefore no longer auto-reload. Do not run the `.bat` launchers while supervision is enabled (port conflicts).
- Shutdown kills each owned process tree. On Windows every child (headless or in its own console) is created directly inside a kill-on-close Job Object (`PROC_THREAD_ATTRIBUTE_JOB_LIST`, Windows 10+), so there is no moment where it exists outside the job and it dies even if the backend crashes or is killed. On older Windows it falls back to creating suspended, assigning to the job and resuming; in that fallback a backend crash exactly between creation and assignment could leave one suspended, idle child behind. Any failure during start terminates the child. On other platforms cleanup after a crash is best-effort only (no Job Object).
- Closing a child's console window kills it; the supervisor restarts it.

Secrets: configure `ServiceAuth__ApiKey` (environment variable, user-secrets or a secret store; never commit it). The supervisor never passes secrets in arguments or logs; children inherit the ambient environment, from which it removes only the backend's own secrets (`ServiceAuth__ApiKey`, `Jwt__Key`, the connection string). The poller's own `QLARISSA_SERVICE_API_KEY` must be set in the environment the backend is started from (same secret value as `ServiceAuth__ApiKey`). Environment variables set after a process starts are not inherited, so restart the backend after changing them.

Certificates (https development profile): export the ASP.NET dev certificate and set `QLARISSA_CA_BUNDLE` to it in the environment the backend is started from, e.g. `dotnet dev-certs https --export-path <file>.pem --format Pem --no-password`.

Published deployment: set `PythonServices:Enabled=true` with absolute `PythonExecutable` and `ScriptDirectory`, supply `ServiceAuth__ApiKey` and `QLARISSA_SERVICE_API_KEY` through the host's environment, use a certificate the Python process trusts (`QLARISSA_CA_BUNDLE`, or a loopback `QLARISSA_BACKEND_URL`), and keep `ConsoleMode` at `Auto`/`Headless` so output goes to the backend log.

## TODO:

Add overview over backend architecture, important endpoints, setup, database layout, etc.

