# Design decisions

Outcome of the design session held before implementation (2026-12-16).
The requirements are in [challenge.md](challenge.md); requirement numbers below (R1–R9) refer to its list.

Status of each decision:
- **Agreed**: discussed and confirmed explicitly.
- **Default**: the recommended option, taken without explicit discussion. Revisit if needed.

## Facts about PowerService.dll

Found by decompiling the assembly and calling it in a probe app. They drive several decisions below.

| Fact | Consequence |
|---|---|
| About 10% of calls throw `PowerServiceException("Error retrieving power volumes")`, before any delay | Retries are mandatory (R7) |
| Each call takes 0–5 s (`Thread.Sleep` in sync, `Task.Delay` in async) | Use the async method; do not block the scheduler |
| Every call returns new random data: 1–19 trades, volumes 0–1000 | Tests must not depend on the real service |
| Period count follows Europe/London DST: 23 on 2026-03-29, 25 on 2026-10-25, else 24. Only the date part of the argument is used | Local times must come from real time-zone conversion, not "23:00 + n hours" |
| One unsynchronised `System.Random` per `PowerService` instance | One instance must not be used by overlapping extracts |
| Uses the Windows time-zone id `GMT Standard Time` | Resolves on Windows and on Linux/macOS with ICU + tzdata; minimal no-ICU Linux containers fail in `PowerService.dll` |
| `SERVICE_MODE` env var: `Test` gives 2 deterministic trades (volume = period number), `Error` makes every call throw | Useful for manual checks |

## Decisions

| # | Topic | Decision | Status |
|---|---|---|---|
| D1 | Hosting | .NET Worker Service: Generic Host + `BackgroundService` + `PeriodicTimer`. No Quartz/Hangfire. Config file and command line come from the host for free (R5, R6). | Default |
| D2 | Solution structure | Two projects at the root: `PowerPosition.Worker` (organized into `Configuration/`, `Domain/`, `Services/`) and `PowerPosition.Tests`. Keeps everything easy to navigate without multi-project hopping. | Agreed |
| D3 | Trading date passed to `GetTrades` | The trading day that contains the extract time: local time ≥ 23:00 → tomorrow's date, otherwise today's. | Default |
| D4 | DST days | Write the real local time of each period: 25 rows with `01:00` twice in October, 23 rows without `01:00` in March. Computed via UTC: period n starts at (23:00 London on the previous day, in UTC) + (n−1) h, converted back to London time. | Default |
| D5 | Time in the file name | The scheduled tick time, not the moment the file is written. The trading date is fixed at tick time too. Files are written to a temp file and then renamed (atomic). On the autumn clocks-back day, the second `01:00–01:59` (GMT) pass gets a `_GMT` suffix (`PowerPosition_YYYYMMDD_HHMM_GMT.csv`) to distinguish it from the first BST pass. A report is never overwritten: a same-minute collision (restart in the same minute, clock set back) gets a `_2`, `_3` … suffix (up to 10 copies). | Default |
| D6 | Overlapping extracts | The scheduler does not await an extract before the next tick. Each extract is independent: own tick time, own `PowerService`, own data, own file name. No locks are needed because the shared singletons are stateless. On shutdown, in-flight attempts finish within the host shutdown timeout (30 s), while extracts waiting to retry stop immediately. | Agreed |
| D7 | Process restart | Extracts missed while the process was down are not caught up. An extract runs on start (R8). | Default |
| D8 | Logging | Serilog: console + rolling file. Set up in one place in `Program.cs`, before the host, so start-up errors are logged too. Every extract opens a logging scope with an `ExtractId` (`HH:mm:ss#<4-char id>` in London time, printed before the message for fast correlation across overlapping ticks and concurrent instances), `ExtractTime`, and `TradingDate`. Logs warnings for failed attempts (with exception type), overlapping extracts, duplicate copies (`_2`…), and temp-file cleanup failures; logs an error with full stack trace on give-up. | Default |
| D9 | Volume format | Aggregated in `decimal` (avoids floating-point drift across many trades) and formatted as fixed-point with up to 10 decimals (no exponent, no `-0`); `InvariantCulture`; comma separator; header `Local Time,Volume`. NaN, infinite, or out-of-range volumes are rejected. | Default |
| D10 | Tests | xUnit. Cover the README example, both DST days, the 23:00 boundary, file name, CSV format, retries, scheduler (start + every X min) with `FakeTimeProvider`. | Default |
| D11 | Target framework | `net10.0` (current LTS; SDK 10.0.400 is installed). | Default |
| D12 | Source control | Git, small commits with meaningful messages. Publish to GitHub only after explicit approval. | Default |
| D13 | Errors from PowerService | Retry the whole attempt (fetch, aggregate, write) with a pause that doubles from 1 s up to 10 s, until success, shutdown, or `retryDeadline = Min(nextExtractDue, extractTime + MaxRetryWindow)` (default `MaxRetryWindow = 1 min`, range 1 s – 24 h, keeping reports within the R6 `±1 min` tolerance even on long intervals). An attempt waits at most `AttemptTimeout` (default `1 min`, range 1 s – 1 h) so a hung call surfaces in logs instead of hanging silently; any late fault on an abandoned task is observed to avoid `UnobservedTaskException`. Plain loop, no Polly. Pauses, timeout, and retry window are configurable and validated (`MaxDelay >= InitialDelay`, `MaxRetryWindow > InitialDelay`). | Agreed |
| D14 | Sync or async API | `GetTradesAsync`. | Default |
| D15 | PowerService lifetime | `new PowerService()` inside `PowerServiceTradeSource` on every call, with a code comment that explains why (shared unsynchronised `Random`). Rejected: DI singleton (unsafe when extracts overlap), singleton + semaphore (serialises extracts), scope per extract (more wiring for the same result). | Agreed |
| D16 | Test doubles | Moq (4.20.72, a version without SponsorLink) for `ITradeSource` and `IPositionWriter`. | Agreed |
| D17 | Testing the adapter | Test only the mapping `ToTrade(PowerTrade)`, with data built by `PowerTrade.Create` and `SetVolume`. The real `PowerService` call is not tested (slow and random). | Default |

