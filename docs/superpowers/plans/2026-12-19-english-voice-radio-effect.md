# English Engineer + Team-Radio Effect Implementation Plan

> **For agentic workers:** REQUIRED SUB-SKILL: Use superpowers:subagent-driven-development or superpowers:executing-plans to implement this plan task-by-task. Steps use checkbox (`- [ ]`) syntax for tracking.

**Goal:** Replace every Chinese spoken line and UI string with English, default to an English Kokoro voice, and play every call through a synthesized team-radio effect with a start chirp.

**Architecture:** Display text stays compact with digits (`1:48.3, 4 tenths off your best. Lost it into T4…`); `SpeechText.ForSpeech` converts it to English words for TTS. A pure DSP function `RadioEffect.Apply` in Core runs once per prepared line (inside `KokoroSpeaker.Prepare` and the Windows fallback), so cached lines already carry the effect.

**Tech Stack:** .NET 10, C#, xUnit, sherpa-onnx Kokoro (`kokoro-int8-multi-lang-v1_1`), NAudio.WinMM, WPF/WinForms tray.

**Spec:** `docs/superpowers/specs/2026-12-19-english-voice-radio-effect-design.md`

## Global Constraints

- No Chinese anywhere user-facing when done: the Task 5 grep over `src/**/*.cs`, `src/**/*.xaml`, `README.md` returns nothing.
- No new NuGet packages. The radio sound is synthesized in code; no audio asset files. The chirp is original, not a copy of F1's sound.
- English wording style: short engineer radio calls; British-neutral spelling "metres", "tyre".
- `KokoroSpeakerId` default `0`; ids 0 maple (US F), 1 sol (US F), 2 vale (GB F).
- `AiSettings.MaxChars` default `140`; AI prompt asks for ≤ ~20 words.
- `RadioEffect` and `RadioBeep` settings, both default `true`. Added length ≤ 350 ms.
- Pre-synthesis must keep working: the effect is applied before caching, never at play time for Kokoro.

## Review Focus

1. Windows fallback voices run at 16 kHz/22.05 kHz, not 24 kHz — the effect must use the real sample rate (test at 16000 in Task 6).
2. Singular/plural: `1 tenth`, `1 more lap`, `1 metre` must not read "1 tenths"/"1 more laps" (tests in Tasks 1 and 2).
3. An existing config with `KokoroSpeakerId` 58 must come up English without the user editing anything, and an out-of-range negative id too (Task 4).
4. Very short or empty sample arrays (a one-word line, or a failed synthesis returning 0 samples) must not throw in `RadioEffect.Apply` (Task 6).
5. AI replies that write numbers as words ("four tenths") slip past the digit grounding check; acceptable, but a reply with any CJK must be rejected (Task 3).

---

### Task 1: English number words and `SpeechText`

**Files:**
- Create: `src/RaceEngineer.Core/Coaching/NumberWords.cs`
- Modify: `src/RaceEngineer.Core/Coaching/SpeechText.cs` (replace Chinese helpers wholesale; remove `Integer`/`Decimal` Chinese digit code)
- Test: `tests/RaceEngineer.Tests/CoachingTests.cs` (replace the `SpeechText` tests at the top of the file)

**Interfaces:**
- Produces:
  - `NumberWords.Integer(long n) -> string` ("forty-eight", "one hundred and five", "minus five")
  - `NumberWords.Decimal(string digits) -> string` ("0.4" → "zero point four")
  - `SpeechText.LapTime(float seconds) -> string`, `Gap(float) -> string`, `Meters(float) -> string`, `Kmh(float) -> string`, `ForSpeech(string) -> string` (same names as today, English output)

- [ ] **Step 1: Write the failing tests**

