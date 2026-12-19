# Race Strategist Round 2 Implementation Plan

> **For agentic workers:** REQUIRED SUB-SKILL: Use superpowers:subagent-driven-development or superpowers:executing-plans to implement this plan task-by-task. Steps use checkbox (`- [ ]`) syntax for tracking.

**Goal:** Make the strategist useful in a real race: a race length that stays set, a race-start hotkey, calls during
the lap (tyre wear, heat, fuel, position), position calls that take turns, a coach-calls setting, and correct plurals.

**Architecture:** All rules stay in `RaceEngineer.Core/Strategy`. A new `LiveWatch` checks tyre wear, sustained heat
and fuel about every 5 s of racing frames; `PositionWatch` gains an immediate path for big changes and a 2-lap
cadence for small ones. `RaceStrategist.OnFrame` now returns live calls as well as an ended session, and enforces a
per-lap budget of 2 strategy calls across mid-lap and end-of-lap calls. `EngineerSession` gains `SetRaceLaps`,
`MarkRaceStart` and a coach mode filter; the App gains a race-start hotkey, a coach-calls tray submenu and the
race lap on the overlay.

**Tech Stack:** .NET 10, C#, xUnit, WPF/WinForms (App).

**Spec:** `docs/superpowers/specs/2026-12-19-race-strategist-design.md`, section "Round 2 (after the first real race,
2026-12-19)". Earlier sections still bind where Round 2 doesn't change them.

## Global Constraints

- Core and Forza target plain `net10.0`; tests reference only Core and Forza. Nothing Windows-only goes into Core.
- Rules decide every live call and its wording. Everything works with the AI off and no network.
- All spoken text goes through `SpeechText` (speakers already apply `SpeechText.ForSpeech`). Corners are written `T5`.
- Never say anything about rivals, gaps, weather or compounds.
- Radio budget (replaces the one-call rule): at most **2 strategy calls per lap**, mid-lap and end-of-lap combined.
  Warnings are uncapped. The radio check, race-length/race-start confirmations and the debrief don't count.
- Every spoken lap count uses the singular for 1: "1 lap", never "1 laps".
- New config defaults, exactly: `Strategy.RaceStartHotkey "Ctrl+Shift+F12"`, `Strategy.TireWearWarnings [0.5, 0.7]`,
  `Coach.Mode "on"` (`on` | `big` | `off`), `Coach.BigLossSeconds 0.5`. Existing defaults are unchanged.
- Live check cadence: about every **5 s** of frame time. Sustained heat: an axle's mean temperature above
  `Hud.TyreHot` for **20 s** within one lap. Fuel thresholds: **5** and **2** laps left. Wear thresholds come from
  `Strategy.TireWearWarnings`; the limit is `Strategy.TyreLimit`.
- `Strategy.Enabled = false` turns off all live strategy calls (mid-lap included), the radio check, confirmations,
  the automatic debrief and the overlay row. The lap-end low-fuel warning (`StrategyMonitor`) stays on.
- FM8 lap numbers are 0-based: laps completed after a lap = `trace.LapNumber + 1`. Spoken lap numbers are 1-based.
- Commit by explicit path only. The version in `Directory.Build.props` is not changed.

## Review Focus

- **A rewind across a wear or fuel threshold** (wear/fuel jumps back) must not repeat or flip a threshold call. →
  Task 2 test `Rewind_does_not_repeat_threshold_calls`.
- **Race-start pressed mid-race while driving** must not count the lap in progress as a race lap. → Task 1 test
  `Race_start_while_moving_counts_from_next_line`.
- **Position bouncing between two places every few seconds** (side-by-side battle) must not call every swap. →
  Task 3 test `Battling_for_one_place_is_not_called_every_swap`.
- **Coach mode `off` with an AI key set** must not call the AI at all. → Task 4 test `Coach_off_requests_no_advice`.
- **Frames with no tyre wear, temperature or fuel** (null fields) must not throw or call. → Task 2 test
  `Frames_without_tyre_or_fuel_data_are_silent`.

