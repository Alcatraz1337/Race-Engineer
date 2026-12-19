# Race Strategist Implementation Plan

> **For agentic workers:** REQUIRED SUB-SKILL: Use superpowers:subagent-driven-development or superpowers:executing-plans to implement this plan task-by-task. Steps use checkbox (`- [ ]`) syntax for tracking.

**Goal:** Add a rule-based race strategist (pace trend and tyre fade, fuel/tyre projections and pit window, position
changes with a cause, radio check, wet-track warning) plus an AI-written session debrief with a rule fallback.

**Architecture:** Everything game-agnostic lives in `RaceEngineer.Core/Strategy`. Small pure analysers (pace,
projections) and watchers fed per frame (position, wet, stint stats) are composed by a `RaceStrategist` that wraps
the existing `StrategyMonitor`. `EngineerSession` feeds it frames, completed laps and lap reports, enqueues its
calls at a new `SpeechPriority.Strategy`, and runs the debrief through an `IDebriefer` (AI first, then rules), in
the same way as `FallbackCoach`. The Forza adapter is extended to read the whole FM8 packet.

**Tech Stack:** .NET 10, C#, xUnit, WPF/WinForms (App), existing `AiClient`.

**Spec:** `docs/superpowers/specs/2026-12-19-race-strategist-design.md`

## Global Constraints

- Core and Forza target plain `net10.0`. Tests reference only Core and Forza. Nothing Windows-only goes into Core.
- Rules decide every live call and its wording. The AI is used only for the debrief. Everything works with AI off and with no network.
- All spoken text goes through `SpeechText`/`NumberWords` like the existing lines. Corners are written `T5` in text.
- The strategist must never say anything about rivals, gaps, weather or compounds.
- Laps with problems (rewind, pause/gap, teleport, distance, no-time) or `Kind == Partial` never feed trends or projections. `StandingStart` laps are excluded from pace trends.
- Radio budget: at most one strategy call per completed lap, plus the coach's one call. Warnings are uncapped. The radio check and the debrief don't count.
- Config defaults, exactly: `PaceFadeSecondsPerLap 0.25`, `PaceMinLaps 4`, `ConsistencyWindowSeconds 0.25`, `TyreLimit 0.85`, `ProjectionWarnLaps 3`, `MistakeLossSeconds 0.3`, `PositionHoldSeconds 3`, `PuddleDepth 0.2`, `WetRepeatLaps 5`, `DebriefAfterSeconds 120`, `DebriefMinLaps 3`, `DebriefMaxChars 400`, `DebriefTimeoutSeconds 15`, `RadioCheckHotkey "Ctrl+Shift+F11"`, `Enabled true`.
- `Strategy.Enabled = false` turns off live strategy calls, the radio check, the automatic debrief and the overlay strategy row. The existing fuel/wear warnings stay on.
- FM8 lap numbers are 0-based: laps completed after a lap = `trace.LapNumber + 1`.
- The version in `Directory.Build.props` is not changed by this plan.

## Review Focus

- **Rewind or paused laps in the middle of a stint** must not cause a fade or consistency call. → Task 3 test `Unclean_laps_are_ignored_by_trend`.
- **Frames without the new fields** (FM7 311-byte packets, null slip/puddle/race time) must not throw or produce wet/slip calls. → Task 7 test `Frames_without_extended_fields_are_safe`.
- **Race length set in the middle of a race** gives a pit-window call on the next completed lap, using the stint so far. → Task 7 test `Race_length_set_mid_race_applies_next_lap`.
- **A pause shorter than 2 minutes** must not debrief or reset history, and racing continues in the same session. → Task 9 test `Short_pause_does_not_debrief`.
- **The AI debrief inventing a corner, or no key or network** must fall back to the rule debrief, with no exception reaching the session. → Task 8 tests `Ai_reply_with_unknown_corner_falls_back` and `No_key_uses_rules`.

---

## File Structure

| File | Responsibility |
|---|---|
| `src/RaceEngineer.Forza/ForzaPacket.cs`, `ForzaPacketParser.cs`, `ForzaPacketWriter.cs`, `ForzaFrameMapper.cs` | Full Sled+Dash fields |
| `src/RaceEngineer.Core/TelemetryFrame.cs` | New nullable fields |
| `src/RaceEngineer.Core/Strategy/StrategySettings.cs` | Settings record (moved out of `StrategyMonitor.cs`, extended) |
| `src/RaceEngineer.Core/Strategy/StintTracker.cs` | Per-lap stint stats, pit-stop detection |
| `src/RaceEngineer.Core/Strategy/PaceTrend.cs` | Slope, fade, consistency, cause |
| `src/RaceEngineer.Core/Strategy/Projections.cs` | Fuel/tyre laps, pit window |
| `src/RaceEngineer.Core/Strategy/PositionWatch.cs` | Position hold, changes, lap-end call |
| `src/RaceEngineer.Core/Strategy/WetWatch.cs` | Puddles per corner |
| `src/RaceEngineer.Core/Strategy/RaceStrategist.cs` | Composition, budget, no-repeat, radio check, snapshot, debrief input, session resets |
| `src/RaceEngineer.Core/Strategy/Debrief.cs` | `IDebriefer`, rule, AI, fallback |
| `src/RaceEngineer.Core/Coaching/Coaches.cs` | `AiCoach.Validate` accepts time strings from any field |
| `src/RaceEngineer.Core/Speech/AnnouncementScheduler.cs` | `SpeechPriority.Strategy` |
| `src/RaceEngineer.Core/EngineerSession.cs` | Wiring, overlay state, 2-minute debrief |
| `src/RaceEngineer.Core/AppPaths.cs` | `Debriefs` folder |
| `src/RaceEngineer.Core/Simulation/SyntheticTrack.cs` | Sim extras (race time, slip, position, puddles) |
| `src/RaceEngineer.Core/Settings/SettingsSchema.cs` | Strategy page fields |
| `src/RaceEngineer.Cli/Program.cs` | `replay --strategy [--race-laps N]` |
| `src/RaceEngineer.App/*` | Hotkey, tray items, overlay row and debrief panel, AI debriefer wiring |
| `tests/RaceEngineer.Tests/StrategistTests.cs`, `DebriefTests.cs` | New unit tests; e2e in `SessionTests.cs` |

---

### Task 1: Read the full FM8 packet

