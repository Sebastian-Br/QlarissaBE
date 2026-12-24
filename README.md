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

## Automatic security updates

A hosted service keeps security price history current. It runs inside the single backend instance (no multi-instance coordination) and
can be disabled with `AutomaticSecurityUpdates:Enabled=false`. All other settings live in the `AutomaticSecurityUpdates` section of
`appsettings.json` (validated at startup).

- **Exchange closing (outbox):** when a newly persisted market-state observation changes an exchange from `REGULAR` to non-`REGULAR`, an
  `ExchangeTransitionOutbox` row is inserted in the same transaction as the observation. The worker updates the securities of that exchange
  in id order, in batches (`BatchSize`). Each successful security update commits together with the record's cursor
  (`LastProcessedSecurityId`); only an intentional `no new history` no-op advances the cursor separately. A failed update (e.g. a database error) never advances it: the record stays pending and the same security is retried with bounded backoff (`RetryInitialDelay` to `RetryMaxDelay`, no busy loop, interruptible by shutdown), so a persistently failing security blocks the later ones of that event until it succeeds (loudly logged); after a restart processing resumes at that security. The record is
  deleted when all securities are processed. Delivery is at-least-once: after a crash at most the security in flight is repeated.
  First observations, `Unchanged`/`Stale` outcomes, unknown prior states and transitions into `REGULAR` create no record.
- **Always-open exchanges (interval):** exchanges that never close (e.g. crypto) produce no transition, so they are evaluated once at
  startup and then at UTC-aligned slots (`AlwaysOpenExchangeSecurityUpdateInterval`, default 1 h, plus
  `AlwaysOpenExchangeSecurityUpdateDelay`, default 5 min, i.e. HH:05 UTC). Slots missed during a long run or offline period are skipped,
  never replayed. An exchange qualifies when no non-`REGULAR` state applied in the last 5 days: a single longstanding `REGULAR` row proves it;
  an exchange whose history is younger than the window is treated as always-open provisionally while its latest state is `REGULAR` and no
  non-`REGULAR` state was seen. A first and only non-`REGULAR` observation triggers nothing. History dates are not used for eligibility.
- **Per-security locking:** a per-security in-process lock (`ISecurityUpdateLock`, taken in `SecurityManager.UpdateSecurityAsync` around
  the whole read/fetch/write/outbox-progress operation) is shared by manual `POST`, interval and outbox updates, so the same security is
  never updated concurrently. There is no global gate: updates of distinct securities may overlap (e.g. the interval run and the outbox
  worker), while each exchange's securities are still processed sequentially. Every unit of work uses its own DI scope.
- **Offline handling:** `NetworkConnectivityMonitor` probes `ConnectivityProbeUrl` (any HTTP response counts as reachable). Evaluations
  pause while offline and resume on connectivity; network failures during an update are retried with bounded backoff
  (`RetryInitialDelay` to `RetryMaxDelay`). A manual update during an outage returns `503`. An unreachable local Python service is treated
  the same way, as is an upstream outage reported by `marketdata_api.py` (HTTP `503` with `error_kind: upstream_unavailable`, sent only for transport-level failures such as DNS, refused connection or timeout; other errors stay `500` and are not treated as outages). Unexpected connectivity-probe exceptions are logged as errors. If the provider returns no new daily history, the update returns an explicit "no new history" result, nothing is
  written and `PriceHistoryLastDataPointDate` is preserved (manual updates answer `400` with that message).
- **`LastUpdatedTimeUtc`:** the former `InformationLastUpdatedTime` column (API: `lastCompleteUpdateTime`) is renamed to
  `LastUpdatedTimeUtc` (API: `lastUpdatedTimeUtc`) by a data-preserving `RenameColumn` migration, which also creates the outbox table.
  Apply migrations deliberately (`dotnet ef database update`); they are never applied automatically.
- **Limitations:** a transition log is not proof of uninterrupted connectivity; daily prices carry no UTC time; a crash after an external
  call but before its result is stored can repeat that call; only one backend instance is supported.

## Database logging