---

## File Structure

| File | Responsibility |
|---|---|
| `src/RaceEngineer.Core/Strategy/StrategySettings.cs` | `RaceStartHotkey`, `TireWearWarnings` default |
| `src/RaceEngineer.Core/Strategy/LiveWatch.cs` (new) | Mid-lap wear thresholds, sustained heat, fuel thresholds |
| `src/RaceEngineer.Core/Strategy/PositionWatch.cs` | Immediate path for ≥2 places, 2-lap cadence for single places |
| `src/RaceEngineer.Core/Strategy/StrategyMonitor.cs` | Lap-end wear warnings removed (moved to `LiveWatch`) |
| `src/RaceEngineer.Core/Strategy/RaceStrategist.cs` | Race length kept, race start, frame calls, 2-call budget, plurals, snapshot race lap |
| `src/RaceEngineer.Core/Coaching/CoachSettings.cs` (new) | `Mode`, `BigLossSeconds`, `ShouldSpeak` rule |
| `src/RaceEngineer.Core/EngineerConfig.cs` | `Coach` section |
| `src/RaceEngineer.Core/EngineerSession.cs` | Frame calls, `SetRaceLaps`, `MarkRaceStart`, coach mode |
| `src/RaceEngineer.Core/Settings/SettingsSchema.cs` | New fields |
| `src/RaceEngineer.App/*` | Race-start hotkey, coach tray submenu, race lap on overlay, `SetRaceLaps` |
| `README.md` | New keys, hotkey, coach setting |

---

### Task 1: Race length kept, race start, plurals

**Files:**
- Modify: `src/RaceEngineer.Core/Strategy/StrategySettings.cs`, `src/RaceEngineer.Core/Strategy/RaceStrategist.cs`,
  `src/RaceEngineer.Core/EngineerSession.cs`
- Test: `tests/RaceEngineer.Tests/StrategistTests.cs` (RaceStrategistTests), `tests/RaceEngineer.Tests/SessionTests.cs`

**Interfaces:**
- Produces:
  - `StrategySettings.RaceStartHotkey` (`string`, default `"Ctrl+Shift+F12"`).
  - `RaceStrategist.RaceLaps` is never cleared by a combo change or a race-clock reset; only the setter changes it
    (`_raceLapsUsed` is removed).
  - `JsonObject? RaceStrategist.MarkRaceStart(bool moving)`: ends the session (returns its debrief input under the same
    rule as a session end, else null) and starts race lap counting. `moving == false` (grid): the lap in progress
    counts as race lap 1. `moving == true`: the lap in progress is not counted; counting starts at the next line.
  - `int? RaceStrategist.RaceLapsCompleted`: laps completed since the mark, or null when no mark was made.
  - Pit-window maths uses `RaceLapsCompleted ?? lap.Trace.LapNumber + 1` as laps completed.
  - `StrategySnapshot` gains two trailing members with defaults: `int? RaceLap = null` (the lap being driven, 1-based:
    `(RaceLapsCompleted ?? lapsCompleted) + 1`, capped at `RaceLaps`) and `int? RaceLaps = null`.
  - `void EngineerSession.SetRaceLaps(int? laps)`: sets `RaceLaps` and, when strategy is enabled, speaks
    `"Race length {n} laps."` / `"Race length 1 lap."` / `"Race length cleared."` (kind `"race-length"`, not budgeted,
    max age 20 s). The `RaceLaps` property stays (silent) for the CLI and tests.
  - `void EngineerSession.MarkRaceStart()`: calls `MarkRaceStart(moving: last speed ≥ 5 km/h)`, publishes any ended
    session's debrief shown-not-spoken (as on a session end), and speaks `"Race start, {n} laps."` or
    `"Race start, race length not set."` (kind `"race-start"`, not budgeted).
- Plurals: the radio check says "fuel for 1 lap" and "about 1 lap left in them".

