# Race Strategist — Design

Date: 2026-12-19 · Branch: `feat/ai-race-strategist` · Status: draft

## Intent

The corner coach compares one lap with the previous lap and the personal best. Nothing in the app looks at the
**race as a whole**: how pace, tyres and fuel develop over a stint, what happens to race position, and what the
session added up to. The strategist is that second voice, the "pit wall". It watches the whole stint so the driver
can concentrate on the next corner, and afterwards gives one debrief that ties it all together.

It uses as much FM8 telemetry as the game sends, but only what the game actually sends.

## What FM8 can and can't tell us

The game sends **only data about the player's car**. There are no gaps to other cars, no race length, no pit-lane
flag, no weather or track temperature and no tyre compound. Rivals appear only through `RacePosition`. Anything that
needs that data is out of scope (see Non-goals). We must never make it up.

Today `ForzaPacketParser` reads only part of the packet. The strategist needs these fields as well (FM7 Sled/Dash
offsets, same in FM8):

| Field | Offset | Used for |
|---|---|---|
| Velocity XYZ | 32 | debrief (future), sanity checks |
| AngularVelocity XYZ, Yaw/Pitch/Roll | 44, 56–64 | debrief (spins, big moments) |
| TireSlipRatio ×4 | 84 | tyre-fade cause (wheelspin / lockups) |
| WheelOnRumbleStrip ×4 (s32) | 116 | debrief (kerb use per corner) |
| WheelInPuddleDepth ×4 | 132 | wet-track warning |
| TireSlipAngle ×4 | 164 | tyre-fade cause (sliding) |
| TireCombinedSlip ×4 | 180 | tyre-fade cause, debrief |
| Power, Torque | 248, 252 | debrief only (optional) |
| Boost | 272 | not used yet (read it anyway) |
| CurrentRaceTime | 296 | race clock, position-change timing |
| Clutch, HandBrake | 305, 306 | not used yet (read it anyway) |
| NormalizedDrivingLine, NormalizedAIBrakeDifference (s8) | 309, 310 | not used (FM8 often sends 0); read only |

All of these become nullable fields on the neutral `TelemetryFrame` (`TireQuad?` for per-wheel values), so other
games can leave them null. Recordings (`.rerc`) store raw packets, so **every existing recording replays with the
new fields**. That is how thresholds get tuned.

## Goals: the six things the strategist does

1. **Pace trend and tyre fade.** A trend line through the stint's clean laps. When pace drops by at least
   `PaceFadeSecondsPerLap` (default 0.25 s/lap over at least 4 laps), say so and give the likely cause from the data:
   wear rising, tyres above `Hud.TyreHot`, or more combined slip on one axle than in the stint's first laps.
   *"Pace down three tenths a lap since lap 6, rears are going off."* When the last 4 clean laps fall within
   `ConsistencyWindowSeconds` (default 0.25 s), give one positive call per stint: *"Four laps within two tenths, good rhythm."*
2. **Projections and pit window.** Per-lap wear rate per tyre, plus fuel per lap (already in `StrategyMonitor`),
   becomes "laps until fuel runs out" and "laps until the worst tyre reaches `TyreLimit`" (default 0.85).
   - Without a race length: say it when a projection crosses a threshold (fuel under 3 laps, worst tyre within
     3 laps of the limit), plus the existing fuel and wear warnings.
   - With a race length (see *Race length* below): *"Fuel's good to the end"* once. Otherwise
     *"Box in 2 laps to make the end"* or *"Tyres won't make the end, box by lap 14"*, repeated only when the
     answer changes.
   - Pit stops are detected from fuel rising or wear dropping. A stop starts a new stint: trends reset, while lap
     history is kept for the debrief.
3. **Position changes with a cause.** Watch `RacePosition`. A change counts only once it has held for 3 s
   (passes back and forth are ignored), and the corner where it happened is noted (via `TrackLocator`).
   *My call:* changes are **held until the lap ends**, because the cause comes from that lap's analysis. They're
   then combined into one call at the next safe straight, competing with the coach under the radio budget. The
   position is on screen anyway, so the point of the call is the cause. The cause compares against the
   **previous lap** (`VsPrevious`), not the PB, so traffic laps aren't all flagged as mistakes:
   - Lost a place where that corner lost ≥ `MistakeLossSeconds` (default 0.3 s) against the previous lap: *"Lost P4 at turn 3, that cost you."*
   - Lost a place on an otherwise clean, normal-pace lap: *"P5, clean lap, he's just quicker."*
   - Gained a place: *"Up to P3."*
   - The standing-start lap only gets a summary at the end of lap 1: *"P6 after lap one, gained two."*