## Why retry until the next extract is due

R7 says a scheduled extract must not be missed, and PowerService fails on about 10% of calls. So each extract retries. The question is for how long.

| Option | For | Against |
|---|---|---|
| Retry forever | No report is ever lost | During a long outage the open extracts pile up (12 per hour at a 5-minute interval). When the service recovers, the report named `_1000` holds data from 11:00, so its name is wrong. |
| Fixed number of attempts (e.g. 5) | Easiest to explain and test | An outage longer than about 20 s loses the report, although there was still time before the next extract. |
| **Until the next extract is due (chosen)** | Uses all the useful time. At most 2 extracts are open at once. The data in a report is at most one interval late. | The idea needs this explanation; it is not obvious from the code alone. |

```
10:00 ──✗──✗──✓  PowerPosition_..._1000.csv                  (usual case: 1–2 retries)
10:00 ──✗──✗──✗── … ──✗|10:05  gives up, no _1000 file, ERROR in the log
                        10:05 ──✓  PowerPosition_..._1005.csv (newer data)
```

Once the next extract is due, retrying the old one has no value, because the next report has newer data. Giving up earlier loses a report that could still be produced.

Limit: an outage longer than one interval loses reports with any bounded policy. Only "retry forever" avoids that, and its reports hold data that does not match their name.

In the code the effective limit is `retryDeadline = Min(nextExtractDue, extractTime + MaxRetryWindow)` (`PositionExtractor.RunAsync`), where `MaxRetryWindow` defaults to `00:01:00` so reports on long intervals (e.g., 60 min) stay within the R6 `±1 min` tolerance and do not silently carry much later data under an earlier filename.

## Solution structure

