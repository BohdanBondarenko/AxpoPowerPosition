# Power Position

A .NET 10 worker service that writes the day-ahead power position for traders to a CSV file. It runs an extract on start and then every X minutes.

- The challenge requirements are in [docs/challenge.md](docs/challenge.md).
- The design decisions and their reasons are in [docs/design-decisions.md](docs/design-decisions.md).

## Architecture and extract workflow

![PowerPosition.Worker Architecture and Extract Workflow](docs/architecture.svg)

## Requirements → code

| # | Requirement (from the challenge) | Code | Tests |
|---|---|---|---|
| R1 | .NET in support, C# | `net10.0` in `Directory.Build.props` | – |
| R2 | Aggregate per hour in London local time; the day starts at 23:00 the day before | `TradingDay`, `PositionAggregator` | `TradingDayTests`, `PositionAggregatorTests` |
| R3 | CSV with `Local Time` (`HH:MM`) and `Volume`, header row | `CsvPositionWriter.Format` | `CsvPositionWriterTests` |
| R4 | File name `PowerPosition_YYYYMMDD_HHMM.csv`, local time of the extract | `CsvPositionWriter.FileName` | `CsvPositionWriterTests` |
| R5 | Output folder from the command line or a config file | `ExtractOptions.OutputFolder`, `OutputFolderValidator` | `HostConfigurationTests` |
| R6 | Extract every X minutes (±1 min), X from the command line or a config file | `ExtractScheduler`, `ExtractOptions.IntervalMinutes` | `ExtractSchedulerTests`, `HostConfigurationTests` |
| R7 | No scheduled extract may be missed | `ExtractScheduler` (extracts not awaited), `PositionExtractor.RunAsync`, `CsvPositionWriter` (never overwrite) | `ExtractSchedulerTests`, `PositionExtractorTests`, `CsvPositionWriterTests` |
| R8 | Extract on start, then every interval | `ExtractScheduler.ExecuteAsync` (`do … while`) | `ExtractSchedulerTests` |
| R9 | Logging good enough for production support | `Program.cs` (console + daily file), `[ExtractId]` & logs in `PositionExtractor`, `ExtractScheduler`, `CsvPositionWriter` | `CsvPositionWriterTests`, `ExtractSchedulerTests` |

## Requirements

- .NET SDK 10
- Windows, or Linux/macOS with ICU and tzdata installed (`PowerService.dll` looks up the Windows time-zone id `GMT Standard Time`; verified on Windows).

## Build and test

```powershell
dotnet build
dotnet test
```

## Run

```powershell
dotnet run --project PowerPosition.Worker -- --Extract:OutputFolder=C:\PowerPositions --Extract:IntervalMinutes=5
```

| Setting | Command line | `appsettings.json` | Default |
|---|---|---|---|
| Report folder | `--Extract:OutputFolder=<folder>` | `Extract:OutputFolder` | `output` |
| Interval, minutes (1–1440) | `--Extract:IntervalMinutes=<minutes>` | `Extract:IntervalMinutes` | `5` |
| First retry pause | `--Retry:InitialDelay=<hh:mm:ss>` | `Retry:InitialDelay` | `00:00:01` |
| Longest retry pause | `--Retry:MaxDelay=<hh:mm:ss>` | `Retry:MaxDelay` | `00:00:10` |
| Longest wait for trades (1 s – 1 h) | `--Retry:AttemptTimeout=<hh:mm:ss>` | `Retry:AttemptTimeout` | `00:01:00` |
| Max retry window (1 s – 24 h) | `--Retry:MaxRetryWindow=<hh:mm:ss>` | `Retry:MaxRetryWindow` | `00:01:00` |

- The command line overrides `appsettings.json`.
- Relative paths (reports and logs) resolve against the app folder, not the working directory. So the app behaves the same from a shell or a scheduled task.
- Invalid settings stop the app at start, with a clear log message. This includes a missing value, an interval out of range, an output folder that cannot be created or written, a retry pause/timeout/window out of range, `MaxDelay < InitialDelay`, and `MaxRetryWindow <= InitialDelay`.

## Output

![CsvPositionWriter Atomic Temp-File and Versioned Rename Flow](docs/file-writing-flow.svg)

- File name: `PowerPosition_YYYYMMDD_HHMM.csv`. The date and time are the London local time of the scheduled extract.
- On the autumn clocks-back day, the repeated `01:00–01:59` GMT hour uses a `_GMT` suffix (`PowerPosition_YYYYMMDD_HHMM_GMT.csv`) to distinguish it clearly from the first `01:00–01:59` BST pass.
- A report is never overwritten. If the exact target name already exists (e.g., restart within the same minute or clock step-back), the file gets a `_2`, `_3`, … suffix (up to 10 copies).
- Content: a `Local Time,Volume` header, then one row per period of the trading day. The day starts at 23:00 London time on the previous day.
- DST days: on the day the clocks go forward there are 23 rows. On the day the clocks go back there are 25 rows, and `01:00` appears twice.
- Volumes are aggregated in `decimal` and written as plain decimals with `.` as the separator and up to 10 decimals, whatever the machine culture.

## Logs

- Logs always go to the console. They also go to `logs/power-position-YYYYMMDD.log` in the app folder; a new file starts each day, and 30 files are kept.
- Every log line belonging to an extract is tagged with `[HH:mm:ss#<4-char id>]` right after the log level (e.g. `[WRN][13:45:01#70f1]`) — the scheduled London tick time plus a short correlation ID. This lets production support trace all retries, writer warnings, and the final result of one extract even when ticks overlap or two instances run at the same time.
- Each completed extract writes one `INF` line with its `ExtractId`, scheduled London time, trading date, trade count, period count, attempt number, duration, and file path.
- Warnings (`WRN`) are logged for failed attempts (including exception type and retry delay), overlapping extracts, duplicate copy suffixes (`_2`…), and failed temp-file cleanups. An extract that gives up logs an `ERR` with the full exception stack trace.
- Logging is set up in `Program.cs`.

## Reliability

- `PowerService` fails on about 10% of calls. A failed attempt is retried, and the pause doubles from 1 s up to 10 s. A call with no answer after `Retry:AttemptTimeout` (default `1 min`) counts as failed and logs an error/warning instead of hanging silently.
- An extract gives up when its next retry would pass the earlier of `Retry:MaxRetryWindow` (default `1 min`, keeping reports within the `±1 min` schedule tolerance even on long intervals) or the next scheduled extract.
- Extracts run independently. A slow or failing extract does not delay the next one.
- On stop, in-flight attempts are allowed to finish within the host shutdown timeout (30 s), while extracts waiting to retry stop immediately. The log says how many it waits for; if `All extracts finished` does not follow, they were cut off.
- Extracts missed while the app was not running (or the machine was asleep) are not created later.

## Manual checks

`PowerService.dll` reads the `SERVICE_MODE` environment variable:

```powershell
$env:SERVICE_MODE = "Error"   # every call fails: watch the retries and the give-up in the log
$env:SERVICE_MODE = "Test"    # 2 trades, volume = period number
```