- [ ] **Step 1: Write failing tests** in RaceStrategistTests:
  - `Race_laps_survive_combo_change`: set `RaceLaps = 15`, complete a lap in combo A, feed a frame of combo B → still 15.
    Delete or rewrite `Race_laps_set_in_lobby_survive_first_combo_change` and any test asserting a clear on combo change.
  - `Race_start_on_grid_counts_lap_in_progress`: `MarkRaceStart(moving: false)`, complete a StandingStart lap →
    `RaceLapsCompleted == 1`.
  - `Race_start_while_moving_counts_from_next_line`: on game lap 5, `MarkRaceStart(moving: true)`, complete that lap →
    `RaceLapsCompleted == 0`; complete one more → `1`.
  - `Pit_window_counts_from_race_start`: `RaceLaps = 15`, mark on grid, wear data as in the existing pit-window test →
    the box lap text uses laps since the mark (game lap numbers offset by 3 give the same call as without offset).
  - `Radio_check_says_one_lap`: fuel for 1.x laps → text contains "fuel for 1 lap," and not "1 laps".
  - `Snapshot_has_race_lap`: `RaceLaps = 15`, 3 laps completed → `Snapshot().RaceLap == 4`, `RaceLaps == 15`.
  In SessionTests: `Set_race_laps_confirms_on_radio` (spoken text "Race length 15 laps."), and
  `Race_start_confirms_and_shows_old_debrief_unspoken` (≥ DebriefMinLaps clean laps, then `MarkRaceStart()` →
  `State.Debrief` set, no "debrief" utterance, a "race-start" utterance "Race start, 15 laps.").
- [ ] **Step 2: Run** `dotnet test --filter "FullyQualifiedName~RaceStrategistTests|FullyQualifiedName~SessionTests"`. Expected: the new tests FAIL.
- [ ] **Step 3: Implement** per the Interfaces block.
- [ ] **Step 4: Run** the same filter, then `dotnet test`. Expected: PASS.
- [ ] **Step 5: Commit** `feat(strategy): race length stays set, race start mark, singular laps`.

### Task 2: Calls during the lap (LiveWatch) and the 2-call budget

**Files:**
- Create: `src/RaceEngineer.Core/Strategy/LiveWatch.cs`
- Modify: `src/RaceEngineer.Core/Strategy/StrategySettings.cs`, `StrategyMonitor.cs`, `RaceStrategist.cs`,
  `src/RaceEngineer.Core/EngineerSession.cs`
- Test: `tests/RaceEngineer.Tests/StrategistTests.cs` (new `LiveWatchTests` class), `SessionTests.cs`

**Interfaces:**
- Consumes: `RaceStrategist` from Task 1.
- Produces:
  - `public sealed record LiveCall(string Text, bool Warning, string Key);`
  - `public sealed class LiveWatch(StrategySettings s, float tyreHotC)` with
    `IReadOnlyList<LiveCall> OnFrame(TelemetryFrame f, float? fuelLapsRemaining)` (checks at most once per 5 s of
    `TimestampMs`; heat time accumulates on every frame), `void OnLapCompleted()` (resets per-lap heat time),
    `void NewStint()` (re-arms everything), `void Reset()`.
  - Rules, each once per stint:
    - Wear: for each threshold in `TireWearWarnings` crossed by the worst tyre: if both tyres of that axle are at or
      over it → `"Rears at 50 percent."` / `"Fronts at 70 percent."`, else `"Rear-left at 50 percent."`. At
      `TyreLimit`: warning `"Rear-left at the limit, box soon."` (`Warning = true`).
    - Heat: an axle whose mean of its two `TireTempC` is above `tyreHotC` for 20 s within the current lap →
      `"Fronts running hot."` / `"Rears running hot."`; re-armed after a full lap with under 5 s hot on that axle.
    - Fuel: `fuelLapsRemaining` crossing below 5, then below 2 → `"Fuel for 5 laps."`, `"Fuel for 2 laps."`.
    - A value that moves back up (rewind, pit) never re-fires a threshold already called this stint.
  - `StrategySettings.TireWearWarnings` default becomes `[0.5f, 0.7f]`; `StrategyMonitor` no longer emits wear
    warnings (fuel warnings unchanged). `RaceStrategist` drops its lap-end `"fuel"` projection candidate (the live
    fuel thresholds replace it); the lap-end `"tyre"` projection candidate stays.
  - `public sealed record FrameCalls(JsonObject? EndedSession, IReadOnlyList<string> Warnings, string? StrategyCall);`
    `RaceStrategist.OnFrame` returns `FrameCalls` (replacing `JsonObject?`). Live non-warning calls and mid-lap
    position calls (Task 3) count against `MaxStrategyCallsPerLap = 2`; the lap-end pick also needs budget; the
    count resets after each completed lap. When several live calls are due, take the best rank (pit/tyre/fuel/heat
    rank 0, position rank 1) and keep the rest for the next check.
  - `EngineerSession.OnFrame` enqueues `FrameCalls.Warnings` like lap warnings and `StrategyCall` through
    `EnqueueStrategy(text, "strategy-live", LapMaxAge())`.
  - `StintTracker`'s new stint calls `LiveWatch.NewStint()` (via the strategist's `NewStint`).