`Database:EnableSensitiveDataLogging` (default `false`) controls EF Core sensitive data logging. When `true`, SQL parameter values and entity property values (which can include e-mail addresses, password hashes, refresh-token data and user settings) appear in logs and exception messages; enable it only for local debugging and never in production or shared log sinks. Previously it was always on; it is now off unless enabled (`appsettings.Development.json` currently sets it to `false` too; set it to `true` there or via the environment variable for local debugging). Override with the environment variable `Database__EnableSensitiveDataLogging`.

`Database:LogSqlCommands` (default `true`, the previous behavior) is a separate control for EF Core SQL command output (the `Microsoft.EntityFrameworkCore.Database.Command` log category, i.e. the executed-command messages). When `false`, only Warning and above of that category (such as command failures) is written; all other logs are unaffected, and it overrides `Logging:LogLevel` for that category. It is independent of sensitive data logging, which only decides whether parameter values appear in the messages that are logged. The previous extra `LogTo(Console.WriteLine)` in `ApplicationDbContext` was removed because it printed every EF Information event a second time, outside the logging configuration; EF messages are now written only by the configured logging providers. Override with `Database__LogSqlCommands`.

## Live prices

Live prices (Yahoo WebSocket worker plus SignalR broadcaster) are controlled by `LivePrices:Enabled` in appsettings (default `true`). When `false`, neither background service is registered or started, so there is no external socket and no symbol scan; `ILivePriceService` is still provided (`DisabledLivePriceService`): subscriptions are ignored and latest prices are always empty. `BatchInterval`, `InitialReconnectDelay` and `MaximumReconnectDelay` only apply when enabled.

## Split handling in incremental updates

Incremental updates fetch only history after the stored `PriceHistoryLastDataPointDate`; stored prices and payouts are never refetched.
- Provider basis: yfinance (`auto_adjust=False`) returns OHLC and dividends on the current split-adjusted basis, so a split that is not yet stored means all stored prices/payouts (dated before the split) are on the old basis. They are divided by the split ratio (`Stock Splits` value, e.g. 2 for 2-for-1, 0.1 for 1:10 reverse), in date order for multiple splits, in the same transaction that stores the split and any new rows. Incoming rows are never adjusted.
- Splits are identified by the stored (date, ratio) record, so replays are no-ops; the same date with another ratio, or an unrecorded split dated on/before the marker, fails the update without changes.
- A split on a still-unfinished REGULAR final row is kept (price and payout of that row are dropped). A split-only update keeps `PriceHistoryLastDataPointDate` and `LastUpdatedTimeUtc`; the later final row is then added normally.
- Limitations: Yahoo's dividend split adjustment has been reported as inconsistent (yfinance issue #307; yfinance applies best-effort repairs), and only one live sample was checked (NVDA 10:1 split on 2024-06-10: OHLC and the 2024-03-05 dividend 0.004 returned adjusted); this is not a guarantee. Invalid split values (negative, non-finite, duplicate dates) are rejected by validation instead of being filtered; 0 means no event. On a new split, incoming rows dated at or before the marker that restate stored rows replace them after adjustment (as before); other old rows fail the update. Data from splits missed before this feature is not repaired. Single backend instance only.

## API errors

Every error response written by the API is RFC 9457 `application/problem+json` (`type`, `title`, `status`, optional `detail`, `traceId`), produced by the built-in ProblemDetails services (see `ApiProblemDetails` and `Program.ConfigureRequestPipeline`):
- Controller failures use `Problem(...)`; business/domain messages are in `detail`. Failed Application results are mapped by `ResultProblemExtensions.ToProblem` (unresolvable caller 401, operation not allowed for the caller 403, missing entity 404, state conflict or concurrent change 409, unreachable upstream 503, `no_new_history` 400, display-settings quota 409, anything else including validation errors 400); multiple messages are joined with a newline (`\n`). Machine-relevant outcomes carry a stable `code` extension, currently only `no_new_history` (`POST /api/Security/Update`, status 400). Clients must not match on English `detail` text.
- Request-shape validation (MVC model binding, data annotations and `IValidatableObject` on request DTOs) returns 400 `ValidationProblemDetails` with `errors: { field: [messages] }`. Business and persistence invariants stay in the Application/Infrastructure layers and surface as `detail`.
- Unhandled exceptions (`UseExceptionHandler`) return 500 with a fixed, generic `detail`; exception details are only logged. Kestrel client errors (e.g. an oversized streamed body) keep their own status (413).
- Bodiless framework responses (401/403 from authentication, 404/405 from routing, 413 display-settings size limit, 429 rate limit with `Retry-After`) get a problem body from `UseStatusCodePages`.
- Every error under `/api` is `application/problem+json` regardless of the request's `Accept` header (e.g. `text/html`); successful responses keep normal content negotiation. Non-API endpoints such as the SignalR hub keep the framework's default negotiation.
- Exception handling and status code pages run first, and CORS runs before any rejecting middleware, so browsers can read every error response.

