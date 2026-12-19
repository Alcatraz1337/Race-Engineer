# CLAUDE.md

This file provides guidance to Claude Code (claude.ai/code) when working with code in this repository.

RaceEngineer is a Windows-only .NET 10 "radio race engineer" for Forza Motorsport (2023): it reads FM8 UDP telemetry,
compares each lap with the previous lap and the personal best corner by corner, and speaks one or two fixes through a
team-radio-style voice plus a transparent WPF overlay and live HUD. README.md is the user-facing reference (config keys,
hotkeys, data folder); design docs are in `docs/design/` and `docs/superpowers/specs|plans/`.

## Commands

```powershell
dotnet build                                   # whole solution
dotnet test                                    # xUnit: unit tests + end-to-end on a synthetic track
dotnet test --filter "FullyQualifiedName~CoachingTests"          # one test class
dotnet test --filter "FullyQualifiedName~CoachingTests.SomeTest" # one test

dotnet publish src/RaceEngineer.App -c Release -o publish/app  # tray app -> RaceEngineer.exe
dotnet publish src/RaceEngineer.Cli -c Release -o publish/app  # CLI -> re.exe
.\installer\build-installer.ps1               # tests + self-contained publish + Inno Setup installer
```

Exercising the pipeline without the game (via `re.exe`):

- `re.exe simulate --laps 6 --speed 4` — synthetic track sent to UDP 5300; a running tray app reacts as if FM8 were live.
- `re.exe replay <file.rerc> --coach [--ai] [--tts] [--db]` — re-run a recorded session through analysis + coach.
  Uses a temp DB unless `--db`, so real personal bests are untouched. This is the way to tune `Analysis`/`Scheduler`
  thresholds against real data (recordings live in `%LOCALAPPDATA%\RaceEngineer\recordings`).
- `re.exe say "<text>"` — hear a line through TTS + radio effect. Other verbs: `listen`, `record`, `set-key`, `test-ai`,
  `download-tts`.

The version lives only in `Directory.Build.props` (also the installer version). Keep `AppId` in
`installer/RaceEngineer.iss` unchanged between releases.

## Architecture

Project layering (tests reference only Core and Forza, which target plain `net10.0`; App/Cli/Speech are
`net10.0-windows`, x64):

- **Core** — game-agnostic. `EngineerSession` is the whole engine: `IDataSource` frames → `LapRecorder` (laps) →
  `LapCoordinator`/`LapAnalyzer` (reference lap, corner map, per-corner deltas) → `ICoach` → `AnnouncementScheduler` →
  `ISpeaker`, plus `StrategyMonitor` (fuel/tyres) and an immutable `OverlayState` published via `StateChanged`.
  Front-ends only supply a data source, store, coach and speaker and subscribe to events (`FrameReceived` fires on the
  receive thread at packet rate — keep handlers cheap).
- **Forza** — FM8 packet parsing (`ForzaPacketParser`), mapping to the neutral `TelemetryFrame` (`ForzaFrameMapper`),
  and `ForzaMotorsportSource : IDataSource`. `ForzaPacketWriter` exists for the simulator and tests. Adding another game
  (ACC, AC EVO) means a new `IDataSource` adapter only.
- **Speech** — Kokoro TTS via sherpa-onnx (CPU) with Windows SAPI fallback, model download. The radio effect itself
  (`RadioEffect`) is in Core so it can be unit-tested.
- **App** — WPF + WinForms tray app. `EngineHost` owns config load/reload and session lifecycle; `DeferredSpeaker`
  lets the session start before the Kokoro model finishes loading. `OverlayWindow` (post-lap summary) and `Hud/`
  (live G meter, shift lights/input trace, tyres) are separate windows fed from session events.
- **Cli** — `re.exe`, the same `EngineerSession` wired for listen/record/replay/simulate.

Key design rules that span files:

- **Position comes only from world coordinates.** Each point of a lap is projected onto the reference lap's path
  (`TrackProjector`/`TrackLocator`); steering input is never used for position. Corners are detected on the reference
  lap (braking/lift + following speed dip) and stored per car + track + class/PI (`ComboKey`) in SQLite
  (`ReferenceStore`), then matched by coordinates.
- **Lap validity is heuristic** — FM8 doesn't flag invalid laps; rewinds, pauses, teleports and wrong distance discard
  a lap. A race's standing-start lap is announced but never becomes the reference.
- **Coach output is validated.** `AiCoach` (via `AiClient`: Chat Completions, Responses or Anthropic Messages) only gets numbers for the top gain/loss corners; replies
  must mention only corners/numbers from the data, be English, ≤140 chars. `FallbackCoach` falls back to `RuleCoach`
  on validation failure, timeout or no network — the app must work fully offline.
- **Announcement timing**: calls only play on a straight with room for the estimated audio length before the next
  braking point; at most one coach call per lap, warnings first, stale calls dropped. Text goes through `SpeechText`/
  `NumberWords` so TTS never drops words (units, numbers).
- Config is `%LOCALAPPDATA%\RaceEngineer\config.json` (`EngineerConfig`; paths in `AppPaths`). The AI key is stored
  DPAPI-encrypted; `AI_GATEWAY_API_KEY` env var overrides it.
- Tests disable file logging via a module initializer (`TestSetup.cs`); `ForzaPacketBuilder` builds raw FM8 packets
  for parser/mapper tests and `SyntheticTrack` drives the end-to-end session tests.