- [ ] **Step 1: Write failing tests** (`LiveWatchTests`), frames built with explicit `TimestampMs`:
  - `Wear_threshold_names_the_axle`: both rears go 0.48 → 0.52 → one call "Rears at 50 percent."
  - `Wear_threshold_names_one_tyre`: only rear-left crosses 0.5 → "Rear-left at 50 percent."
  - `Wear_limit_is_a_warning`: worst tyre reaches 0.85 → `Warning == true`, text "… at the limit, box soon."
  - `Sustained_heat_calls_once`: front mean 110 °C (hot 105) for 25 s → one "Fronts running hot."; another 25 s the
    same lap → nothing.
  - `Brief_heat_is_silent`: 110 °C for 10 s → nothing.
  - `Fuel_thresholds_call_five_then_two`: fuel laps 5.4 → 4.9 → 2.1 → 1.9 → "Fuel for 5 laps." then "Fuel for 2 laps."
  - `Checks_run_every_five_seconds`: a threshold crossed at t=1 s is called at the first check at or after t=5 s, not before.
  - `Rewind_does_not_repeat_threshold_calls`: wear 0.52 (called) → 0.48 → 0.52 → no second call.
  - `New_stint_rearms_thresholds`: after `NewStint()`, crossing 0.5 again calls again.
  - `Frames_without_tyre_or_fuel_data_are_silent`: null `TireWear`, null fuel laps → no calls, no exception.
  RaceStrategistTests: `Two_strategy_calls_per_lap_at_most` (two live calls mid-lap use the budget → the lap-end pick
  is null that lap; next lap it's allowed again), `Monitor_no_longer_warns_on_wear` (StrategyMonitor lap with 0.75 wear
  → no warning).
  SessionTests: `Live_wear_call_is_spoken_mid_lap` (sim with wear rising past 0.5 mid-lap → a "strategy-live"
  utterance before the lap completes).
- [ ] **Step 2: Run** `dotnet test --filter "FullyQualifiedName~LiveWatchTests|FullyQualifiedName~RaceStrategistTests|FullyQualifiedName~SessionTests"`. Expected: FAIL.
- [ ] **Step 3: Implement** per the Interfaces block.
- [ ] **Step 4: Run** the filter, then `dotnet test`. Expected: PASS.
- [ ] **Step 5: Commit** `feat(strategy): tyre wear, heat and fuel calls during the lap`.

### Task 3: Position calls take turns

**Files:**
- Modify: `src/RaceEngineer.Core/Strategy/PositionWatch.cs`, `RaceStrategist.cs`
- Test: `tests/RaceEngineer.Tests/StrategistTests.cs` (PositionWatchTests, RaceStrategistTests)