4. **Radio check on a hotkey** (default `Ctrl+Shift+F11`, configurable). One sentence covering position, fuel laps,
   worst tyre wear with its laps-to-limit, and pace trend. Only parts with data are included. It plays at the next
   safe moment, with the highest non-warning priority and a short max age (20 s), and doesn't count toward the lap budget.
   *"P4, fuel for 11 laps, rears at 52 percent, about 6 laps left in them, pace steady."*
5. **Wet-track warning.** When `WheelInPuddleDepth` is above `PuddleDepth` on at least 2 wheels, record the
   corner (via `TrackLocator`). Announce it the first time it happens at a corner, and again only after `WetRepeatLaps` (default 5) laps
   without it: *"Standing water at turn 5."* With no corner map it's said once per lap without the corner.
6. **Debrief after the session.** Generated automatically after 2 minutes without racing, or on a new race or
   combo change (see *Session and debrief lifetime*), or on demand from the tray menu and `re.exe replay --strategy`.
   - Input: a compact JSON of the stint stats: lap times, trend and fade onset lap, wear and fuel per lap, position per
     lap and position changes with corners, corners that lost the most time over the stint (summed from the lap
     reports), per-corner rear/front combined slip and kerb use where they stand out, pit stops, wet corners.
   - `AiDebrief` (via the existing `AiClient`, same provider settings as the coach, longer timeout
     `DebriefTimeoutSeconds` default 15 s) writes 2–4 sentences, ≤ `DebriefMaxChars` (default 400). It's checked like the coach:
     English, and only corners and numbers present in the input. On failure, timeout, no key or AI off, `RuleDebrief`
     builds the same summary from templates.
   - Output: shown in the post-lap overlay (a debrief panel that stays until the next lap starts), spoken in full
     once the car is stopped or telemetry has stopped (no straight-window rule then), and saved as text in a new
     `AppPaths.Debriefs` folder (`debriefs\<date-time>-<combo>.txt`), whether or not the session was recorded.
     `re.exe replay --strategy` only prints it. *(My calls.)*
   - *My call:* "Debrief now" in the middle of a session shows the debrief in the overlay right away. It's spoken
     only once the car stops or the game pauses, because 400 characters is about 25 s of audio and never fits a straight.
   - **Session boundaries:** see *Session and debrief lifetime* below.

## Rules that span all six

- **Rules decide every live call and its wording** (approach A). The AI is used only for the debrief. Everything
  works fully offline.
- **Radio budget.** A new `SpeechPriority.Strategy` sits between `Coach` and `Warning`. At most **one strategy
  call per lap**, in addition to the coach's one. Warnings (fuel/wear critical) are not capped. The radio check is
  on demand and isn't counted. When several strategy calls are pending, the most important wins: pit window >
  position > wet > fade > consistency. The rest wait for a later lap or go stale (max age 1 lap, 3 min for pit window).
- All live calls follow the existing timing rules (straights only, room for the audio before the next braking point)
  and go through `SpeechText`/`NumberWords`.
- **No repeats.** Each call kind repeats only when its content changes (a new position, a different box lap, the trend getting worse).
- The strategist must never contradict the coach. It talks about the stint, the coach about corners. It names a
  corner only for position changes and wet warnings.
- Untrustworthy laps (rewind, pause, teleport, partial) never feed trends or projections. The standing-start lap is
  left out of pace trends.

## On/off switch

*My call:* the strategist switch in Settings turns off the **new** live calls (goals 1–5), the radio check and the
automatic debrief. The fuel and tyre-wear warnings that exist today stay on regardless, because they're safety
warnings users already rely on. The overlay strategy row follows the switch. So the old warnings stay a separate,
always-on rule inside the strategist.

## Session and debrief lifetime