```csharp
[Theory]
[InlineData(108.31f, "1:48.3")]
[InlineData(45.04f, "45.0s")]
public void Lap_time_format(float s, string expected) => Assert.Equal(expected, SpeechText.LapTime(s));

[Theory]
[InlineData(0.41f, "4 tenths")]
[InlineData(-0.2f, "2 tenths")]
[InlineData(0.12f, "1 tenth")]
[InlineData(0.02f, "under a tenth")]
[InlineData(1.26f, "1.3s")]
public void Gap_format(float s, string expected) => Assert.Equal(expected, SpeechText.Gap(s));

[Theory]
[InlineData(7f, "7m")]
[InlineData(-14f, "15m")]
[InlineData(23f, "25m")]
public void Meters_format(float m, string expected) => Assert.Equal(expected, SpeechText.Meters(m));

[Theory]
[InlineData(0, "zero")]
[InlineData(15, "fifteen")]
[InlineData(48, "forty-eight")]
[InlineData(105, "one hundred and five")]
[InlineData(2010, "two thousand and ten")]
[InlineData(-5, "minus five")]
public void Number_words(long n, string expected) => Assert.Equal(expected, NumberWords.Integer(n));

[Fact]
public void For_speech_reads_english()
{
    Assert.Equal("one forty-eight point three, four tenths off your best. Lost it into turn four, braked fifteen metres early.",
        SpeechText.ForSpeech("1:48.3, 4 tenths off your best. Lost it into T4, braked 15m early."));
    Assert.Equal("one oh five point two", SpeechText.ForSpeech("1:05.2"));
    Assert.Equal("forty-five point zero seconds", SpeechText.ForSpeech("45.0s"));
    Assert.Equal("one point three seconds, five kilometres per hour slow", SpeechText.ForSpeech("1.3s, 5 km/h slow"));
    Assert.Equal("one metre", SpeechText.ForSpeech("1m"));
    Assert.Equal("Front-left at seventy percent wear.", SpeechText.ForSpeech("Front-left at 70% wear."));
    Assert.Equal("Fuel for two more laps.", SpeechText.ForSpeech("Fuel for 2 more laps."));
}
```

- [ ] **Step 2: Run tests to verify they fail**

Run: `dotnet test tests/RaceEngineer.Tests --filter "FullyQualifiedName~SpeechText|FullyQualifiedName~Number_words|FullyQualifiedName~Lap_time|FullyQualifiedName~Gap_format|FullyQualifiedName~Meters_format|FullyQualifiedName~For_speech"`
Expected: compile error (`NumberWords` missing) / FAIL on Chinese output.

- [ ] **Step 3: Implement `NumberWords` and the English `SpeechText`**

Rules the tests don't fully pin:
- `ForSpeech` order: lap times (`(\d+):(\d{2})\.(\d)` → minutes word + seconds; seconds `00`–`09` read "oh oh"/"oh N", else as a number; then "point" + tenth), corners (`T4` → "turn four"), `km/h` → "kilometres per hour" **before** the metre rule, `Nm` → "N metres" ("metre" when N is 1), `Ns` → "N seconds" ("second" when 1), `N%` → "N percent", then remaining decimals/integers to words.
- `Gap`: `< 0.05` "under a tenth"; `< 0.95` round(s×10) → "1 tenth" or "N tenths"; else `0.0` + "s".
- `Meters`: `< 10` exact; else nearest 5. `Kmh`: `"{round(|v|)} km/h"`.

- [ ] **Step 4: Run tests to verify they pass**

Run: same command as Step 2. Expected: PASS.

- [ ] **Step 5: Commit**

```bash
git add src/RaceEngineer.Core/Coaching/NumberWords.cs src/RaceEngineer.Core/Coaching/SpeechText.cs tests/RaceEngineer.Tests/CoachingTests.cs
git commit -m "feat: English number words and speech text"
```

---

### Task 2: English rule coach, warnings and session status

**Files:**
- Modify: `src/RaceEngineer.Core/Coaching/Coaches.cs` (`RuleCoach.Advise`, `Problem`, `Action`)
- Modify: `src/RaceEngineer.Core/Strategy/StrategyMonitor.cs` (fuel and tyre warnings, `TireNames`)
- Modify: `src/RaceEngineer.Core/EngineerSession.cs` (status strings, `Describe`, corner notes)
- Test: `tests/RaceEngineer.Tests/CoachingTests.cs`, `tests/RaceEngineer.Tests/SessionTests.cs`

