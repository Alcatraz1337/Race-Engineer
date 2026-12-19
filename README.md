# RaceEngineer · telemetry race engineer

A "radio engineer" for Forza Motorsport (2023): after every lap it compares the lap with your previous lap and your
personal best corner by corner, tells you the one or two things most worth fixing over a team-radio style voice, and
shows them on a transparent overlay. Design docs:
[docs/design/2026-12-19-race-engineer-design.md](docs/design/2026-12-19-race-engineer-design.md),
[docs/superpowers/specs/2026-12-19-english-voice-radio-effect-design.md](docs/superpowers/specs/2026-12-19-english-voice-radio-effect-design.md).

## Quick start

```powershell
# 1. Build (needs the .NET 10 SDK)
dotnet publish src/RaceEngineer.App -c Release -o publish/app
dotnet publish src/RaceEngineer.Cli -c Release -o publish/app

# 2. (Optional) set an AI key; without one the coach uses rule-based lines.
#    Easiest: tray icon → Settings → AI coach (any provider). Or for the default Vercel AI Gateway:
publish\app\re.exe set-key <Vercel AI Gateway key>
publish\app\re.exe test-ai          # see the AI's reply and latency

# 3. Run the tray app
publish\app\RaceEngineer.exe
```

The first run shows setup instructions; if the English voice model isn't installed yet, it offers to download it
(~150 MB, CPU only).

### FM8 settings

Settings → Gameplay & HUD → UDP Race Telemetry:

- Data Out: On
- IP address: `127.0.0.1`, port: `5300` (must match `UdpPort` in the config)

Run the game in **borderless window** mode; exclusive fullscreen covers the overlay.

### Hotkeys and tray

| Action | Default |
|---|---|
| Show/hide overlay and HUD (temporary, doesn't change tray settings) | `Ctrl+Shift+F9` |
| Overlay interactive (drag it, delete the PB); press again to go back to click-through | `Ctrl+Shift+F10` |
| Radio check (the strategist reports fuel, tyres, pace and position) | `Ctrl+Shift+F11` |
| Race start (counts race laps from the next start/finish line; press it at the green flag) | `Ctrl+Shift+F12` |

Tray menu: **Settings…** (also on double-click, or start `RaceEngineer.exe --settings`), voice on/off, overlay on/off,
HUD on/off, overlay interactive, race length, coach calls (on / big mistakes only / off), debrief now, AI coach settings, open config file, reload config, open data folder, exit.

### Settings window

Every config key is editable there, grouped into General, AI coach, Voice, Overlay, HUD, Strategy, Analysis and Call
timing. Values are checked as you type; Apply/Save writes only what you changed and restarts the engine (overlay and HUD
are rebuilt when their look or hotkeys change). The restart resets the race-start mark and the strategist's state (the
race length is kept), so mid-race change the coach mode from the tray's **Coach calls** instead. Hotkeys are recorded by
clicking the box and pressing the combination.

**AI coach** works with any of three API formats:

| Format | Endpoint | Typical providers |
|---|---|---|
| OpenAI-compatible · Chat Completions | `POST {base}/chat/completions` | Vercel AI Gateway, OpenAI, OpenRouter, Gemini, Groq, DeepSeek, Mistral, xAI, Ollama, LM Studio, vLLM |
| OpenAI Responses-compatible | `POST {base}/responses` | OpenAI, Azure OpenAI v1, OpenRouter, other Responses servers |
| Anthropic Messages | `POST {base}/messages` (`x-api-key`) | Anthropic |

Pick a provider preset (fills base URL and format) or "Custom endpoint". The model drop-down is filled from
`GET {base}/models` with the ↻ button; the search box filters it, and you can still type any model id. "Test connection"
sends one short request with the unsaved values and shows the reply and latency. Local servers (localhost) need no key.

### Reading the overlay

The left colour bar and deltas use timing-screen colours: **purple** = new personal best, **green** = faster than the
reference, **amber** = slower. Below that: the three corners where you lost the most (early/late braking in metres,
apex speed difference, throttle early/late), the latest engineer call, fuel laps remaining, the four tyre temperatures
(numbers) and remaining tread (thin bars).

### Race strategist

