# M1: FM8 UDP 接收 + 录制回放 Implementation Plan

> **For agentic workers:** REQUIRED SUB-SKILL: Use superpowers:subagent-driven-development (recommended) or superpowers:executing-plans to implement this plan task-by-task. Steps use checkbox (`- [ ]`) syntax for tracking.

**Goal:** Lynn can run a CLI that receives FM8 Data Out over UDP, records raw packets to a file, and replays a recording as a `TelemetryFrame` stream — the foundation every later milestone is tested against.

**Architecture:** Game-agnostic `RaceEngineer.Core` (frame model, `IDataSource`, raw-packet UDP receiver, recording file format). Game-specific `RaceEngineer.Forza` (331-byte packet parser, stateful packet→frame mapper, data source that wraps either live UDP or a recording). `RaceEngineer.Cli` exposes `listen` / `record` / `replay`. Raw bytes are recorded (not frames), so parser fixes apply retroactively to old recordings.

**Tech Stack:** .NET 10 (LTS; spec said .NET 8, which went out of support Nov 2026), C#, xUnit. No third-party runtime dependencies in M1.

## Global Constraints

- Single user, Windows 11, no GPU usage.
- FM8 packet: 331 bytes, little-endian = FM7 Dash (311) + TireWear×4 (float) + TrackOrdinal (int32). Default port 5300.
- IsRaceOn = 0 → ignore data.
- Tire temps arrive in °F → convert to °C. Speed arrives in m/s → km/h. Fuel is 0–1.
- Lap distance must be reset by us on lap number change (DistanceTraveled is cumulative).
- `TelemetryFrame` is game-agnostic; fields FM8 lacks are nullable.
- UDP forwarding (for SimHub etc.) is a config option, default off.
- Steering input must never be used for track/corner logic (it's still carried in the frame).

## File Structure

```
src/RaceEngineer.Core/
  TelemetryFrame.cs           frame record + TireQuad + CarIdentity
  IDataSource.cs              IAsyncEnumerable<TelemetryFrame> ReadFramesAsync(ct)
  Recording/RawPacket.cs      record struct RawPacket(TimeSpan Offset, byte[] Data)
  Recording/PacketRecordingWriter.cs
  Recording/PacketRecordingReader.cs   (+ realtime pacing)
  Net/UdpPacketReceiver.cs    IAsyncEnumerable<RawPacket>, optional forward endpoint
  AppPaths.cs                 %LOCALAPPDATA%\RaceEngineer\...
src/RaceEngineer.Forza/
  ForzaPacket.cs              raw parsed fields (struct)
  ForzaPacketParser.cs        bytes → ForzaPacket?
  ForzaFrameMapper.cs         ForzaPacket → TelemetryFrame? (stateful: lap distance)
  ForzaMotorsportSource.cs    IDataSource over any IAsyncEnumerable<RawPacket>
src/RaceEngineer.Cli/Program.cs
tests/RaceEngineer.Tests/
  ForzaPacketBuilder.cs       test helper writing fields at offsets
  ForzaPacketParserTests.cs, ForzaFrameMapperTests.cs,
  PacketRecordingTests.cs, UdpPacketReceiverTests.cs, ForzaMotorsportSourceTests.cs
```

## Recording file format (`.rerc`)

```
"RERC" (4 bytes) | u16 version = 1 | u8 len + UTF-8 game id ("fm8")
repeat: i64 offset ticks since recording start | u16 length | bytes
```
Uncompressed (~72 MB/hour) so a crash mid-session leaves a readable file; reader stops cleanly on a truncated final record.

## Tasks

### Task 1: Frame model + Forza parser
- Interfaces produced: `TelemetryFrame`, `TireQuad(FL,FR,RL,RR)`, `CarIdentity(Ordinal, Class, PerformanceIndex)`, `ForzaPacketParser.TryParse(ReadOnlySpan<byte>, out ForzaPacket) : bool`.
- Tests: all used fields read at correct offsets from a builder-made 331-byte packet; 311-byte FM7 packet parses with no tire wear / track; other lengths rejected.

### Task 2: Frame mapper
- Interface: `ForzaFrameMapper.Map(in ForzaPacket) : TelemetryFrame?`.
- Tests: IsRaceOn=0 → null; m/s→km/h; °F→°C; Accel/Brake 255→1.0; Steer −127→−1; Gear 0→−1 (reverse); lap distance resets when LapNumber changes; Fuel passed through; car/track identity populated.

### Task 3: Recording writer/reader
- Interfaces: `PacketRecordingWriter(Stream|path, gameId).Write(RawPacket)`, `PacketRecordingReader.Open(path)` → `GameId`, `ReadAll()`, `ReadAsync(double speed, ct)` (speed 0 = as fast as possible, 1 = realtime).
- Tests: round trip; truncated tail tolerated; bad magic throws.

### Task 4: UDP receiver
- Interface: `UdpPacketReceiver(int port, IPEndPoint? forwardTo).ReceiveAsync(ct) : IAsyncEnumerable<RawPacket>`.
- Tests: loopback packet received; forwarding delivers identical bytes to a second socket.

### Task 5: ForzaMotorsportSource + CLI
- Interface: `ForzaMotorsportSource(IAsyncEnumerable<RawPacket>) : IDataSource`; static `FromUdp(port, forward, recorder?)`, `FromRecording(path, speed)`.
- CLI: `listen [--port N] [--forward host:port]`, `record [--port N] [--out file] [--forward host:port]`, `replay <file> [--speed X]` printing one line per completed lap (lap, last lap time, frames, distance).
- Tests: source over a recording yields only race-on frames in order.

Each task: write failing tests → implement → `dotnet test` green → commit.

## Status (2026-12-19)

M1 done. The rest of the design (lap recorder, analyzer, coach, TTS, overlay, strategy) was implemented in the same
session at the user's request ("finish the program") — see README.md for the overall structure.