**Interfaces:**
- Consumes: `SpeechText.LapTime/Gap/Meters/Kmh` (Task 1).
- Produces: no new signatures; English strings.

Exact copy (spec):
- Worst corner: `{t}, {gap} off your best. Lost it into {T}, {problem}.` (`last lap` instead of `your best` when comparing to previous; `quicker than` when delta < 0: `{t}, {gap} quicker than last lap, …`)
- No clear loss: `{t}, {gap} off your best, nothing big in the corners.`
- New best: `New best, {t}, {gap} quicker. Keep that rhythm.` / `New best, {t}, {gap} quicker. {T}: {action}.`
- Tied: `{t}, matched your best. Hold that.` First reference: `{t}, saved as reference. Comparing from next lap.` No reference: `{t}. Comparing from next lap.`
- Problems: `braked {m} early, brake later` · `braked late, {kmh} slow at the apex, brake earlier` · `{kmh} slow at the apex, carry more speed` · `throttle {m} late, get on it earlier` · `lost {gap}`.
- Actions: `brake a bit later` · `brake earlier, carry more speed` · `carry more apex speed` · `get on the throttle earlier` · `find a bit more`.
- Fuel: `Not enough fuel to finish this lap.` · `Fuel for 1 more lap.` · `Fuel for {n} more laps.`
- Tyres: `{Front-left|Front-right|Rear-left|Rear-right} at {pct}% wear, look after it.` with pct = round(wear×100).
- Status: `Waiting for telemetry…` · `Receiving` · `No telemetry (menu/paused, or Data Out is off)` (keep any port/extra info the current string has) · `Personal best deleted` · `Lap {n} not counted ({reason})`; reasons `incomplete`, `rewind used`, `paused mid-lap`, `position reset`, `wrong distance`, `no lap time`. Corner notes: `early brake {m}m` / `late brake {m}m`, `apex {+0;-0}`, `late throttle {m}m` / `early throttle {m}m`.

- [ ] **Step 1: Update the tests to English**

In `CoachingTests`:
```csharp
Assert.Equal("1:48.3, 4 tenths off your best. Lost it into T4, braked 15m early, brake later.", RuleCoach.Advise(r)); // Rule_coach_names_worst_corner_and_fix
Assert.Contains("6 km/h slow at the apex", …);   // was 弯心慢了6公里
Assert.Contains("throttle 25m late", …);         // was 给油晚了25米
Assert.Contains("throttle 35m late", …);         // Rule_coach_picks_the_biggest_cause
Assert.StartsWith("New best, 1:39.8, 2 tenths quicker", …);
Assert.Contains("3 tenths quicker than last lap", …);
Assert.Equal("New best, 1:39.8, 1 tenth quicker. Keep that rhythm.", …);
Assert.Equal("New best, 1:39.8, 1 tenth quicker. T2: brake a bit later.", …);
Assert.True(RuleCoach.Advise(r).Length <= 110, RuleCoach.Advise(r)); // Rule_coach_stays_short
```
In `SessionTests`:
```csharp
Assert.Equal(["Fuel for 1 more lap."], m.OnLapCompleted(Lap(0.6f, 0.39f)));
Assert.Contains("Not enough fuel to finish this lap.", m.OnLapCompleted(Lap(0.35f, 0.12f)));
Assert.Equal(["Front-left at 72% wear, look after it."], m.OnLapCompleted(Lap(0.12f, 0.12f, wear: 0.72f)));
Assert.Contains("saved as reference", advice[0]);
Assert.Contains("early", advice[1]);
```
Replace the other Chinese literals in `SessionTests` (lines ~40, ~111) with `"1:48.3, 4 tenths off your best. Lost it into T4."` and `"Short line"`.

- [ ] **Step 2: Run tests to verify they fail**

Run: `dotnet test tests/RaceEngineer.Tests --filter "FullyQualifiedName~CoachTests|FullyQualifiedName~SessionTests"`
Expected: FAIL (Chinese output).