**Files:**
- Modify: `src/RaceEngineer.Forza/ForzaPacket.cs`, `ForzaPacketParser.cs`, `ForzaPacketWriter.cs`, `ForzaFrameMapper.cs`, `src/RaceEngineer.Core/TelemetryFrame.cs`
- Test: `tests/RaceEngineer.Tests/ForzaPacketParserTests.cs`, `ForzaFrameMapperTests.cs`, `ForzaPacketWriterTests.cs`, `ForzaPacketBuilder.cs`

**Interfaces:**
- Produces on `ForzaPacket` (raw game units): `VelocityX/Y/Z` (32,36,40), `AngularVelocityX/Y/Z` (44,48,52), `Yaw, Pitch, Roll` (56,60,64), `TireSlipRatioFL..RR` (84..96), `WheelOnRumbleStripFL..RR` (int, 116..128), `WheelInPuddleDepthFL..RR` (132..144), `TireSlipAngleFL..RR` (164..176), `TireCombinedSlipFL..RR` (180..192), `Power` (248), `Torque` (252), `Boost` (272), `CurrentRaceTime` (296), `Clutch` (byte 305), `HandBrake` (byte 306), `NormalizedDrivingLine` (sbyte 309), `NormalizedAIBrakeDifference` (sbyte 310).
- Produces on `TelemetryFrame` (all `init`, nullable): `Vector3? Velocity`, `Vector3? AngularVelocity`, `Vector3? Orientation` (X = yaw, Y = pitch, Z = roll), `TireQuad? TireSlipRatio`, `TireQuad? TireSlipAngle`, `TireQuad? TireCombinedSlip`, `TireQuad? RumbleStrip` (1 = on kerb, 0 = off), `TireQuad? PuddleDepth`, `float? PowerW`, `float? TorqueNm`, `float? Boost`, `float? RaceTime` (seconds), `float? Clutch` (0–1), `float? HandBrake` (0–1). Driving line and AI-brake stay on `ForzaPacket` only.

- [ ] **Step 1: Add builder methods and failing parser test**

Add to `ForzaPacketBuilder`: `Velocity(x,y,z)`, `AngularVelocity(x,y,z)`, `Orientation(yaw,pitch,roll)`, `SlipRatio(fl,fr,rl,rr)`, `Rumble(int fl,int fr,int rl,int rr)`, `Puddle(fl,fr,rl,rr)`, `SlipAngle(...)`, `CombinedSlip(...)`, `Power(w)`, `Torque(nm)`, `Boost(b)`, `RaceTime(s)`, `Clutch(byte)`, `HandBrake(byte)`, `DrivingLine(sbyte)`, `AiBrake(sbyte)`, at the offsets above.

```csharp
[Fact]
public void Parses_sled_and_extended_dash_fields()
{
    var b = new ForzaPacketBuilder().Velocity(1, 2, 3).AngularVelocity(4, 5, 6).Orientation(0.1f, 0.2f, 0.3f)
        .SlipRatio(0.1f, 0.2f, 0.3f, 0.4f).Rumble(1, 0, 0, 1).Puddle(0.5f, 0, 0, 0.25f)
        .SlipAngle(1.1f, 1.2f, 1.3f, 1.4f).CombinedSlip(2.1f, 2.2f, 2.3f, 2.4f)
        .Power(300000).Torque(500).Boost(14).RaceTime(612.5f).Clutch(255).HandBrake(128)
        .DrivingLine(-5).AiBrake(7).Build();
    Assert.True(ForzaPacketParser.TryParse(b, out var p));
    Assert.Equal(2f, p.VelocityY); Assert.Equal(6f, p.AngularVelocityZ); Assert.Equal(0.3f, p.Roll);
    Assert.Equal(0.4f, p.TireSlipRatioRR); Assert.Equal(1, p.WheelOnRumbleStripRR); Assert.Equal(0.25f, p.WheelInPuddleDepthRR);
    Assert.Equal(1.3f, p.TireSlipAngleRL); Assert.Equal(2.1f, p.TireCombinedSlipFL);
    Assert.Equal(300000f, p.Power); Assert.Equal(500f, p.Torque); Assert.Equal(14f, p.Boost); Assert.Equal(612.5f, p.CurrentRaceTime);
    Assert.Equal(255, p.Clutch); Assert.Equal(128, p.HandBrake); Assert.Equal(-5, p.NormalizedDrivingLine); Assert.Equal(7, p.NormalizedAIBrakeDifference);
}
```

- [ ] **Step 2: Run** `dotnet test --filter "FullyQualifiedName~ForzaPacketParserTests"`. Expected: build FAIL (members missing).
- [ ] **Step 3: Add the fields to `ForzaPacket` and read them in `ForzaPacketParser.TryParse`** (FM7 311-byte packets carry all of them too).
- [ ] **Step 4: Run.** Expected: PASS.
- [ ] **Step 5: Mapper test, failing**

```csharp
[Fact]
public void Maps_extended_fields()
{
    var f = Map(new ForzaPacketBuilder().Puddle(0.5f, 0, 0, 0.25f).CombinedSlip(2.1f, 2.2f, 2.3f, 2.4f)
        .Rumble(1, 0, 0, 1).RaceTime(612.5f).Clutch(255).HandBrake(0).Velocity(1, 2, 3).Orientation(0.1f, 0.2f, 0.3f));
    Assert.Equal(new TireQuad(0.5f, 0, 0, 0.25f), f.PuddleDepth);
    Assert.Equal(2.4f, f.TireCombinedSlip!.Value.RR);
    Assert.Equal(new TireQuad(1, 0, 0, 1), f.RumbleStrip);
    Assert.Equal(612.5f, f.RaceTime); Assert.Equal(1f, f.Clutch); Assert.Equal(0f, f.HandBrake);
    Assert.Equal(new Vector3(1, 2, 3), f.Velocity); Assert.Equal(new Vector3(0.1f, 0.2f, 0.3f), f.Orientation);
}
```
(`Map` = the existing helper in `ForzaFrameMapperTests`, or a local one that parses and maps a built packet.)

- [ ] **Step 6: Run.** Expected: FAIL. **Step 7: Map the fields in `ForzaFrameMapper.Map`** (bytes / 255 for clutch and handbrake, rumble int → 0/1 float). **Run.** Expected: PASS.
- [ ] **Step 8: Writer round-trip test, failing.** In `ForzaPacketWriterTests`, a frame with every new field set and written with `ForzaPacketWriter.Write`, then parsed and mapped, keeps the values. **Implement the writes** in `ForzaPacketWriter.Write`. **Run** `dotnet test`. Expected: all PASS.
- [ ] **Step 9: Commit** `feat(forza): read the full FM8 packet (slip, puddles, race time, motion)`.

