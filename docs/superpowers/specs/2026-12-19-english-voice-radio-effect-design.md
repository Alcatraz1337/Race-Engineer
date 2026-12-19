# English engineer + team-radio effect

## Intent

The Chinese Kokoro voices sound robotic; the English Kokoro voices (ids 0–2) sound natural.
So the engineer switches to English, everywhere, and every call gets a team-radio sound:
band-limited, slightly crunchy, with a chirp before it. The goal is a race engineer that
sounds like a person on the radio, not a screen reader.

## Goals

- Every spoken line and every user-facing string is English (coach, warnings, overlay, HUD
  labels, tray menu, dialogs, first-run help, CLI defaults, README).
- Default voice is an English Kokoro voice; an existing config pointing at a Chinese voice is
  migrated automatically.
- Every call plays through a radio filter with a start chirp and an end click, both toggleable.
- Pre-synthesis keeps working: prepared/prewarmed lines play instantly with the effect applied.

## Non-goals

- Keeping Chinese, or a language setting. Chinese is replaced (user's decision).
- A male English voice (needs the older Kokoro v1.0 model; possible later change).
- Cloud TTS.

## Anti-goals

- Copying F1's actual radio sound. The chirp is original, synthesized in code.
- Making warnings late: the effect must not add synthesis latency on the hot path.
- The AI coach inventing numbers: the grounding check stays as strict as today.

## Approaches

**English:** (picked) rewrite the strings in place, keeping the current split of compact
display text vs. a `SpeechText.ForSpeech` pass that turns it into words for TTS. Rejected: a
localization/resource layer keeping both languages — the user chose replace, so it is
machinery with no user.

**Radio effect:** (picked) pure C# DSP on the float samples plus a synthesized chirp, applied
once when a line is prepared. Rejected: a recorded beep file (asset to source/license, and it
tempts copying the real F1 sound); an audio-effects library such as full NAudio DSP
(dependency for a filter that is ~50 lines).

**Order:** English first, then radio effect.

## Design — Part 1: English

### Coach lines (`Core/Coaching/Coaches.cs`, `RuleCoach`)

Short radio-style English. Display text keeps digits; examples (display → spoken):

- `1:48.3, 4 tenths off your best. Lost it into T4, braked 10m early. Brake later.`
  → "One forty-eight point three, four tenths off your best. Lost it into turn four, braked ten metres early. Brake later."
- New best: `New best, 1:47.9, 3 tenths quicker. Keep that rhythm.` / `... T3: brake a bit later.`
- Tied: `1:48.3, matched your best. Hold that.`
- First reference: `1:48.3, saved as reference. Comparing from next lap.`
- No reference: `1:48.3. Comparing from next lap.`
- No clear loss: `1:48.3, 2 tenths off last lap, nothing big in the corners.`
- Problems/actions map 1:1 from today's causes: early brake ("braked 10m early, brake later"),
  late brake + slow apex ("braked late, 5 km/h slow at the apex, brake earlier"), slow apex
  ("5 km/h slow at the apex, carry more speed"), late throttle ("throttle 15m late, get on it
  earlier"), fallback ("lost 3 tenths").

### Number helpers (`Core/Coaching/SpeechText.cs`)

- `LapTime`: `1:48.3`, or `48.3s` under a minute.
- `Gap`: `< 0.05` → `under a tenth`; `< 0.95` → `N tenths` (`1 tenth` singular); else `1.2s`.
- `Meters`: `<10` → `7m`; `10–19` → `10m` style rounded to 5 (`a dozen metres` is not needed;
  builder may choose); `≥20` → rounded to 5.
- `Kmh`: `5 km/h`.
- `ForSpeech` (English): `T4` → `turn 4`; `1:48.3` → `one forty-eight point three` (minutes,
  then two-digit seconds read as a number, `1:05.2` → `one oh five point two`); `48.3s` →
  `forty-eight point three seconds`; `1.2s` → `one point two seconds`; `10m` → `ten metres`;
  `km/h` → `kilometres per hour`; remaining integers/decimals → English words. Number words
  are generated in code (small `NumberWords` helper); don't rely on the phonemizer reading digits.

### AI coach (`AiCoach`)

- System prompt rewritten in English, same rules: one or two sentences, ≤ ~20 words, only
  corners/numbers present in the input JSON, concrete actions, gaps as "4 tenths"/"1.2s",
  copy `lapTime` verbatim, digits not words, corners as `T4`, short praise on new PB, go easy
  on race-start laps, no filler.
- `AiSettings.MaxChars` default raised to ~140 (English is longer per idea than Chinese).
- `Validate`: replace the "not chinese" check with "not english" (reject any CJK, require
  Latin letters). Number grounding unchanged; "4 tenths" is already covered by the `abs*10`
  allowance. Small integers ≤ 3 stay allowed ("two corners").

### Warnings (`Core/Strategy/StrategyMonitor.cs`)

- Fuel: `Not enough fuel to finish this lap.` / `Fuel for 2 more laps.`
- Tyres: `Front-left at 70% wear, look after it.` (names: front-left, front-right,
  rear-left, rear-right; percent instead of 成). `ForSpeech` reads `70%` as "seventy percent".

### Status and UI strings

`EngineerSession` status/lap-rejected/corner notes, `EngineHost` error, `OverlayWindow`
(.xaml and .cs), `ApiKeyWindow` (.xaml and .cs), `App.xaml.cs` (tray menu, first-run help,
model download prompt, balloons, hotkey conflict), CLI `say` default line, README.
Overlay corner notes: `early brake 15m`, `apex -5`, `late throttle 12m`.

### Voice config (`EngineerConfig.cs`, `Speech/Speakers.cs`)

- `KokoroSpeakerId` default `0`; doc comment: 0 American female (maple), 1 American female
  (sol), 2 British female (vale).
- Migration on load: if `KokoroSpeakerId >= 3`, set it to `0` and save.
- `KokoroSpeaker` loads `lexicon-us-en.txt` (plus `lexicon-zh.txt` if present, harmless) so
  English words are pronounced from the lexicon. Speaker-id 2 (British) may sound better with
  `lexicon-gb-en.txt`; builder's call whether to pick the lexicon by speaker.
- `WindowsSpeaker` fallback picks an `en-*` voice (prefer en-GB/en-US) instead of zh-CN.
- Download prompt text: "English voice model (~150 MB)".

### Tests

`CoachingTests` and `SessionTests` assertions move to the English strings; add tests for
`ForSpeech` English number reading, `Gap`/`Meters` formatting, the AI validator's English
check, and the speaker-id migration.

## Design — Part 2: Radio effect

### Behaviour

Every call: chirp → filtered voice → short click. Applies to Kokoro and the Windows fallback.

### Settings (`SpeechSettings`)

- `RadioEffect` (bool, default true): band-pass + saturation + hiss on the voice.
- `RadioBeep` (bool, default true): start chirp and end click.

### DSP (new `Speech/RadioEffect.cs`, pure function on `float[]` + sample rate)

- Band-pass ~300 Hz – 3.4 kHz (two cascaded biquad high-passes and low-passes, i.e. 4th order).
- Gentle saturation (tanh drive ~2–3, then normalize to the input peak).
- Low-level white/pink noise under the voice (~-40 dB), with a few ms fade in/out.
- Chirp: original two-tone burst, e.g. ~1.6 kHz then ~2.2 kHz, ~60 ms each, short gap,
  soft attack/decay; sent through the same band-pass so it sits in the radio. ~120 ms of
  near-silence + hiss before the voice ("key-up").
- End click: ~30 ms squelch tail (filtered noise burst, fast decay).
- Exact frequencies/levels are the builder's to tune by ear; keep total added length ≲ 350 ms.

### Integration

- Kokoro: apply in `Prepare` after `Generate`, so cached/prewarmed samples already contain the
  effect; `PreparedDuration` then includes chirp/tail automatically (scheduler stays accurate).
- Windows fallback: decode the WAV stream to float samples, apply, play through
  `AudioPlayer.PlayAsync(float[], ...)`.
- CLI `say` plays with the effect; add `--dry` to hear it without (optional, builder's call).

### Tests

Unit tests on `RadioEffect`: output length = input + chirp + tail; energy below 200 Hz and
above 5 kHz strongly reduced on a white-noise input; no samples outside [-1, 1]; effect off
returns the input unchanged.

## Left to the builder

Exact English wording beyond the examples (keep it short, engineer-like), DSP tuning values,
lexicon-per-speaker choice, whether `say` gets a `--dry` flag.