- [ ] **Step 3: Rewrite the strings in `Coaches.cs`, `StrategyMonitor.cs`, `EngineerSession.cs` to the copy above**

- [ ] **Step 4: Run tests to verify they pass**

Run: same as Step 2. Expected: PASS.

- [ ] **Step 5: Commit**

```bash
git add src/RaceEngineer.Core/Coaching/Coaches.cs src/RaceEngineer.Core/Strategy/StrategyMonitor.cs src/RaceEngineer.Core/EngineerSession.cs tests/RaceEngineer.Tests/CoachingTests.cs tests/RaceEngineer.Tests/SessionTests.cs
git commit -m "feat: English rule coach, warnings and session status"
```

---

### Task 3: English AI coach prompt and validator

**Files:**
- Modify: `src/RaceEngineer.Core/Coaching/Coaches.cs` (`AiCoach.SystemPrompt`, `Validate`, `Clean`, `AiSettings.MaxChars`)
- Test: `tests/RaceEngineer.Tests/CoachingTests.cs`

**Interfaces:**
- Produces: `AiCoach.Validate(string? text, JsonObject input, int maxChars) -> string?` (unchanged signature); reason `"not english"` replaces `"not chinese"`.

- [ ] **Step 1: Update the tests**

```csharp
[Theory]
[InlineData("1:48.3, 4 tenths off. T4: braked 14m early, brake later.")]
[InlineData("T7: 5 km/h slow at the apex, carry more speed.")]
[InlineData("Two corners to fix. Brake later into T4.")]
public void Validator_accepts_grounded_replies(string reply) =>
    Assert.Null(AiCoach.Validate(reply, Input(), 140));

[Theory]
[InlineData("T5: braked late, brake earlier.", "unknown corner T5")]
[InlineData("T4: braked 40m early.", "unsupported number 40")]
[InlineData("", "empty")]
[InlineData("T4刹车早了14米。", "not english")]
public void Validator_rejects_made_up_facts(string reply, string reason) =>
    Assert.Equal(reason, AiCoach.Validate(reply, Input(), 140));
```
In `Ai_coach_parses_openai_reply_and_sends_key` use content and expected text `"T4: braked 14m early, brake later."`; in the fallback test the liar replies `"T9: braked late."`. Add `Assert.Equal(140, new AiSettings().MaxChars);`.

- [ ] **Step 2: Run tests to verify they fail**

Run: `dotnet test tests/RaceEngineer.Tests --filter "FullyQualifiedName~Validator|FullyQualifiedName~Ai_coach|FullyQualifiedName~Fallback"`
Expected: FAIL (`"not chinese"` returned for English replies).

- [ ] **Step 3: Implement**

- `Validate`: reject if any CJK (`\p{IsCJKUnifiedIdeographs}`) or no Latin letter → `"not english"`; rest unchanged.
- `Clean`: keep quote trimming (drop the CJK quote marks).
- `SystemPrompt` in English with the same rules as today: 1–2 sentences, ≤ 20 words; only corner ids and numbers from the input JSON; one or two most valuable fixes with concrete actions ("brake later", "get on the throttle earlier", "carry more apex speed"); gaps as "4 tenths"/"1.2s"; copy `lapTime` verbatim; digits not words; corners as `T4`; brief praise when `newPersonalBest`; go easy when `raceStartLap`; no filler ("keep it up", "good job"), no field explanations; same field meanings paragraph; output only the line to be spoken.
- `MaxChars` default `140`.

- [ ] **Step 4: Run tests to verify they pass**

Run: same as Step 2. Expected: PASS.

- [ ] **Step 5: Commit**

```bash
git add src/RaceEngineer.Core/Coaching/Coaches.cs tests/RaceEngineer.Tests/CoachingTests.cs
git commit -m "feat: English AI coach prompt and validator"
```

---

### Task 4: English voice defaults and config migration