---

### Task 2: Strategy settings, Strategy priority and stint tracking

**Files:**
- Create: `src/RaceEngineer.Core/Strategy/StrategySettings.cs`, `src/RaceEngineer.Core/Strategy/StintTracker.cs`
- Modify: `src/RaceEngineer.Core/Strategy/StrategyMonitor.cs` (move `StrategySettings` out), `src/RaceEngineer.Core/Speech/AnnouncementScheduler.cs`
- Test: `tests/RaceEngineer.Tests/StrategistTests.cs` (new)

**Interfaces:**
- Produces: `StrategySettings` keeps its three existing properties and adds every key in Global Constraints with those defaults (floats as `float`, counts as `int`, hotkey `string`, `bool Enabled`).
- Produces: `SpeechPriority { Info = 0, Coach = 1, Strategy = 2, Warning = 3 }`.
- Produces:
  ```csharp
  public sealed record CornerFrameStats(float MeanFrontSlip, float MeanRearSlip, int KerbFrames, int Frames);
  public sealed record StintLap(int LapNumber, float LapTime, LapKind Kind, bool Clean, int Stint, bool PitLap,
      float? FuelAtEnd, TireQuad? WearAtEnd, TireQuad? MaxTyreTempC, float? FrontSlip, float? RearSlip,
      int? PositionAtStart, int? PositionAtEnd, LapReport? Report,
      IReadOnlyDictionary<int, CornerFrameStats> Corners, IReadOnlyList<int?> BigMomentCorners);
  public sealed class StintTracker
  {
      public int Stint { get; }                         // 1-based
      public IReadOnlyList<StintLap> Laps { get; }      // whole session
      public IReadOnlyList<StintLap> CurrentStint { get; }
      public IReadOnlyList<int> PitStopLaps { get; }
      public void OnFrame(TelemetryFrame f, int? corner);
      public StintLap Complete(CompletedLap lap, LapReport? report);
      public void Reset();
  }
  ```
  `FrontSlip`/`RearSlip` = mean of the axle's `TireCombinedSlip` over the lap's frames (null without data). `Clean` = `lap.IsClean && lap.Kind != LapKind.Partial`. A pit stop is when, during a lap, `Fuel` rises by more than 0.05 or `TireWear.Max` falls by more than 0.1. That lap gets `PitLap = true`, its lap number is added to `PitStopLaps`, and `Stint` increments for the *next* lap. A big moment (a spin or near-spin) is |`AngularVelocity.Y`| > 1.5 rad/s at > 50 km/h. Moments within 2 s of each other count once, and its corner (or null) goes into `BigMomentCorners`. No angular data means an empty list.

- [ ] **Step 1: Failing tests**

```csharp
public class StintTrackerTests
{
    [Fact] public void Records_lap_stats_and_axle_slip() { /* 1 lap of frames with CombinedSlip (1,1,3,3) → FrontSlip 1, RearSlip 3, MaxTyreTempC = max seen, PositionAtStart/End from frames */ }
    [Fact] public void Fuel_rise_marks_pit_lap_and_starts_new_stint() { /* lap 1 normal, lap 2 fuel jumps 0.2→0.9 mid-lap → Laps[1].PitLap, PitStopLaps == [2], lap 3 has Stint 2, CurrentStint.Count == 1 */ }
    [Fact] public void Wear_drop_marks_pit_lap() { /* wear 0.5 → 0.0 mid-lap → PitLap */ }
    [Fact] public void Big_moment_recorded_once_with_corner() { /* 1 s of yaw rate 2.0 at corner 6, 80 km/h → BigMomentCorners == [6] */ }
    [Fact] public void Corner_stats_count_kerb_frames() { /* frames at corner 3 with RumbleStrip (0,0,1,0) → Corners[3].KerbFrames > 0 */ }
}
```
Use a small helper `StrategyTestData.Frame(...)` / `StrategyTestData.Lap(...)` in the test file that builds `TelemetryFrame`s and `CompletedLap`s directly (no simulator needed). Later tasks reuse it.

- [ ] **Step 2: Run** `dotnet test --filter "FullyQualifiedName~StintTrackerTests"`. Expected: build FAIL.
- [ ] **Step 3: Move `StrategySettings` to its own file and extend it. Insert `Strategy` into `SpeechPriority`. Implement `StintTracker`.**
- [ ] **Step 4: Run** the filter, then the full `dotnet test` (the priority renumbering must not break scheduler tests). Expected: PASS.
- [ ] **Step 5: Commit** `feat(strategy): stint tracker, settings and strategy speech priority`.

---

### Task 3: Pace trend

**Files:**
- Create: `src/RaceEngineer.Core/Strategy/PaceTrend.cs`
- Test: `tests/RaceEngineer.Tests/StrategistTests.cs`

**Interfaces:**
- Consumes: `StintLap`, `StrategySettings`.
- Produces:
  ```csharp
  public enum FadeCause { None, Overheating, Sliding, Wear }
  public sealed record PaceReading(float? Slope, bool Fading, int? FadeSinceLap, bool Consistent, FadeCause Cause, bool RearAxle);
  public static class PaceTrend
  {
      public static float? Slope(IReadOnlyList<float> lapTimes);   // least squares, s/lap; null when < 2
      public static PaceReading Analyze(IReadOnlyList<StintLap> stint, StrategySettings s, float tyreHotC);
  }
  ```
  Eligible laps are `Clean && Kind == Flying && !PitLap`, and not the first lap of a stint after a pit stop (the out-lap). The window is the last up to 8 eligible laps. `Fading` = window has ≥ `PaceMinLaps` laps and slope ≥ `PaceFadeSecondsPerLap`. `FadeSinceLap` = first lap of the window. `Consistent` = the last 4 eligible laps span ≤ `ConsistencyWindowSeconds`. Cause, checked in order:
  1. `Overheating`: any tyre's `MaxTyreTempC` > `tyreHotC` on the last window lap.
  2. `Sliding`: one axle's mean slip over the last 2 window laps is ≥ 15% above the first 2. `RearAxle` tells which.
  3. `Wear`: `WearAtEnd.Max` rose across the window.
  4. Otherwise `None`.

  `RearAxle` also says which axle for `Overheating`: the hottest tyre's axle.

- [ ] **Step 1: Failing tests**