**Interfaces:**
- Consumes: `FrameCalls` and the budget from Task 2.
- Produces:
  - `PositionWatch` keeps `Announced` (`int?`, the last position spoken; set by the first settled position).
  - `string? PositionWatch.TakeImmediate()`: after a settled change, when `|Position - Announced| >= 2` →
    `"Up {n}, P{p}."` / `"Down {n}, P{p}."` and `Announced = Position`; else null. Polled by the strategist on its
    live check.
  - `OnLapCompleted` returns a line only when the net change since `Announced` is non-zero **and** at least 2 laps
    have completed since the last position line (the standing-start line is always allowed and keeps its wording).
    Wording for single places: `"Up 1, P{p}."` / `"Down 1, P{p}."`; the existing loss-cause lines ("Lost P{x} at
    T{n}, that cost you." / "P{p}, clean lap, they're just quicker.") still apply when the net is a loss.
  - Pit, tyre, fuel and heat candidates outrank position everywhere (position rank 1, they rank 0).
- [ ] **Step 1: Write failing tests:**
  - `Two_places_called_at_once`: settled 8 → 6 mid-lap → `TakeImmediate()` returns "Up 2, P6."
  - `Single_place_waits_two_laps`: 8 → 7 on lap 1 → lap-end null; lap 2 complete → "Up 1, P7."
  - `Single_places_add_up`: 8 → 7 (lap 1), 7 → 6 (lap 2) → lap 2 line "Up 2, P6." (net since announced).
  - `Battling_for_one_place_is_not_called_every_swap`: 5 ↔ 6 settled swaps every 4 s over 3 laps → at most one line
    per 2 laps, and none when it ends where it was announced.
  - `Standing_start_line_unchanged`: existing "P10 after lap one, gained 3." still produced.
  - Update existing PositionWatch tests that expect a line every lap.
- [ ] **Step 2: Run** `dotnet test --filter "FullyQualifiedName~PositionWatchTests|FullyQualifiedName~RaceStrategistTests"`. Expected: FAIL.
- [ ] **Step 3: Implement.**
- [ ] **Step 4: Run** the filter, then `dotnet test`. Expected: PASS.
- [ ] **Step 5: Commit** `feat(strategy): position calls take turns`.

### Task 4: Coach calls setting (Core)

**Files:**
- Create: `src/RaceEngineer.Core/Coaching/CoachSettings.cs`
- Modify: `src/RaceEngineer.Core/EngineerConfig.cs`, `src/RaceEngineer.Core/EngineerSession.cs`,
  `src/RaceEngineer.Core/Settings/SettingsSchema.cs`
- Test: `tests/RaceEngineer.Tests/CoachingTests.cs`, `SessionTests.cs`, `ConfigTests.cs`

**Interfaces:**
- Produces:
  - `public sealed record CoachSettings { string Mode = "on"; float BigLossSeconds = 0.5f; }` and
    `static bool CoachSettings.ShouldSpeak(CoachSettings c, LapReport r)`: `on` → true; `off` → false; `big` → true when
    `r.IsNewPersonalBest || r.IsFirstReference`, or the largest `TimeDelta` among `r.Primary?.Corners` is
    `>= BigLossSeconds`. Unknown modes behave as `on`.
  - `EngineerConfig.Coach` (`CoachSettings`, default `new()`), section name `Coach` in `config.json`.
  - `EngineerSession`: in `OnLap`, when mode is `off` no advice is requested (no AI call) and `State.Advice` is
    cleared; otherwise advice is requested and shown, but enqueued for speech only when `ShouldSpeak` is true.
  - Settings: a "Coach" group on the existing page that holds analysis/coach settings (or a new `coach` page if none
    fits): `Coach.Mode` as a choice field (`on`, `big`, `off`, labels "On", "Big mistakes only", "Off") and
    `Coach.BigLossSeconds` (unit s, min 0.1, max 3).
- [ ] **Step 1: Write failing tests:** `Should_speak_rules` (CoachingTests: on/off/big with a 0.6 s loss → true,
  0.3 s → false, new PB → true), `Coach_off_requests_no_advice` (SessionTests with a counting fake `ICoach` → 0 calls),
  `Coach_big_speaks_only_big_losses` (fake coach; small-loss lap → no "coach" utterance, advice still in `State`),
  `Coach_settings_declared` (ConfigTests: both keys declared with the labels above).
- [ ] **Step 2: Run** `dotnet test --filter "FullyQualifiedName~CoachingTests|FullyQualifiedName~SessionTests|FullyQualifiedName~ConfigTests"`. Expected: FAIL.
- [ ] **Step 3: Implement.**
- [ ] **Step 4: Run** the filter, then `dotnet test`. Expected: PASS.
- [ ] **Step 5: Commit** `feat(coach): coach calls setting (on, big mistakes only, off)`.

### Task 5: App — race-start hotkey, race length confirm, coach tray menu, overlay race lap, README

**Files:**
- Modify: `src/RaceEngineer.App/OverlayWindow.xaml.cs`, `App.xaml.cs`, `src/RaceEngineer.Core/Settings/SettingsSchema.cs`, `README.md`
- Test: `tests/RaceEngineer.Tests/ConfigTests.cs`

**Interfaces:**
- Consumes: `EngineerSession.SetRaceLaps`, `MarkRaceStart` (Task 1); `StrategySnapshot.RaceLap/RaceLaps` (Task 1);
  `EngineerConfig.Coach` (Task 4).
- Produces:
  - Hotkey id `HotkeyRaceStart = 4` registered from a `raceStartHotkey` constructor argument the same way as the
    radio check (null when `Strategy.Enabled` is false), event `RaceStartHotkeyPressed`, unregistered on close;
    `App` wires it to `Session?.MarkRaceStart()` and rebuilds windows when `Strategy.RaceStartHotkey` changes.
  - "Race length…" calls `Session.SetRaceLaps(...)` instead of setting the property.
  - Tray submenu "Coach calls" with checked items "On", "Big mistakes only", "Off" that save `Coach.Mode` to config
    and apply it (engine restart via the existing settings path is fine).
  - Overlay strategy row starts with `lap {RaceLap}/{RaceLaps}` when both are known (e.g. `lap 4/15 · P3 · …`).
  - Settings: `Strategy.RaceStartHotkey` as `FieldKind.Hotkey` with `NeedsWindowRebuild = true`.
  - README: race-start hotkey, Round 2 calls (mid-lap wear/heat/fuel, position turns, 2-call budget), coach setting,
    new config keys and the changed `TireWearWarnings` default.
- [ ] **Step 1: Failing test** in ConfigTests: `Race_start_hotkey_declared` (Hotkey kind, rebuild flag).
- [ ] **Step 2: Run** `dotnet test --filter "FullyQualifiedName~ConfigTests"`. Expected: FAIL.
- [ ] **Step 3: Implement** the schema field, then the App and README changes.
- [ ] **Step 4: Verify:** `dotnet build`, `dotnet test`, `dotnet publish src/RaceEngineer.App -c Release -o <temp dir>` (delete after). Expected: 0 errors, all PASS. Do not start the tray app.
- [ ] **Step 5: Commit** `feat(app): race-start hotkey, coach calls menu, race lap on overlay`.

### Task 6: Verify on the real race

- [ ] **Step 1:** Recreate the trimmed recording: `python -I C:/Users/L10yn/AppData/Local/Temp/claude/s/173393220614/scratchpad/trim.py "$LOCALAPPDATA/RaceEngineer/recordings/fm8-20261219-180113.rerc" <scratch>/race2860.rerc 2860`.
- [ ] **Step 2:** `dotnet run --project src/RaceEngineer.Cli -- replay <scratch>/race2860.rerc --strategy --race-laps 15`.
  Expected: a box call within the first 3 laps of the race; at least one tyre-wear threshold call ("… at 50 percent.");
  position lines on fewer than half of the laps; never more than 2 strategy lines between two lap lines.
- [ ] **Step 3:** If an expectation fails, fix the cause in the owning task's files with a test, then repeat Step 2.
