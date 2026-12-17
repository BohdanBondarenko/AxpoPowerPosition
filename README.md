# Power Position

A .NET 10 worker service that writes the day-ahead power position for traders to a CSV file. It runs an extract on start and then every X minutes.

- The challenge requirements are in [docs/challenge.md](docs/challenge.md).
- The design decisions and their reasons are in [docs/design-decisions.md](docs/design-decisions.md).

## How one extract works

```mermaid
flowchart LR
    T["ExtractScheduler<br/>on start, then every X min"] -->|"not awaited"| E["PositionExtractor.RunAsync"]
    E --> D["TradingDay.For<br/>which trading date"]
    D --> S["PowerServiceTradeSource<br/>GetTradesAsync"]
    S --> A["PositionAggregator<br/>sum per hour, London time"]
    A --> W["CsvPositionWriter<br/>PowerPosition_YYYYMMDD_HHMM.csv"]
    S -. "fails" .-> R["Retry loop in RunAsync<br/>pause 1 s → 10 s,<br/>until next extract is due"]
    W -. "fails" .-> R
    R -. "retry" .-> S
```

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
| R9 | Logging good enough for production support | `Program.cs` (console + daily file), log lines in `PositionExtractor` and `ExtractScheduler` | – |

The key lines carry `// R…` comments with the same numbers.

## Requirements

- .NET SDK 10
- Windows. `PowerService.dll` looks up the Windows time-zone id `GMT Standard Time`. Linux is not verified.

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
| First retry pause | – | `Retry:InitialDelay` | `00:00:01` |
| Longest retry pause | – | `Retry:MaxDelay` | `00:00:10` |
| Longest wait for trades | – | `Retry:AttemptTimeout` | `00:00:30` |

- The command line overrides `appsettings.json`.
- Relative paths (reports and logs) resolve against the app folder, not the working directory. So the app behaves the same from a shell or a scheduled task.
- Invalid settings stop the app at start, with a clear log message. This includes a missing value, an interval out of range, an output folder that cannot be created or written, a zero retry pause/timeout, and `MaxDelay < InitialDelay`.

## Output

- File name: `PowerPosition_YYYYMMDD_HHMM.csv`. The date and time are the London local time of the scheduled extract.
- A report is never overwritten. If the name is taken, the file gets a `_2`, `_3`, … suffix. This happens when 01:00–01:59 repeats on the day the clocks go back, after a restart within the same minute, or when the clock is set back.
- Content: a `Local Time,Volume` header, then one row per period of the trading day. The day starts at 23:00 London time on the previous day.
- DST days: on the day the clocks go forward there are 23 rows. On the day the clocks go back there are 25 rows, and `01:00` appears twice.
- Volumes are aggregated in `decimal` and written as plain decimals with `.` as the separator and up to 10 decimals, whatever the machine culture.

## Logs

- Logs always go to the console. They also go to `logs/power-position-YYYYMMDD.log` in the app folder; a new file starts each day, and 30 files are kept.
- Each extract writes one line with:
  - its scheduled time, in London time like the file name;
  - the trading date;
  - the number of trades;
  - the attempt number;
  - how long it took;
  - the file path.
- A failed attempt is logged as a warning. An extract that gives up is logged as an error.
- Logging is set up in `Program.cs`.

## Reliability

- `PowerService` fails on about 10% of calls. A failed attempt is retried, and the pause doubles from 1 s up to 10 s. A call with no answer after 30 s counts as failed.
- An extract gives up only when its next retry would pass the next scheduled extract.
- Extracts run independently. A slow or failing extract does not delay the next one.
- On stop, in-flight attempts are allowed to finish within the host shutdown timeout (30 s), while extracts waiting to retry stop immediately. The log says how many it waits for; if `All extracts finished` does not follow, they were cut off.
- Extracts missed while the app was not running (or the machine was asleep) are not created later.

## Manual checks

`PowerService.dll` reads the `SERVICE_MODE` environment variable:

```powershell
$env:SERVICE_MODE = "Error"   # every call fails: watch the retries and the give-up in the log
$env:SERVICE_MODE = "Test"    # 2 trades, volume = period number
```