```csharp
public class PaceTrendTests
{
    [Fact] public void Slope_of_rising_lap_times() => Assert.Equal(0.3f, PaceTrend.Slope([100f, 100.3f, 100.6f, 100.9f])!.Value, 3);
    [Fact] public void Fade_detected_with_cause_sliding_rear() { /* 5 laps +0.3s/lap, rear slip 1.0→1.3 → Fading, FadeSinceLap == first, Cause Sliding, RearAxle */ }
    [Fact] public void Small_slope_is_not_fade() { /* +0.1 s/lap → !Fading */ }
    [Fact] public void Needs_min_laps() { /* 3 laps at +0.5 → !Fading */ }
    [Fact] public void Consistent_when_four_laps_within_window() { /* 100.0,100.2,100.1,100.15 → Consistent */ }
    [Fact] public void Unclean_laps_are_ignored_by_trend() { /* clean 100,100,100,100 with a 110 rewind lap in the middle → !Fading, Consistent */ }
    [Fact] public void Overheating_beats_sliding() { /* fading + MaxTyreTempC.RL 112 with tyreHotC 105 → Overheating, RearAxle */ }
}
```

- [ ] **Step 2: Run** `--filter "FullyQualifiedName~PaceTrendTests"`. Expected: FAIL. **Step 3: Implement.** **Step 4: Run.** Expected: PASS.
- [ ] **Step 5: Commit** `feat(strategy): pace trend and tyre-fade cause`.

---

### Task 4: Projections and pit window

**Files:**
- Create: `src/RaceEngineer.Core/Strategy/Projections.cs`
- Test: `tests/RaceEngineer.Tests/StrategistTests.cs`

**Interfaces:**
- Produces:
  ```csharp
  public sealed record Projection(float? FuelLaps, int? WorstTyre /*0 FL,1 FR,2 RL,3 RR*/, float? TyreLapsToLimit, TireQuad? WearPerLap);
  public sealed record PitCall(bool GoodToEnd, int? BoxLap, string? Reason /*"fuel" | "tyres" | "fuel and tyres"*/);
  public static class Projections
  {
      public static Projection Project(IReadOnlyList<StintLap> stint, float? fuelPerLap, float? fuelNow, StrategySettings s);
      public static PitCall? PitWindow(Projection p, int lapsCompleted, int raceLaps);
  }
  ```
  - Wear per lap per tyre = (last clean stint lap's `WearAtEnd` − first clean stint lap's) / (laps between). It needs ≥ 2 clean laps.
  - Laps to limit = (`TyreLimit` − wear now) / rate. The worst tyre is the one with the fewest laps. Tyres already at or past the limit give 0.
  - `FuelLaps` = `fuelNow / fuelPerLap`.
  - `PitWindow` returns null when nothing is known. Laps to go = `raceLaps − lapsCompleted`.
    - When fuel laps and tyre laps (each if known) are both ≥ laps to go, it returns `GoodToEnd = true`.
    - Otherwise `BoxLap = lapsCompleted + floor(min(limiting laps))`, with `Reason` naming whichever falls short. Both short → "fuel and tyres".

- [ ] **Step 1: Failing tests**

```csharp
public class ProjectionTests
{
    [Fact] public void Tyre_laps_to_limit_from_wear_rate() { /* RL wear 0.10,0.15,0.20 over 3 laps; limit 0.85 → WorstTyre 2, TyreLapsToLimit 13 (±0.01) */ }
    [Fact] public void Fuel_laps() => /* fuelNow 0.4, perLap 0.05 → FuelLaps 8 */;
    [Fact] public void Good_to_end() { /* fuel 8, tyres 13, 5 laps to go → GoodToEnd */ }
    [Fact] public void Box_lap_when_fuel_short() { /* lapsCompleted 10, raceLaps 20, fuel 6.5, tyres 13 → BoxLap 16, Reason "fuel" */ }
    [Fact] public void Both_short() { /* fuel 4, tyres 3 → BoxLap lapsCompleted+3, Reason "fuel and tyres" */ }
    [Fact] public void Unknown_without_two_clean_laps() { /* 1 lap → TyreLapsToLimit null */ }
}
```

- [ ] **Step 2: Run** `--filter "FullyQualifiedName~ProjectionTests"`. Expected: FAIL. **Step 3: Implement.** **Step 4: Run.** Expected: PASS.
- [ ] **Step 5: Commit** `feat(strategy): fuel and tyre projections, pit window`.

---

### Task 5: Position watch

**Files:**
- Create: `src/RaceEngineer.Core/Strategy/PositionWatch.cs`
- Test: `tests/RaceEngineer.Tests/StrategistTests.cs`

**Interfaces:**
- Produces:
  ```csharp
  public sealed record PositionChange(int LapNumber, int From, int To, int? Corner);
  public sealed class PositionWatch(StrategySettings s)
  {
      public int? Position { get; }                         // settled position
      public int? StartPosition { get; }                    // first settled position of the session
      public IReadOnlyList<PositionChange> History { get; } // whole session
      public void OnFrame(TelemetryFrame f, int? corner);
      public string? OnLapCompleted(CompletedLap lap, LapReport? report);
      public void Reset();
  }
  ```
  - A new `RacePosition` becomes settled once it has held for `PositionHoldSeconds`, measured with `TimestampMs`. The corner recorded is the one where the raw change first appeared. A change that reverts inside the hold window is ignored. Null `RacePosition` (time trial) means no changes and no calls.
  - `OnLapCompleted` combines this lap's changes (net from the first `From` to the last `To`) and clears them. Call copy:
    - Standing-start lap: `"P{to} after lap one, gained {n}."` / `"P{to} after lap one, lost {n}."` / `"P{to} after lap one."`
    - Net gain: `"Up to P{to}."` (gained 2 or more: `"Up {n}, P{to}."`)
    - Net loss, where the corner's `TimeDelta` in `report.VsPrevious` is ≥ `MistakeLossSeconds`: `"Lost P{from} at T{c}, that cost you."`
    - Net loss on a clean lap with `report.VsPrevious.Delta` ≤ 0.5: `"P{to}, clean lap, he's just quicker."`
    - Any other net loss: `"Down to P{to}."`
    - Net zero: null.

- [ ] **Step 1: Failing tests**