On top of the per-corner coaching, a rule-based strategist watches the whole race and speaks at most **two** strategy
calls per lap, mid-lap and end-of-lap combined (warnings are not capped):

- **Pace**: a tyre-fade call when your clean laps slow down steadily, a consistency note when they are within
  `ConsistencyWindowSeconds`, and a note when a mistake cost a lap a clear amount, with the corner. Rewinds, pauses
  and partial laps never count towards trends.
- **Fuel and tyres**: laps left on fuel and on the worst tyre, and a pit window. Set the race length with the tray's
  **Race length…** (laps; empty = unknown) and the strategist plans the stop for the laps still to go, also when you
  set it in the middle of a race.
- **During the lap**: about every 5 s the strategist checks tyre wear (at each `TireWearWarnings` level, default 50 %
  and 70 %; levels at or above `TyreLimit` are left to the limit warning), sustained heat (an axle above `Hud.TyreHot`
  for 20 s within a lap) and fuel (5 and 2 laps left; a level at or below `FuelLapsWarning` is left to the lap-end
  warning, so by default only the 5-lap call) and calls it right away instead of waiting for the line. With a race
  length set the fuel call is only made when the fuel won't last (`Fuel for 4 laps, 5 to go.`). A rewind never
  repeats a call.
- **Position**: gains and losses, once they have held for `PositionHoldSeconds`, with the likely cause. A move of two
  or more places is called as soon as it is stable; single places take turns, at most one every 2 laps, so a
  side-by-side fight isn't called every swap.
- **Race start** (`Ctrl+Shift+F12`, `Strategy.RaceStartHotkey`): marks the start so the overlay can show `lap 4/15`
  and the race length is counted from there. Pressed while already driving, the lap in progress isn't counted. A
  race restart (the race clock resets after race laps were counted) starts the count again from the grid lap.
  **Race length…** in the tray (laps; 0 = unknown) is confirmed on the radio and survives a settings reload.
- **Wet track**: puddles on a corner, repeated every `WetRepeatLaps` laps.
- **Radio check** (`Ctrl+Shift+F11`, `Strategy.RadioCheckHotkey`): an on-demand status line. It doesn't count towards
  the radio budget.