## User roles

Roles are stored in the ASP.NET Identity tables and sent to the client as role claims in the access token (`ClaimTypes.Role`).
The only role so far is `Reviewer` (`QlarissaRoles.Reviewer`): reviewers decide on data correction requests. Reviewer-only
endpoints use the named authorization policy `QlarissaAuthorizationPolicies.Reviewer` (`[Authorize(Policy = "Reviewer")]`).

The `SeedReviewerRole` migration creates the role row in `AspNetRoles`. There is no API to assign roles; assign one with SQL:

```sql
INSERT INTO AspNetUserRoles (UserId, RoleId)
SELECT u.Id, r.Id
FROM AspNetUsers u
CROSS JOIN AspNetRoles r
WHERE u.NormalizedUserName = UPPER('the-username') AND r.NormalizedName = 'REVIEWER';
```

To remove the role again:

```sql
DELETE ur
FROM AspNetUserRoles ur
JOIN AspNetUsers u ON u.Id = ur.UserId
JOIN AspNetRoles r ON r.Id = ur.RoleId
WHERE u.NormalizedUserName = UPPER('the-username') AND r.NormalizedName = 'REVIEWER';
```

The roles are read when an access token is issued, so a change takes effect at the user's next login or token refresh
(at most `Jwt:AccessTokenLifetimeMinutes` later); tokens issued before the change keep their old roles until they expire.

## Data correction requests

Users report incorrect, missing or superfluous market data (daily prices, dividend payouts, splits) of a security in a
correction request; reviewers decide on them. The rules live in `DataCorrectionRules`, the use cases in `DataCorrectionManager`.
Approving a request applies the chosen revision to the stored market data (`DataCorrectionApplier`, see below).

- **API:** `api/DataCorrection/...` (authenticated; JSON in camelCase, enums as camelCase strings such as `approvedWithChanges`).
  `List`, `Get?id=`, `ActivityStamp?id=` (cheap poll of one request), `ListStamp` (cheap poll of the whole list:
  `requestCount` and `lastActivityAt`), `UpdateSummary` (header notifications, see below), `Settings`
  (`maxMessageLength`, for the counter when opening a request), `Create`,
  `AddMessage?id=`, `AddRevision?id=`, `Withdraw?id=` (requester), `Upvote?id=`, `RemoveUpvote?id=`, `MarkSeen?id=`, and
  for reviewers only (403 otherwise) `SetFixCandidate?id=&revisionNumber=`, `ClearFixCandidate?id=`, `Approve?id=`,
  `Reject?id=`. Bodies and details carrying market data are polymorphic by `kind` (`dailyPrice`, `dividendPayout`,
  `split`). The disputed data point is identified by security, kind and date (`dataPointDate`); correction payloads
  carry no data point ids. Proposals may change the date (for example to correct a split's date). Errors are
  ProblemDetails: 400 invalid input, 403 not allowed, 404 unknown request or security, 409 closed request or concurrent
  change.
- **Missing data points:** a request (or a later revision) that adds a data point is rejected with 400 if the security
  already has a stored data point of that kind at the proposed date ("Report it as a correction (update) instead.").
  ETF dividend payouts are looked up in the ETF's distribution events. For pending additions, the details carry
  `storedDataPointDates` for users who may revise, so the client can show the same message inline.
- **Last stored day:** corrections must not affect days after the security's last stored day (`PriceHistoryLastDataPointDate`,
  its last persisted daily price), for every kind and operation: neither the reported data point's date nor any proposed
  date may be later. This is checked on create, on every revision and again at approval (400). The incremental updates
  fetch only the days after that day, so a correction never overlaps incoming data. Pending details carry
  `lastStoredDate` so the client can show the same message inline.