```csharp
public class PositionWatchTests
{
    [Fact] public void Brief_swap_is_ignored() { /* P4→P3 for 1 s→P4 → no change, OnLapCompleted null */ }
    [Fact] public void Gain_after_hold() { /* P4→P3 held 4 s → "Up to P3." */ }
    [Fact] public void Loss_at_costly_corner_names_it() { /* P4→P5 at corner 3, VsPrevious T3 +0.5 → "Lost P4 at T3, that cost you." */ }
    [Fact] public void Loss_on_clean_normal_lap() { /* P4→P5, VsPrevious all corners < 0.3, Delta 0.2 → contains "just quicker" */ }
    [Fact] public void Standing_start_summary() { /* Kind StandingStart, P6→P4 → "P4 after lap one, gained 2." */ }
    [Fact] public void No_position_data_no_calls() { /* RacePosition null → null */ }
}
```

- [ ] **Step 2: Run** `--filter "FullyQualifiedName~PositionWatchTests"`. Expected: FAIL. **Step 3: Implement.** **Step 4: Run.** Expected: PASS.
- [ ] **Step 5: Commit** `feat(strategy): position changes with cause`.

---

### Task 6: Wet watch

**Files:**
- Create: `src/RaceEngineer.Core/Strategy/WetWatch.cs`
- Test: `tests/RaceEngineer.Tests/StrategistTests.cs`

**Interfaces:**
- Produces:
  ```csharp
  public sealed class WetWatch(StrategySettings s)
  {
      public IReadOnlyCollection<int> WetCorners { get; }   // corners where water was seen this session
      public void OnFrame(TelemetryFrame f, int? corner);
      public string? OnLapCompleted(int lapNumber);
      public void Reset();
  }
  ```
  - A frame is wet when at least 2 wheels have `PuddleDepth` > `PuddleDepth`.
  - A corner is announced if it has never been announced, or if it went at least `WetRepeatLaps` laps without water before this sighting.
  - Several corners in one lap give one call naming up to two: `"Standing water at T5."` / `"Standing water at T5 and T9."`
  - Wet frames with no corner (null) give `"Standing water on track."` once per lap they occur.

- [ ] **Step 1: Failing tests**: `Single_wheel_is_not_wet`, `Announces_new_wet_corner` ("Standing water at T5."), `Does_not_repeat_until_dry_for_repeat_laps` (seen laps 1–3 → only lap 1; dry laps 4–8; seen lap 9 → announced again), `Two_corners_one_call`, `No_corner_map_says_on_track`.
- [ ] **Step 2: Run** `--filter "FullyQualifiedName~WetWatchTests"`. Expected: FAIL. **Step 3: Implement.** **Step 4: Run.** Expected: PASS.
- [ ] **Step 5: Commit** `feat(strategy): wet-track warning`.

---

### Task 7: RaceStrategist (composition, budget, radio check, snapshot, debrief input)

**Files:**
- Create: `src/RaceEngineer.Core/Strategy/RaceStrategist.cs`
- Test: `tests/RaceEngineer.Tests/StrategistTests.cs`

**Interfaces:**
- Consumes: Tasks 2–6, `StrategyMonitor`.
- Produces:
  ```csharp
  public sealed record StrategySnapshot(int? Position, float? FuelLaps, string? WorstTyre, float? TyreLapsToLimit,
      float? PaceSlope, int? BoxLap);
  public sealed record LapCalls(IReadOnlyList<string> Warnings, string? StrategyCall);
  public sealed class RaceStrategist(StrategySettings s, float tyreHotC)
  {
      public int? RaceLaps { get; set; }                 // cleared on session reset
      public float? FuelLapsRemaining { get; }
      public int CleanLapsSinceDebrief { get; }
      /// Non-null when this frame ended a session (combo change, or RaceTime dropped by > 5 s) that has
      /// >= DebriefMinLaps clean laps since the last debrief: that session's debrief input, built before the reset.
      public JsonObject? OnFrame(TelemetryFrame f, int? corner);
      public LapCalls OnLapCompleted(CompletedLap lap, LapReport? report);
      public string? RadioCheck();                       // null when disabled or nothing known
      public StrategySnapshot? Snapshot();               // null when disabled
      public JsonObject BuildDebriefInput();
      public void MarkDebriefed();
  }
  ```
- Rules for `OnLapCompleted`:
  - `Warnings` always come from the wrapped `StrategyMonitor.OnLapCompleted` (even when disabled).
  - Then, when enabled, it gathers candidates and keeps one, in rank order:
    0. pit window or projection
    1. position (`PositionWatch`)
    2. wet (`WetWatch`)
    3. fade
    4. consistency
  - Candidates not picked are carried for one more lap, then dropped. A position candidate is never carried.