FM8 sends no session-end or race-finished signal. What the recordings show: during pauses, menus, loading and the
results screen the game keeps sending packets with `IsRaceOn = 0`. Packets stop completely only when the game
closes or Data Out is off. On a new race or restart, `CurrentRaceTime` jumps back to about zero.

Decided:
- **Debrief after 2 minutes without racing.** When there have been no `IsRaceOn = 1` frames for 2 minutes
  (`DebriefAfterSeconds` = 120), whether the game is paused, in menus, on the results screen or closed, the
  automatic debrief fires (if at least 3 clean laps have happened since the last debrief). So after a race finishes
  the debrief comes about 2 minutes later. Accepted trade-off: a mid-race pause longer than 2 minutes also triggers
  one (the recordings show pauses of up to about 2.5 minutes).
- **History.** Stint history resets on a combo change or a race-clock reset (new race or restart). Each reset also
  fires the debrief for the old session if one is due. After a pause debrief, if the driver carries on in the same
  race, history continues and the next debrief covers the whole session. The previous debrief text is replaced.
- **Debrief now** in the tray stays available at any time. *(A debrief hotkey was discussed, not decided, and is left out.)*
- Because the 2-minute rule treats pause, menus and a closed game the same way, the session only needs the time since
  the last racing frame. It doesn't need to tell `IsRaceOn = 0` packets apart from no packets, so the mapper keeps
  dropping them.

## Race length

FM8 doesn't send it. It's optional and only unlocks the "to the end" pit-window calls in goal 2.
**My call:** a tray-menu item *"Race length…"* takes a number of laps for the current session and clears when the
combo changes or the app restarts. `re.exe replay --race-laps N` does the same for replays. A permanent config default
isn't offered, because race length changes from race to race.

## Overlay

The post-lap overlay gets a strategy row: fuel laps, worst tyre laps-to-limit, pace trend (↑ / steady / ↓ with
s/lap), position, and the box lap when a race length is set. Plus the debrief panel from goal 6. The live HUD is unchanged.

## Non-goals

- Anything about rivals (gaps, undercuts, who pitted), weather forecasts or tyre compound choices. The data doesn't exist.
- Per-corner fuel-saving advice.
- Live calls written or reworded by the AI.
- Voice input / talking back to the strategist.
- Other games. The fields are game-neutral, but only the FM8 adapter fills them now.

## Anti-goals (failure even if it works)

- Saying anything the data doesn't support, including guesses about rivals.
- More radio chatter than the coach. If a lap has nothing new, the strategist stays silent.
- A call that runs into a braking zone, or that contradicts the coach on the same lap.

## Approaches considered

- **A. Rules decide live calls, AI writes the debrief (chosen).** Instant, free, offline, testable on replays.
  Live wording is fixed templates.
- B. AI decides live calls each lap, with validation and fallback. More natural wording, but a paid call and a 1–2 s
  delay every lap, hard to test, against the offline-first rule, and more chance of contradicting the coach.
- C. Rules decide, AI rewords live lines. Most of B's cost for little gain.

## Future idea (noted, not in this build)

**Approach B with a call-frequency setting.** Let the AI decide live calls (approach B), and add a setting in the
Settings window and `config.json` for how often the strategist talks: **default**, **more frequent**,
**less frequent**, **silent**. Silent keeps only the radio check and the debrief.

The frequency setting doesn't depend on B. Under A it maps directly onto the radio budget (for example: more
frequent = up to 2 strategy calls a lap and the consistency call allowed more often; less frequent = pit window and
position only; silent = no live strategy calls). It could ship with A on its own if wanted.

## Round 2 (after the first real race, 2026-12-19)

In a 15-lap race the strategist only ever said position changes, and the race length the driver set had been cleared
by an earlier session in another car, silently. Replaying the race with the race length kept gives "Box in 9 laps,
tyres won't make the end." on lap 2 (the driver pitted on lap 9). Changes:

1. **Race length you can trust.** `RaceLaps` stays set until the driver changes it: a car, track or class change
   no longer clears it (this replaces R13/R23). Setting it is confirmed on the radio ("Race length 15 laps.") and
   it is shown on the overlay strategy row ("lap 4/15").