**Files:**
- Modify: `src/RaceEngineer.Core/EngineerConfig.cs` (`SpeechSettings.KokoroSpeakerId` default + doc, `Load` migration)
- Modify: `src/RaceEngineer.Speech/Speakers.cs` (`KokoroSpeaker` lexicons, `WindowsSpeaker` voice pick)
- Test: `tests/RaceEngineer.Tests/SessionTests.cs` (or a new `ConfigTests.cs`)

**Interfaces:**
- Produces: `EngineerConfig.Load(string? path)` returns a config whose `Speech.KokoroSpeakerId` is in `0..2`, and rewrites the file when it migrated.

- [ ] **Step 1: Write the failing test**

```csharp
[Theory]
[InlineData(58)]
[InlineData(-1)]
public void Load_migrates_non_english_speaker(int id)
{
    var path = Path.Combine(Path.GetTempPath(), $"re-cfg-{Guid.NewGuid():N}.json");
    new EngineerConfig { Speech = new SpeechSettings { KokoroSpeakerId = id } }.Save(path);
    Assert.Equal(0, EngineerConfig.Load(path).Speech.KokoroSpeakerId);
    Assert.Contains("\"KokoroSpeakerId\": 0", File.ReadAllText(path));
    File.Delete(path);
}

[Fact]
public void Load_keeps_english_speaker()
{
    var path = Path.Combine(Path.GetTempPath(), $"re-cfg-{Guid.NewGuid():N}.json");
    new EngineerConfig { Speech = new SpeechSettings { KokoroSpeakerId = 2 } }.Save(path);
    Assert.Equal(2, EngineerConfig.Load(path).Speech.KokoroSpeakerId);
    File.Delete(path);
}
```

- [ ] **Step 2: Run to verify it fails**

Run: `dotnet test tests/RaceEngineer.Tests --filter "FullyQualifiedName~Load_"`
Expected: FAIL (58 returned).

- [ ] **Step 3: Implement**

- Default `KokoroSpeakerId = 0`; doc: "Kokoro v1.1 English voices: 0 maple (US female), 1 sol (US female), 2 vale (GB female)."
- `Load`: after deserialize, if id is outside `0..2` → `with` id 0 and `Save(path)`.
- `KokoroSpeaker`: lexicon list becomes `lexicon-gb-en.txt` when speaker id is 2, else `lexicon-us-en.txt`, followed by `lexicon-zh.txt` if present; keep the `Where(File.Exists)` filter. Update the "model not found" / doc text to "English voice model".
- `WindowsSpeaker`: prefer `en-GB`, then `en-US`, then any `en`; drop the zh-CN pick.

- [ ] **Step 4: Run tests to verify they pass**

Run: `dotnet test tests/RaceEngineer.Tests`. Expected: all PASS.

- [ ] **Step 5: Commit**

```bash
git add src/RaceEngineer.Core/EngineerConfig.cs src/RaceEngineer.Speech/Speakers.cs tests/RaceEngineer.Tests
git commit -m "feat: English Kokoro voice by default, migrate Chinese speaker ids"
```

---

### Task 5: English app UI, CLI and README

**Files:**
- Modify: `src/RaceEngineer.App/App.xaml.cs` (first-run help, tray menu, download prompt, balloons, hotkey conflict, already-running)
- Modify: `src/RaceEngineer.App/OverlayWindow.xaml`, `OverlayWindow.xaml.cs`
- Modify: `src/RaceEngineer.App/ApiKeyWindow.xaml`, `ApiKeyWindow.xaml.cs`
- Modify: `src/RaceEngineer.App/EngineHost.cs` (engine error status)
- Modify: `src/RaceEngineer.Cli/Program.cs` (`Say` default line → `"1:48.3, 4 tenths off your best. Lost it into T4, braked 15m early, brake later."`)
- Modify: `README.md` (translate to English; voice table rows: ids 0–2 as in Task 4; add `RadioEffect`, `RadioBeep`)

**Interfaces:** none.