- Copy (exact; `{axle}` = `fronts`/`rears`; `{tenths}` = `SpeechText.Gap(slope)`, e.g. "3 tenths"):
  - Fade: `"Pace down {tenths} a lap since lap {k}, {axle} are going off."` (Sliding/Wear); `"Pace down {tenths} a lap since lap {k}, {axle} overheating."` (Overheating); without a cause, end after `{k}.`. Repeats only when the slope worsens by ≥ 0.1 s/lap since the last fade call. Resets per stint.
  - Consistency: `"{n} laps within {tenths}, good rhythm."` once per stint.
  - Pit window (`RaceLaps` set): `"Fuel and tyres good to the end."` once. `"Box in {n} laps, {reason} won't make the end."` where `n = BoxLap − lapsCompleted` (`"Box this lap, …"` when 0). Repeats only when `BoxLap` or `GoodToEnd` changes.
  - Projection (`RaceLaps` null): `"Fuel for {n} laps."` when `FuelLaps` < `ProjectionWarnLaps` (but ≥ `FuelLapsWarning`, so it doesn't duplicate the monitor warning). `"{Tyre} reaches the limit in about {n} laps."` when `TyreLapsToLimit` ≤ `ProjectionWarnLaps`. Each once per stint. `{Tyre}` = `Front-left`/`Front-right`/`Rear-left`/`Rear-right`.
- Radio check copy: parts joined with `", "` in this order, each only if known. Position `"P4"`, `"fuel for 11 laps"`, `"{tyre lowercase} at 52 percent, about 6 laps left in them"`, `"pace steady"` / `"pace down {tenths} a lap"` / `"pace up {tenths} a lap"` (steady when |slope| < 0.1). Capitalise the first letter and end with `.`.
- `BuildDebriefInput()` keys (shape fixed so `RuleDebriefer` and tests agree):
  `laps` (int), `cleanLaps` (int), `bestLap` `{lap, time}` (time via `SpeechText.LapTime`), `lapTimes` (array of time strings, clean laps),
  `paceSlope` (float, 2 dp, last stint), `fadeSinceLap` (int|null), `pitStops` (int[]), `position` `{start, end}` (null without data),
  `positionChanges` `[{lap, from, to, corner}]` (corner `"T3"` or null), `mostTimeLost` (top 3 `{corner, timeLost}` summed from each clean lap's `Report.Primary`, 1 dp),
  `rearSliding` / `frontSliding` (corners whose mean axle slip is ≥ 25% above that axle's session mean, up to 3, `"T8"`), `kerbs` (up to 3 corners with the most kerb frames per lap, only if ≥ 10 per lap), `wet` (corner names), `bigMoments` `[{lap, corner}]`, `fuelPerLap` (2 dp), `raceLaps` (int|null).

- [ ] **Step 1: Failing tests**

```csharp
public class RaceStrategistTests
{
    [Fact] public void One_strategy_call_per_lap_highest_rank_wins() { /* lap with position loss + fade → position call; next lap → fade call (carried) */ }
    [Fact] public void Fade_does_not_repeat_unless_worse() { /* fading 0.3 for laps 5..7 → one call; slope 0.45 → second call */ }
    [Fact] public void Pit_window_repeats_only_when_box_lap_changes() { /* RaceLaps 20, steady usage → one "Box in" call, not every lap */ }
    [Fact] public void Race_length_set_mid_race_applies_next_lap() { /* 6 laps with RaceLaps null, then RaceLaps = 10 → next lap call starts with "Fuel and tyres good" or "Box" */ }
    [Fact] public void Disabled_keeps_monitor_warnings_only() { /* Enabled=false, fuel low → Warnings non-empty, StrategyCall null, RadioCheck null, Snapshot null */ }
    [Fact] public void Radio_check_reads_known_parts() { /* P4, fuel 11 laps, RL 0.52 with 6 laps left, steady → "P4, fuel for 11 laps, rear-left at 52 percent, about 6 laps left in them, pace steady." */ }
    [Fact] public void Race_clock_reset_returns_previous_session_debrief_input() { /* 4 clean laps then frame with RaceTime 2 after 600 → OnFrame returns JsonObject with laps == 4; RaceLaps cleared; history empty */ }
    [Fact] public void Combo_change_resets() { /* same, via different TrackId */ }
    [Fact] public void Frames_without_extended_fields_are_safe() { /* frames with all new fields null over 5 laps → no exception, no wet call, debrief input has empty rearSliding/kerbs/wet */ }
    [Fact] public void Debrief_input_has_expected_keys() { /* keys listed above present */ }
}
```

- [ ] **Step 2: Run** `--filter "FullyQualifiedName~RaceStrategistTests"`. Expected: FAIL. **Step 3: Implement.** **Step 4: Run.** Expected: PASS.
- [ ] **Step 5: Commit** `feat(strategy): race strategist with radio budget and radio check`.

---

### Task 8: Debrief (rule, AI, fallback) and shared validation

**Files:**
- Create: `src/RaceEngineer.Core/Strategy/Debrief.cs`
- Modify: `src/RaceEngineer.Core/Coaching/Coaches.cs`
- Test: `tests/RaceEngineer.Tests/DebriefTests.cs` (new); `CoachingTests.cs` must stay green

**Interfaces:**
- Produces:
  ```csharp
  public sealed record Debrief(string Text, string Source);   // Source "ai" | "rules"
  public interface IDebriefer { Task<Debrief?> WriteAsync(JsonObject input, CancellationToken ct); }
  public sealed class RuleDebriefer : IDebriefer;
  public sealed class AiDebriefer(HttpClient http, AiSettings ai, StrategySettings s, Func<string?> apiKey) : IDebriefer;
  public sealed class FallbackDebriefer(IDebriefer primary, IDebriefer fallback, TimeSpan timeout, Action<string>? log = null) : IDebriefer;
  ```
- `AiCoach.Validate(text, input, maxChars)` change: the lap-time digit allow-list is built from **every string value in the input** matching `\d+:\d{2}(\.\d+)?`, not only `input["lapTime"]`. Coach behaviour is otherwise unchanged.
- `AiDebriefer`:
  - Returns null when AI is disabled, there's no model, or there's no key and the URL isn't local, like `AiCoach`.
  - Calls `AiClient.From(http, ai, key).CompleteAsync(ai.Model, SystemPrompt, input.ToJsonString(), Math.Max(ai.MaxOutputTokens, 300), ai.Temperature, ct)`.
  - Cleans the reply the same way as the coach, but keeps sentence breaks as spaces.
  - Validates with `AiCoach.Validate(text, input, s.DebriefMaxChars)` and throws `InvalidDataException` on failure.
  - The system prompt asks for a radio-style debrief of 2–4 sentences in English, using only numbers and corners from the JSON, with corners written as T4. It covers what cost the most time, how the pace and tyres developed, and position, if present. No filler.
- `RuleDebriefer` copy, in this order, skipping a sentence whose data is missing, joined with spaces, ≤ `DebriefMaxChars`:
  1. `"{laps} laps, best {time} on lap {lap}."`
  2. `"Pace faded {tenths} a lap from lap {fadeSinceLap}."` or `"Pace held steady."` (|paceSlope| < 0.1)
  3. `"Started P{start}, finished P{end}."` (when both are known and differ: add `" Gained {n}."`/`" Lost {n}."` → keep it one sentence: `"Started P6, finished P4, gained 2."`)
  4. `"Most time lost at T3 and T8."`
  5. `"Rears sliding at T8."` / `"Fronts sliding at T2."`
  6. `"Standing water at T5."`
  7. `"Big moment at T6 on lap 9."` (first one only; with several, add `" and {n} more"` before the full stop)
  8. `"Pitted on lap 12."` / `"Pitted on laps 12 and 25."`
- `FallbackDebriefer`: same structure as `FallbackCoach`. It uses the primary with a timeout and falls back on null, exception, timeout or rejection, logging the reason.

- [ ] **Step 1: Failing tests**

```csharp
public class DebriefTests
{
    [Fact] public async Task Rule_debrief_reads_input() { /* input with laps 12, bestLap {7,"1:48.312"}, paceSlope 0.31, fadeSinceLap 6, position {6,4}, mostTimeLost T3,T8 → text contains "12 laps, best", "lap 6", "Started P6, finished P4, gained 2.", "T3 and T8" ; Source "rules" ; length <= 400 */ }
    [Fact] public async Task Rule_debrief_skips_missing_parts() { /* no position, no wet → no "Started", no "water" */ }
    [Fact] public void Validate_accepts_lap_time_strings_from_any_field() { /* text "Best 1:48.3 on lap 7." with bestLap.time "1:48.312" → Validate null */ }
    [Fact] public async Task Ai_reply_with_unknown_corner_falls_back() { /* fake primary throwing InvalidDataException("unknown corner T12") → FallbackDebriefer returns Source "rules" and logs */ }
    [Fact] public async Task Timeout_falls_back() { /* primary never completes, timeout 100 ms → rules */ }
    [Fact] public async Task No_key_uses_rules() { /* AiDebriefer with apiKey () => null and a non-local URL returns null → fallback rules */ }
}
```
Use a stub `IDebriefer` for the fallback tests. For an `AiDebriefer` test with a real HTTP shape, reuse the fake `HttpMessageHandler` pattern from `AiClientTests`.

- [ ] **Step 2: Run** `--filter "FullyQualifiedName~DebriefTests|FullyQualifiedName~CoachingTests"`. Expected: FAIL (types missing).
- [ ] **Step 3: Implement** the validation change, then `Debrief.cs`.
- [ ] **Step 4: Run** the same filter. Expected: PASS (coach tests included).
- [ ] **Step 5: Commit** `feat(strategy): session debrief with AI and rule fallback`.

---

### Task 9: Session integration and the simulator extras

**Files:**
- Modify: `src/RaceEngineer.Core/EngineerSession.cs`, `src/RaceEngineer.Core/AppPaths.cs`, `src/RaceEngineer.Core/Simulation/SyntheticTrack.cs`
- Test: `tests/RaceEngineer.Tests/SessionTests.cs`

**Interfaces:**
- Consumes: `RaceStrategist`, `IDebriefer`, `RuleDebriefer`, `SpeechPriority.Strategy`.
- Produces on `EngineerSession`:
  ```csharp
  public EngineerSession(IDataSource source, IReferenceStore store, ICoach coach, ISpeaker speaker, EngineerConfig config,
      Func<DateTime>? clock = null, IDebriefer? debriefer = null);   // debriefer null → RuleDebriefer
  public int? RaceLaps { get; set; }
  public string? DebriefFolder { get; set; }                         // null → don't write files
  public event Action<Utterance>? StrategyCalled;                    // every strategy/radio-check utterance enqueued
  public event Action<Debrief>? DebriefReady;
  public void RadioCheck();
  public Task<Debrief?> RequestDebriefAsync(bool automatic);
  public void Tick();                                                // body of the 250 ms loop; public for tests
  ```
- Produces on `OverlayState`: `StrategySnapshot? Strategy`, `string? Debrief`, `string? DebriefSource`.
- Produces: `AppPaths.Debriefs` (folder `debriefs`) and `AppPaths.NewDebriefPath(ComboKey combo)` → `debriefs\yyyyMMdd-HHmmss-{combo with invalid filename chars replaced by '_'}.txt`.
- Produces on `SyntheticTrack.GenerateFrames`: a new optional parameter `SimExtras? extras = null`,
  ```csharp
  public sealed record SimExtras(Func<int, float, int?>? Position = null,      // (lap index, lap fraction) → position
                                 Func<int, float, float>? Puddle = null,      // → depth on all four wheels
                                 float RaceTimeStart = 0f);
  ```
  It always fills `RaceTime` (cumulative from `RaceTimeStart`) and `TireCombinedSlip` (from lateral acceleration, rears slightly higher), plus `RumbleStrip` all 0. `RacePosition` comes from `extras.Position`, else 1 as today.
- Session behaviour:
  - `OnFrame` calls `_strategist.OnFrame(f, where?.Corner)` and needs the corner, so locate before feeding. When it returns an input, the session debriefs it (automatic).
  - `OnLap` runs the coordinator first, then `_strategist.OnLapCompleted(lap, report)`. Warnings are enqueued as today (`SpeechPriority.Warning`, kind `"strategy:" + text`, 3 min). `StrategyCall` is enqueued at `SpeechPriority.Strategy`, kind `"strategy"`, 3 min, and raises `StrategyCalled`.
  - The lap also clears `Debrief` in the state and updates `Strategy = _strategist.Snapshot()`.
  - `RadioCheck()` enqueues at `SpeechPriority.Strategy`, kind `"radio-check"`, max age 20 s.
  - `RequestDebriefAsync(automatic)`:
    - Returns null when automatic and the strategist is disabled, or when `CleanLapsSinceDebrief < DebriefMinLaps`.
    - Otherwise it builds the input, runs the debriefer and calls `MarkDebriefed`.
    - It then updates the state (`Debrief`, `DebriefSource`), enqueues the debrief (`SpeechPriority.Strategy`, kind `"debrief"`, 10 min; the scheduler's own rules only play it parked or idle), writes `DebriefFolder` if set, and raises `DebriefReady`.
  - `Tick()`: runs `Scheduler.Tick()` and the existing receiving check (both now use the injected clock). Then, if `(clock() − lastFrameAt) ≥ DebriefAfterSeconds` and no debrief has fired for this idle period, it fires `RequestDebriefAsync(automatic: true)` once. A new frame re-arms it.
  - `RaceLaps` is cleared on combo change by the strategist. The session property passes straight through.

- [ ] **Step 1: Failing e2e tests** (in `SessionTests.cs`, driving `session.OnFrame` with simulator frames and a fake clock)

```csharp
[Fact] public void Fading_stint_produces_pace_call() { /* 8 laps with MinSpeedFactor dropping ~1%/lap → StrategyCalled with text starting "Pace down" */ }
[Fact] public void Race_length_fuel_short_produces_box_call() { /* fuelPerLap 0.12, RaceLaps = 12 → a StrategyCalled text contains "Box" and "fuel" */ }
[Fact] public void Position_loss_produces_call() { /* extras.Position: P3 until lap 3 half, then P4 → a call containing "P4" or "P3" */ }
[Fact] public async Task Two_minutes_idle_fires_rule_debrief_once() { /* 4 laps, advance clock 121 s, Tick twice → DebriefReady once, State.Debrief non-null */ }
[Fact] public void Short_pause_does_not_debrief() { /* 4 laps, clock +90 s, Tick, continue 1 lap → no DebriefReady; StrategistLaps continue (debrief later covers 5 laps) */ }
[Fact] public async Task Race_clock_reset_debriefs_previous_session() { /* 4 laps RaceTimeStart 0, then frames RaceTimeStart 0 again → DebriefReady with text starting "4 laps" */ }
[Fact] public void Radio_check_is_enqueued() { /* after 3 laps, RadioCheck() → StrategyCalled kind "radio-check" */ }
[Fact] public async Task Debrief_written_to_folder() { /* DebriefFolder = temp dir, RequestDebriefAsync(false) → one .txt file containing the text */ }
```

- [ ] **Step 2: Run** `--filter "FullyQualifiedName~SessionTests"`. Expected: FAIL.
- [ ] **Step 3: Implement** the `SimExtras` and frame fields in `SyntheticTrack`, `AppPaths`, then the session changes.
- [ ] **Step 4: Run** the full `dotnet test`. Expected: all PASS.
- [ ] **Step 5: Commit** `feat(session): wire the race strategist, radio check and automatic debrief`.

---

### Task 10: CLI replay with the strategist

**Files:**
- Modify: `src/RaceEngineer.Cli/Program.cs`

**Interfaces:**
- Consumes: `EngineerSession.StrategyCalled`, `RaceLaps`, `RequestDebriefAsync`, `AiDebriefer`, `FallbackDebriefer`, `RuleDebriefer`.

- [ ] **Step 1: Route** `replay` with `--strategy` to `ReplayCoach` (the same as `--coach`). Add `--race-laps N` → `session.RaceLaps`.
- [ ] **Step 2: Print** each `StrategyCalled` as `   >> strategy [{u.Kind}]: {u.Text}`. After `RunAsync` and the pending coaching, call `RequestDebriefAsync(false)` and print `== Debrief [{d.Source}]: {d.Text}`. The debriefer is `FallbackDebriefer(AiDebriefer, RuleDebriefer, DebriefTimeoutSeconds)` with `--ai`, else `RuleDebriefer`.
- [ ] **Step 3: Update the usage text** (the `replay` line and description at the top of `Program.cs`).
- [ ] **Step 4: Verify** on a real recording:
  Run: `dotnet run --project src/RaceEngineer.Cli -- replay "$env:LOCALAPPDATA\RaceEngineer\recordings\fm8-20261219-124458.rerc" --strategy --race-laps 30`
  Expected: lap reports, at least one `>> strategy` line, a final `== Debrief [rules]: …` line and no exceptions. Write the observed calls into the commit message body so thresholds can be judged.
- [ ] **Step 5: Commit** `feat(cli): replay --strategy and --race-laps`.

---

### Task 11: Tray app (hotkey, race length, debrief, overlay, settings, README)

**Files:**
- Modify: `src/RaceEngineer.App/OverlayWindow.xaml`, `OverlayWindow.xaml.cs`, `App.xaml.cs`, `EngineHost.cs`, `src/RaceEngineer.Core/Settings/SettingsSchema.cs`, `README.md`
- Test: `tests/RaceEngineer.Tests/ConfigTests.cs` (schema covers the new keys)

**Interfaces:**
- Consumes: `EngineerSession.RadioCheck`, `RaceLaps`, `RequestDebriefAsync`, `DebriefFolder`, `OverlayState.Strategy/Debrief`, `StrategySettings.RadioCheckHotkey`.

- [ ] **Step 1: Failing schema test**: every `Strategy.*` key in `StrategySettings` has a declared field on the `strategy` page (`SettingsSchema.Pages` lookup by path). `Strategy.RadioCheckHotkey` is `FieldKind.Hotkey` with `NeedsWindowRebuild = true`, and `Strategy.Enabled` is `FieldKind.Toggle`. Run `--filter "FullyQualifiedName~ConfigTests"`. Expected: FAIL.
- [ ] **Step 2: Declare the fields** on the Strategy page with `Min`/`Max`/`Unit` as appropriate. Retitle the page description to "Race strategist, fuel and tyre warnings". **Run.** Expected: PASS.
- [ ] **Step 3: `EngineHost.Start`** passes `FallbackDebriefer(new AiDebriefer(_http, Config.Ai, Config.Strategy, Config.GetApiKey), new RuleDebriefer(), TimeSpan.FromSeconds(Config.Strategy.DebriefTimeoutSeconds), Log.Warn)` to the session, and sets `DebriefFolder = AppPaths.Debriefs`.
- [ ] **Step 4: Hotkey.** `OverlayWindow` registers a third hotkey id `HotkeyRadioCheck = 3` from a `radioCheckHotkey` constructor argument (or setter), raises `RadioCheckHotkeyPressed`, unregisters it on close, and reports `HotkeyFailed` like the others. `App` wires it to `_engine.Session?.RadioCheck()` and rebuilds when the hotkey setting changes (same check as the other hotkeys at `App.xaml.cs:156`). Nothing is registered when `Strategy.Enabled` is false.
- [ ] **Step 5: Tray items** after "Overlay interactive":
  - "Race length…": `Microsoft.VisualBasic.Interaction.InputBox("Race length in laps for this race (empty = unknown)", "RaceEngineer", current)`. Parse a positive int, or empty for null, into `_engine.Session.RaceLaps`. Show a balloon if the input isn't a number.
  - "Debrief now": `_ = _engine.Session?.RequestDebriefAsync(false)`.
  - Add the `Microsoft.VisualBasic` reference if the project doesn't resolve it already.
- [ ] **Step 6: Overlay.** Add a strategy row under the fuel row. It shows `P{pos} · fuel {n} laps · {tyre} {n} laps · pace ±0.00 s/lap · box L{n}` (parts only if known) and is collapsed when `State.Strategy` is null. Add a debrief panel (`DebriefText`, wrapping, max width = the overlay's) that is visible while `State.Debrief` is non-null, with the source in the same style as the advice source.
- [ ] **Step 7: README.** Add the `Strategy.*` rows to the config table, a short "Race strategist" section (what it says, the radio-check hotkey, Race length…, Debrief now, the debriefs folder), and `replay --strategy --race-laps` in the CLI list.
- [ ] **Step 8: Verify.**
  Run: `dotnet build` then `dotnet test`. Expected: 0 errors, all tests PASS.
  Then start the tray app and run `re.exe simulate --laps 6 --speed 4` against it. Expected: the overlay shows the strategy row, the radio-check hotkey speaks a line, and "Debrief now" shows and speaks the debrief.
- [ ] **Step 9: Commit** `feat(app): strategist hotkey, race length, debrief and overlay row`.