- **Debrief**: after a pause longer than `DebriefAfterSeconds` (and enough clean laps), or from the tray's
  **Debrief now**, a short written session summary is shown under the radio line and spoken once you are parked. The
  AI writes it when one is configured and reachable; otherwise a rule-based summary is used. Debriefs are saved as
  text files in `%LOCALAPPDATA%\RaceEngineer\debriefs\`.

The overlay gets a strategy row under the fuel figure (`lap 4/15 · P3 · fuel 8.5 laps · Front-left 12 laps · pace +0.12 s/lap ·
box L14`, only the parts that are known; the race lap shows once the race length is set). `Strategy.Enabled = false` turns off all of this (calls, radio check,
automatic debrief, the row, the mid-lap wear/heat/fuel calls); only the lap-end low-fuel warning stays on.

### HUD

A live gauge strip centred near the bottom of the screen (tray menu "HUD"; draggable in interactive mode):

- **G meter** (left): the dot shows the force you feel — braking pushes it up, a right-hander pushes it left; the trail
  fades over ~1.2 s. Inner ring 1 G, outer ring 2 G.
- **Shift lights + input trace** (centre): a row of segments that light up with RPM, green to amber to red; at the shift
  point (`Hud.ShiftAt`, default 93% of the tach maximum; FM8's limiter is ~95%) with the throttle down, the whole bar
  flashes blue. Below: the last 6 s of throttle (green), brake (red), steering (white, centre line = straight), two
  bars for current throttle/brake, and gear, speed and RPM on the right.
- **Tyre temps + suspension** (right): top-down car with four tyres coloured by temperature
  (blue < 65 °C < green < 105 °C < amber < 120 °C < red); the bar outside each tyre is damper compression, amber near
  the end of travel, red when bottomed out.

### Voice

The engineer speaks English through Kokoro (on CPU), with a team-radio effect: a two-tone chirp, a band-limited and
slightly crunchy voice, and a squelch click at the end. If Kokoro can't load, the built-in Windows English voice is used.
With `Speech.Engine` = `online` the voice comes from a Vercel AI Gateway speech model instead, using `AI_GATEWAY_API_KEY` or
the saved AI key when the AI base URL is the gateway; on any failure it uses the local voice and retries a minute later.

## Building the installer

```powershell
winget install JRSoftware.InnoSetup      # once
.\installer\build-installer.ps1          # tests, self-contained publish, then the installer
```

Output: `publish\installer\RaceEngineer-Setup-<version>.exe` (~60 MB; users don't need .NET installed). The version
comes from `Directory.Build.props`, or pass `-Version 1.2.0`. The installer installs per user by default (no admin
prompt), adds a Start menu shortcut, and optionally a desktop shortcut and start-with-Windows. Upgrades install over the
old version; uninstall asks before deleting `%LOCALAPPDATA%\RaceEngineer`. Keep the `AppId` in
`installer\RaceEngineer.iss` unchanged between releases. The installer is unsigned, so Windows SmartScreen will warn
until it is code-signed.

## Testing without the game

```powershell
re.exe simulate --laps 6 --speed 4     # sends a synthetic track to UDP 5300; the tray app analyses and speaks as usual
re.exe say "1:48.3, 4 tenths off your best."   # hear a line through the voice and radio effect
```

## Tuning thresholds from real recordings

By default the tray app records every session's raw UDP packets to `%LOCALAPPDATA%\RaceEngineer\recordings`
(kept 30 days, at most 5 GB; turn off with `AutoRecord`). You can also record on its own:

```powershell
re.exe record                           # Ctrl+C to stop
re.exe replay <file.rerc>               # list every lap
re.exe replay <file.rerc> --coach       # full analysis: per-corner table + what the coach would say
re.exe replay <file.rerc> --coach --ai --tts   # with AI and real speech, at real-time speed
re.exe replay <file.rerc> --strategy --race-laps 20   # what the race strategist would say, with a 20-lap race
```

`replay --coach` uses a temporary database by default, so your personal bests are untouched; add `--db` to use the real
one. Corner detection and comparison thresholds live in the config's `Analysis` section, announcement timing in
`Scheduler`.

## Configuration

`%LOCALAPPDATA%\RaceEngineer\config.json`; after editing, click "Reload config" in the tray. Main settings:

| Setting | Meaning |
|---|---|
| `UdpPort` | default 5300 |
| `Hud` | `Enabled`, `Left`/`Top` (`null` = centred), `Scale`, `Opacity`, `ShiftAt`, `TraceSeconds`, `TyreCold`/`TyreHot` |
| `ForwardTo` | e.g. `"127.0.0.1:5301"` forwards raw packets to SimHub etc.; `null` = off |
| `Ai.Enabled` | `false` = rule-based lines only, no network |
| `Ai.Format` | `ChatCompletions` (default), `Responses` or `AnthropicMessages` |
| `Ai.BaseUrl` | up to `/v1`, default `https://ai-gateway.vercel.sh/v1` |
| `Ai.Model` | default `anthropic/claude-haiku-5.5` (via Vercel AI Gateway) |
| `Ai.MaxOutputTokens` / `Ai.Temperature` | default 150 / 0.4; `null` temperature = not sent (some reasoning models reject it) |
| `Ai.TimeoutSeconds` | default 4; on timeout the rule-based line is used |
| `Speech.Engine` | `kokoro` (default), `windows` (built-in voice, less memory) or `online` (Vercel AI Gateway speech models; falls back to the local voice when offline) |
| `Speech.OnlineModel` / `OnlineVoice` | gateway speech model and voice, default `openai/tts-1` / `onyx`; any speech model id works (ElevenLabs, Gemini TTS, MAI-Voice, Grok…) |
| `Speech.OnlineInstructions` | optional speaking-style directions for models that take them |
| `Speech.OnlineTimeoutSeconds` | slower replies use the local voice instead, default 8 |
| `Speech.KokoroSpeakerId` | 0 maple (US female, default), 1 sol (US female), 2 vale (British female) |
| `Speech.Volume` / `Speech.Speed` | volume 0–1 / speaking speed |
| `Speech.RadioEffect` | team-radio voice filter, default `true` |
| `Speech.RadioBeep` | chirp before each call and click after, default `true` |
| `Speech.KokoroUnloadAfterSeconds` | unload the voice model after this many idle seconds to save memory, default 30; 0 = keep loaded |
| `Strategy.FuelLapsWarning` | warn when fewer than this many laps of fuel are left, default 2 |
| `Strategy.TireWearWarnings` | tyre wear warning levels, default 0.5 / 0.7 (called mid-lap) |
| `Strategy.Enabled` | race strategist on/off (live calls, radio check, debrief, overlay row), default `true`; only the lap-end low-fuel warning stays on |
| `Strategy.PaceFadeSecondsPerLap` / `PaceMinLaps` | tyre-fade call when clean laps slow by this much per lap (default 0.25) over at least this many laps (default 4) |
| `Strategy.ConsistencyWindowSeconds` | laps within this many seconds count as consistent, default 0.25 |
| `Strategy.TyreLimit` | tyre wear the pit window is planned around, default 0.85 |
| `Strategy.ProjectionWarnLaps` | warn when fuel or tyres end within this many laps, default 3 |
| `Strategy.MistakeLossSeconds` | a lap that lost more than this to one corner counts as a mistake, default 0.3 |
| `Strategy.PositionHoldSeconds` | a position change must hold this long before it is called, default 3 |
| `Strategy.PuddleDepth` / `WetRepeatLaps` | puddle depth that counts as wet (default 0.2) / laps before a wet warning repeats (default 5) |
| `Strategy.RadioCheckHotkey` | default `Ctrl+Shift+F11` |
| `Strategy.RaceStartHotkey` | default `Ctrl+Shift+F12` |
| `Coach.Mode` | `on` (default), `big` = speak the coach line only for a corner losing at least `Coach.BigLossSeconds`, `off` = no coach calls and no AI request; also in the tray's **Coach calls**. Warnings and strategy calls are unaffected |
| `Coach.BigLossSeconds` | loss that counts as a big mistake in `big` mode, default 0.5 |
| `Strategy.DebriefAfterSeconds` / `DebriefMinLaps` | pause length that triggers the debrief (default 120) / clean laps needed (default 3) |
| `Strategy.DebriefMaxChars` / `DebriefTimeoutSeconds` | debrief length limit (default 400) / AI timeout before the rule debrief is used (default 15) |
| `Overlay.Layout` | `vertical` (default) or `horizontal`: a wide strip that docks above the HUD |
| `Overlay.*` | position, background opacity, scale, hotkeys |