2. **Race-start hotkey** (`Strategy.RaceStartHotkey`, default `Ctrl+Shift+F12`; Settings field, `NeedsWindowRebuild`).
   Pressing it marks the race start: the race lap count restarts from 0 at the next line crossing, the strategist
   starts a new session (the old one's debrief is shown and saved, not spoken), and the radio confirms
   ("Race start, 15 laps." or "Race start, race length not set."). Pit-window maths counts laps since this mark
   when one exists, else since the session start. It doubles as a reset when the lap count is off.
3. **Calls during the lap.** The strategist checks every ~5 s of racing frames and queues these, spoken on the next
   safe straight like every call:
   - tyre wear thresholds: worst tyre (or axle) crossing 50%, then 70% ("Rears at 50 percent."), once each per stint;
     at `TyreLimit` a warning;
   - sustained heat: an axle's mean temperature above `TyreHot` for 20 s of a lap ("Fronts running hot.");
     once per stint until it cools;
   - fuel thresholds: 5 laps and 2 laps left (once each per stint) — complements the existing low-fuel warning;
   - position: a change held `PositionHoldSeconds` is called mid-lap rather than at the line, under the rules in 4.
   Mid-lap calls share the strategy budget: at most 2 strategy calls per lap (end-of-lap included).
4. **Position calls take turns.** A change of 2 or more places is called at once. Single-place changes are summed
   and called at most every 2 laps ("Up 1, P5."). Pit, tyre, fuel and heat calls always outrank position.
5. **Coach calls setting** (`Coach.Mode`: `on` (default) | `big` | `off`; Settings field and tray submenu).
   `big` speaks a coach call only when the top corner loss is at least `Coach.BigLossSeconds` (default 0.5 s), and
   always for a new personal best. `off` speaks no coach calls (analysis, overlay and personal bests unchanged).
6. **Plural fix:** "fuel for 1 laps" → "fuel for 1 lap" in the radio check and everywhere a lap count is spoken.

Not in this round: the AI model returning empty replies (a configuration issue, investigated separately).

## Structure (for the builder)

- **Forza:** extend `ForzaPacket`/`ForzaPacketParser` with the fields above. `ForzaFrameMapper` maps them.
  `ForzaPacketWriter`/`ForzaPacketBuilder` write them for tests and the simulator.
- **Core/Strategy:** `StrategyMonitor` grows into (or is wrapped by) a `RaceStrategist` that keeps stint history
  and owns the rules for goals 1–5. Each rule is a small, separately testable class or method. `Debrief` (input
  builder + `RuleDebrief` + `AiDebrief` with fallback, following the `FallbackCoach` pattern) covers goal 6.
- **Session:** `EngineerSession` feeds frames, completed laps and lap reports to the strategist, enqueues its
  utterances, exposes `RadioCheck()` and `RequestDebrief()`, adds strategy fields to `OverlayState`, and raises a
  `DebriefReady` event.
- **Config:** new keys under `StrategySettings` (thresholds above, `TyreLimit`, `RadioCheckHotkey`,
  debrief settings). The README config table is updated.
- **App:** hotkey registration next to the existing overlay hotkeys, tray item "Race length…" and "Debrief now",
  overlay strategy row and debrief panel, and Settings fields for the hotkey and a strategist on/off switch.
- **Cli:** `replay --strategy [--race-laps N]` prints strategist calls with lap and time, plus the debrief.
- **Simulator:** `SyntheticTrack` gains optional pace fade, wear and fuel use, puddles and position changes, so
  end-to-end tests cover each goal.

## Left to the builder

- Exact thresholds beyond the defaults above. Tune them with `re.exe replay --strategy` on real recordings.
- Template wording, as long as it's short, radio-style and goes through `SpeechText`.
- How the debrief JSON is shaped, within the validation rules.
- Whether `StrategyMonitor` is renamed or wrapped.

## Risks

- **No test data yet for two goals.** A scan of the existing recordings (28 files) shows P1 throughout and no
  puddle data in the four largest. Position changes and the wet warning need a recorded race against other cars and
  a wet race before tuning. Until then, synthetic tests only.

- **Puddle depth** may always be 0 in FM8 or only appear in some conditions. Check it on a wet recording first. If
  it's dead, goal 5 is dropped rather than faked.
- **Position changes** in FM8 may jitter at the start and in close racing. The 3 s hold and per-lap combining are
  meant to handle that. Verify on a recorded race.