```
AxpoPowerPosition/
├─ lib/PowerService.dll
├─ docs/challenge.md, docs/design-decisions.md, docs/architecture.svg, docs/file-writing-flow.svg
├─ PowerPosition.Worker/
│  ├─ Program.cs                     working folder, Serilog, host
│  ├─ ServiceCollectionExtensions.cs options validation and DI registration
│  ├─ appsettings.json
│  ├─ Configuration/
│  │  ├─ ExtractOptions.cs           output folder, interval; validated on start
│  │  ├─ RetryOptions.cs             backoff pauses, AttemptTimeout (1 m), MaxRetryWindow (1 m); validated on start
│  │  └─ OutputFolderValidator.cs    output folder can be created and written
│  ├─ Domain/                        pure business rules (no PowerService.dll, files or host)
│  │  ├─ Models.cs                   Trade, TradePeriod, HourlyPosition
│  │  ├─ TradingDay.cs               trading date for a moment + local time of each period
│  │  └─ PositionAggregator.cs       exact decimal sum per period
│  └─ Services/
│     ├─ ExtractScheduler.cs         BackgroundService: run on start, then every X minutes
│     ├─ PositionExtractor.cs        one extract: date → trades (with retries) → aggregate → write
│     ├─ PowerServiceTradeSource.cs  ITradeSource + adapter over PowerService.dll
│     └─ CsvPositionWriter.cs        IPositionWriter + file name, CSV format, atomic write
└─ PowerPosition.Tests/
```

Why a single Worker project with folders: for ~500 lines of code, keeping `Domain/`, `Configuration/`, and `Services/` in one project avoids bouncing across projects while still keeping business rules clean and fast to test.

## Known limits

- Missed extracts during downtime are not recovered (D7).
- If every retry fails until the next tick, that extract has no file; the failure is logged as an error.
- `PowerService.dll` looks up the Windows time-zone id `GMT Standard Time`, which requires ICU + tzdata on Linux/macOS (not verified on Linux).
- After sleep or hibernation the timer does not catch up the ticks it missed (same as D7).
- D3 is one reading of "day-ahead": until 23:00 the report is for today's trading day. If reviewers expect tomorrow's date at all times, only `TradingDay.For` changes.
- `TradingDay.London` prefers IANA `Europe/London` and falls back to `GMT Standard Time`, so domain logic and unit tests work with or without ICU on Windows, Linux, and macOS.
- A temp file left by a process killed mid-write stays in the output folder (it ends in `.tmp`, so `*.csv` readers ignore it).

## Review follow-up

An independent review against the challenge found issues. These are fixed:
- report overwrite on the clocks-back day;
- silent logs when started from another folder;
- no early check of the output folder;
- the time-zone lookup without ICU (`Europe/London` with `GMT Standard Time` fallback);
- extracts cancelled on shutdown;
- scientific notation and `-0` in volumes;
- logs mixing time zones;
- a log file locked by a second instance.

## Simplification & hardening

- Consolidated `PowerPosition.Core` and `PowerPosition.Worker` into a single root-level `PowerPosition.Worker` project with `Configuration/`, `Domain/`, and `Services/` folders (and `PowerPosition.Tests` at the root).
- Flattened `PositionExtractor.RunAsync` to a top-to-bottom retry loop calling `ExtractOnceAsync`.
- Passed `stoppingToken` so shutdown cancels waiting retries immediately while letting an active fetch/write attempt finish cleanly.
- Switched volume accumulation in `PositionAggregator` to `decimal` to eliminate floating-point drift across large trade counts.
- Validated `MaxDelay >= InitialDelay` in `RetryOptions`.
- Guarded `File.Delete(tempPath)` in `CsvPositionWriter`'s `finally` block so cleanup failures never mask the real write or rename exception.
- Added SVG diagrams ([architecture.svg](architecture.svg) and [file-writing-flow.svg](file-writing-flow.svg)) to `README.md` and trimmed noisy/requirement-tag comments from code.
- Added `ExtractId` (`HH:mm:ss#<4-char id>`) correlation prefix before log messages and warnings for duplicate copies, extract overlap, temp cleanup failures, and retry exception types.
- Added configurable `Retry:MaxRetryWindow` (default `00:01:00`, max `1.00:00:00` / 24 h) and set `Retry:AttemptTimeout` to `00:01:00` (max `01:00:00`), bounding retries by `Min(nextExtractDue, extractTime + MaxRetryWindow)`, validating `MaxRetryWindow > InitialDelay`, and observing late faults on timed-out calls.