- **Applying on approval:** `Approve` applies the chosen revision and stores the decision in one database transaction
  (`DataCorrectionRepository.SaveApprovalAsync`): the request is only stored as approved if the correction was applied,
  and nothing changes otherwise. Daily prices, payouts (ETF distributions included) and splits are identified by security
  and date: an addition inserts a row, an update overwrites the row's values (moving its date if the proposal changes it;
  a moved date onto an existing row fails), a deletion removes the row. Entered values are on the current split-adjusted
  basis (the same as the charts) and are stored as they are. Stored prices and payouts are split-adjusted, so a split
  correction rescales the history: every price (open, high, low, close, average) and payout before a date is multiplied by
  the undone split's ratio and divided by the applied split's ratio (adding a split divides the rows before its date,
  deleting it multiplies them back, a new ratio rescales by new/old, a moved date only changes the rows between the two
  dates). This is the same rule as `IncrementalHistoryUpdater.AdjustStoredHistoryForNewSplit`, implemented separately in
  `DataCorrectionApplier` so the automatic-update code stays untouched. `SecurityHistoryValidator` checks the corrected
  history before it is saved. `PriceHistoryLastDataPointDate` is not changed by corrections.
- **Stale requests:** each revision stores its base data: the stored data point it was made against (revision 1: the
  original). Approval fails with 409 if the stored data point differs from the approved revision's base (for example
  after a split rescaled it), no longer exists, or a data point to add or a moved date's target is stored by now; the
  details report this per revision (`problem`) for pending requests. To make a stale request approvable, a reviewer (or
  the requester) adds a revision: it is based on the current stored values.
- **Double approvals and automatic updates:** approval holds the same in-process per-security lock as
  `SecurityManager.UpdateSecurityAsync` (`ISecurityUpdateLock`), and inside the transaction an update lock on the
  security row (`SecurityRowLock`, `UPDLOCK`), which the automatic update (`SecurityRepository.UpdateSecurityAsync`) now
  takes as well. A second approval of the same request waits, then finds it no longer pending (409); a concurrent reject
  or withdrawal is caught by the request's `RowVersion` (409). The correction is therefore applied at most once.
- **Caches:** after the commit, all cache entries of the security are removed by its tag (`Tag.Security(id)`: full,
  total return and basic entries). Watchlists and their previous close are queried live (ordered by date, so inserted or
  moved days are handled); live prices are not derived from the stored history.
- **Notifications:** `UpdateSummary` returns `updatedOwnRequestIds` (the caller's own requests with activity by others
  since they last viewed them; upvotes don't count) and, for reviewers only, `unseenPendingRequestIds` (pending requests
  of other users that the reviewer has never viewed). `notificationCount` is the sum. Viewing a request (`MarkSeen`)
  clears both.

- **Message length:** `DataCorrection:MaxMessageLength` in `appsettings.json` (default 1000, allowed 1–4000; validated at
  startup) limits messages, closing messages and rejection reasons. The length is counted after trimming.
- **Snapshots:** the original data point is copied from the stored market data when the request is opened; it and each
  revision's proposed data are stored as copied columns, never as references to the live market data rows.
- **Concurrency:** revisions, the fix candidate and decisions (approve, reject, withdraw) update the request row and are
  checked against its `RowVersion` (SQL Server rowversion); they fail with 409 Conflict if someone else saved such a change
  in between. Messages and upvotes never update the request row: a message only inserts its row and moves the activity
  fields (stored separately in `SecurityDataCorrectionActivities`, only ever forward) while holding an update lock on the
  request row, so it cannot slip in after a decision closed the request. Posting a message therefore never conflicts and
  never makes a concurrent change fail. Messages are ordered by the server's UTC arrival time (`CreatedAt`, then `Id`).
- **Deleting a user:** SQL Server does not allow several cascade paths from `AspNetUsers` to the correction tables, so the
  foreign keys do not cascade. Before deleting a user, call `IDataCorrectionRepository.DeleteUserDataAsync(userId)` in the
  same transaction as the deletion. It removes the user's messages, upvotes and view records, and sets their user Id to
  NULL on requests and revisions, which are kept and shown as by a deleted user. There is no user-deletion flow in the
  API yet; whoever adds one must call this operation. Deleting a user with SQL needs the same steps.

## TODO:

Add overview over backend architecture, important endpoints, setup, database layout, etc.