Copy to pin: tray items `Voice`, `Overlay`, `HUD`, `Overlay interactive (drag / delete PB)`, `Set AI key…`, `Open config file`, `Reload config`, `Open data folder (recordings/logs)`, `Exit`. Forza menu path in first-run help: `Settings → Gameplay & HUD → UDP Race Telemetry` with `Data Out: On`, `Data Out IP Address: 127.0.0.1`, `Data Out IP Port: {0}`, `Data Out Packet Format: Dash (if available)`. Download prompt: "The English voice model isn't installed yet (~150 MB, runs on CPU, no GPU). Download now?"

- [ ] **Step 1: Translate every string listed above**

- [ ] **Step 2: Verify no Chinese is left and everything builds**

Run (Git Bash): `LC_ALL=C.UTF-8 grep -rnP '[\x{4e00}-\x{9fff}]' src README.md --include=*.cs --include=*.xaml --include=README.md`
Expected: no output.
Run: `dotnet build RaceEngineer.sln -c Debug`
Expected: `Build succeeded`, 0 errors.

- [ ] **Step 3: Commit**

```bash
git add src/RaceEngineer.App src/RaceEngineer.Cli/Program.cs README.md
git commit -m "feat: English app UI, CLI and README"
```

---

### Task 6: `RadioEffect` DSP

**Files:**
- Create: `src/RaceEngineer.Core/Speech/RadioEffect.cs` (in Core, not Speech as the spec said, so the net10.0 test project can test it without a Windows-only reference)
- Test: `tests/RaceEngineer.Tests/RadioEffectTests.cs`

**Interfaces:**
- Produces:
  - `public static class RadioEffect`
  - `public const double LeadSeconds = 0.27;` (chirp 60 ms + gap 30 ms + chirp 60 ms + key-up 120 ms)
  - `public const double TailSeconds = 0.03;`
  - `public static float[] Apply(float[] voice, int sampleRate, bool filter, bool beep, int seed = 1)`

Values: band-pass = two cascaded 2nd-order Butterworth high-passes at 300 Hz + two low-passes at 3400 Hz (RBJ biquads); saturation `y = tanh(2.5·x) / tanh(2.5)` (no renormalization to input peak); hiss = seeded white noise at amplitude 0.01 under voice and lead/tail; chirp tones 1600 Hz then 2200 Hz, amplitude 0.35, 5 ms attack/decay, run through the same band-pass; tail = band-passed noise burst amplitude 0.2 decaying to 0 over 30 ms. Final clamp to [-1, 1].
`filter=false, beep=false` returns the input array unchanged. `filter=false, beep=true` adds lead/tail around the dry voice.

- [ ] **Step 1: Write the failing tests**

```csharp
public class RadioEffectTests
{
    static float[] Sine(double hz, int sr, double seconds = 0.5, float amp = 0.5f) =>
        Enumerable.Range(0, (int)(sr * seconds)).Select(i => amp * (float)Math.Sin(2 * Math.PI * hz * i / sr)).ToArray();
    static double Rms(float[] x) => Math.Sqrt(x.Average(v => (double)v * v));

    [Theory]
    [InlineData(24000)]
    [InlineData(16000)]
    public void Beep_adds_lead_and_tail(int sr)
    {
        var input = Sine(1000, sr);
        var output = RadioEffect.Apply(input, sr, filter: true, beep: true);
        Assert.Equal(input.Length + (int)(RadioEffect.LeadSeconds * sr) + (int)(RadioEffect.TailSeconds * sr), output.Length);
        Assert.True(RadioEffect.LeadSeconds + RadioEffect.TailSeconds <= 0.35);
    }

    [Fact]
    public void Filter_cuts_lows_and_highs_keeps_voice_band()
    {
        const int sr = 24000;
        Assert.True(Rms(RadioEffect.Apply(Sine(100, sr), sr, true, false)) < 0.2 * Rms(Sine(100, sr)));
        Assert.True(Rms(RadioEffect.Apply(Sine(8000, sr), sr, true, false)) < 0.2 * Rms(Sine(8000, sr)));
        Assert.True(Rms(RadioEffect.Apply(Sine(1000, sr), sr, true, false)) > 0.5 * Rms(Sine(1000, sr)));
    }

    [Fact]
    public void Output_never_clips()
    {
        var loud = Sine(1000, 24000, amp: 1f);
        Assert.All(RadioEffect.Apply(loud, 24000, true, true), v => Assert.InRange(v, -1f, 1f));
    }

    [Fact]
    public void Off_returns_input_unchanged()
    {
        var input = Sine(440, 24000);
        Assert.Same(input, RadioEffect.Apply(input, 24000, false, false));
    }

    [Fact]
    public void Empty_input_is_fine()
    {
        Assert.Empty(RadioEffect.Apply([], 24000, true, false));
        Assert.Equal((int)(0.27 * 24000) + (int)(0.03 * 24000), RadioEffect.Apply([], 24000, true, true).Length);
    }
}
```