The AI key is stored in the config encrypted with Windows DPAPI, so only your Windows user can decrypt it. The
`AI_GATEWAY_API_KEY` environment variable takes priority for the Vercel AI Gateway and is used when no key is saved;
it does not override a key saved for another provider.

## Where data lives

`%LOCALAPPDATA%\RaceEngineer\`: `config.json`, `race-engineer.db` (personal bests + corner maps), `recordings\`,
`logs\`, `models\`, `debriefs\`.

## How it works (short)

- **Position from coordinates only**: every point of a new lap is projected onto the reference lap's path; steering
  input isn't used (controller input is too noisy).
- **Corner detection**: on the reference lap, "braking zone (or lift) + the speed dip after it" is a corner. T1, T2…
  are stored per car + track + class/PI and matched by coordinates afterwards.
- **Valid laps**: FM8 doesn't say whether a lap is invalid, so heuristics are used (laps with rewinds, pauses,
  teleports or the wrong distance don't count). The standing-start first lap of a race is announced but never becomes
  the reference.
- **Coach**: the AI only gets the numbers for the corners with the biggest gains/losses; its reply is checked — it may
  only mention corners and numbers from the data, must be English and at most 140 characters. If it fails the check,
  times out or there's no network, the rule-based line is used.
- **Timing**: calls only go out on a straight with room (full throttle, no brake, speed not dropping, and far enough
  from the next braking point for the actual audio length). At most one coach call per lap; warnings go first; stale
  calls are dropped.

## Development

```powershell
dotnet test        # unit tests + end-to-end test on a synthetic track
```

Projects: `Core` (game-agnostic: laps, analysis, coach, scheduler, strategy, storage, radio effect), `Forza` (FM8
parsing/data source), `Speech` (Kokoro / Windows voice), `App` (tray + overlay), `Cli` (`re.exe`).
Supporting AC EVO / ACC later only needs a new `IDataSource` adapter.