- [ ] **Step 2: Run to verify it fails**

Run: `dotnet test tests/RaceEngineer.Tests --filter "FullyQualifiedName~RadioEffectTests"`
Expected: compile error (`RadioEffect` missing).

- [ ] **Step 3: Implement `RadioEffect.Apply` with the values above**

- [ ] **Step 4: Run to verify it passes**

Run: same as Step 2. Expected: PASS.

- [ ] **Step 5: Commit**

```bash
git add src/RaceEngineer.Core/Speech/RadioEffect.cs tests/RaceEngineer.Tests/RadioEffectTests.cs
git commit -m "feat: synthesized team-radio effect with start chirp"
```

---

### Task 7: Wire the radio effect into playback

**Files:**
- Modify: `src/RaceEngineer.Core/EngineerConfig.cs` (`SpeechSettings.RadioEffect`, `RadioBeep`)
- Modify: `src/RaceEngineer.Speech/Speakers.cs` (`KokoroSpeaker.Prepare`, `WindowsSpeaker.SpeakAsync`)
- Test: `tests/RaceEngineer.Tests` (settings defaults) + manual listen

**Interfaces:**
- Consumes: `RadioEffect.Apply(float[], int, bool, bool, int)` (Task 6).
- Produces: `SpeechSettings.RadioEffect` (bool, default true, doc "Band-limited, slightly crunchy radio sound."), `SpeechSettings.RadioBeep` (bool, default true, doc "Chirp before each call and a click after.").

- [ ] **Step 1: Write the failing test**

```csharp
[Fact]
public void Radio_settings_default_on()
{
    var s = new SpeechSettings();
    Assert.True(s.RadioEffect);
    Assert.True(s.RadioBeep);
}
```

- [ ] **Step 2: Run to verify it fails**

Run: `dotnet test tests/RaceEngineer.Tests --filter "FullyQualifiedName~Radio_settings"`
Expected: compile error.

- [ ] **Step 3: Implement**

- Add the two settings.
- `KokoroSpeaker.Prepare`: after `Generate`, `samples = RadioEffect.Apply(audio.Samples, SampleRate, _settings.RadioEffect, _settings.RadioBeep)` inside the task, so the cache and `PreparedDuration` include the effect.
- `WindowsSpeaker.SpeakAsync`: read the synthesized WAV with `WaveFileReader`, convert via `ToSampleProvider()` to mono float (average channels if stereo), apply `RadioEffect.Apply` with the reader's sample rate, play through `AudioPlayer.PlayAsync(float[], int, float, CancellationToken)`.

- [ ] **Step 4: Run all tests and build**

Run: `dotnet test tests/RaceEngineer.Tests` → all PASS.
Run: `dotnet build RaceEngineer.sln` → `Build succeeded`.

- [ ] **Step 5: Listen**

Run: `dotnet run --project src/RaceEngineer.Cli -- say`
Expected: chirp, then the English debrief in a radio voice, then a click; console prints synthesis time. Tune DSP values by ear if needed (keep Task 6 tests green).

- [ ] **Step 6: Commit**

```bash
git add src/RaceEngineer.Core/EngineerConfig.cs src/RaceEngineer.Speech/Speakers.cs tests/RaceEngineer.Tests
git commit -m "feat: play every call through the radio effect"
```
