using System.Buffers.Binary;
using RaceEngineer.Core;

namespace RaceEngineer.Forza;

/// <summary>Encodes frames as FM8 Dash packets (used by the simulator to exercise the real UDP path).</summary>
public static class ForzaPacketWriter
{
    public static byte[] Write(TelemetryFrame f, float distanceTraveled)
    {
        var b = new byte[ForzaPacketParser.Fm8Length];
        var s = b.AsSpan();
        BinaryPrimitives.WriteInt32LittleEndian(s, 1);
        BinaryPrimitives.WriteUInt32LittleEndian(s[4..], (uint)f.TimestampMs);
        F(s, 8, f.EngineMaxRpm ?? 0);
        F(s, 16, f.Rpm);
        if (f.LocalAcceleration is { } a)
        {
            F(s, 20, a.X);
            F(s, 24, a.Y);
            F(s, 28, a.Z);
        }
        if (f.Suspension is { } q)
        {
            F(s, 68, q.FL);
            F(s, 72, q.FR);
            F(s, 76, q.RL);
            F(s, 80, q.RR);
        }
        I(s, 212, f.Car.Ordinal);
        I(s, 216, f.Car.Class);
        I(s, 220, f.Car.PerformanceIndex);
        F(s, 232, f.Position.X);
        F(s, 236, f.Position.Y);
        F(s, 240, f.Position.Z);
        F(s, 244, f.SpeedKmh / 3.6f);
        F(s, 256, CtoF(f.TireTempC.FL));
        F(s, 260, CtoF(f.TireTempC.FR));
        F(s, 264, CtoF(f.TireTempC.RL));
        F(s, 268, CtoF(f.TireTempC.RR));
        F(s, 276, f.Fuel ?? 0);
        F(s, 280, distanceTraveled);
        F(s, 284, f.BestLapTime ?? 0);
        F(s, 288, f.LastLapTime ?? 0);
        F(s, 292, f.CurrentLapTime ?? 0);
        BinaryPrimitives.WriteUInt16LittleEndian(s[300..], (ushort)f.LapNumber);
        b[302] = (byte)(f.RacePosition ?? 0);
        b[303] = (byte)Math.Round(Math.Clamp(f.Throttle, 0, 1) * 255);
        b[304] = (byte)Math.Round(Math.Clamp(f.Brake, 0, 1) * 255);
        b[307] = (byte)(f.Gear < 0 ? 0 : f.Gear);
        b[308] = unchecked((byte)(sbyte)Math.Round(f.Steer * 127));
        if (f.TireWear is { } w)
        {
            F(s, 311, w.FL);
            F(s, 315, w.FR);
            F(s, 319, w.RL);
            F(s, 323, w.RR);
        }
        I(s, 327, f.TrackId);
        if (f.Velocity is { } v) { F(s, 32, v.X); F(s, 36, v.Y); F(s, 40, v.Z); }
        if (f.AngularVelocity is { } av) { F(s, 44, av.X); F(s, 48, av.Y); F(s, 52, av.Z); }
        if (f.Orientation is { } o) { F(s, 56, o.X); F(s, 60, o.Y); F(s, 64, o.Z); }
        Quad(s, 84, f.TireSlipRatio);
        if (f.RumbleStrip is { } r)
        {
            I(s, 116, r.FL > 0 ? 1 : 0);
            I(s, 120, r.FR > 0 ? 1 : 0);
            I(s, 124, r.RL > 0 ? 1 : 0);
            I(s, 128, r.RR > 0 ? 1 : 0);
        }
        Quad(s, 132, f.PuddleDepth);
        Quad(s, 164, f.TireSlipAngle);
        Quad(s, 180, f.TireCombinedSlip);
        F(s, 248, f.PowerW ?? 0);
        F(s, 252, f.TorqueNm ?? 0);
        F(s, 272, f.Boost ?? 0);
        F(s, 296, f.RaceTime ?? 0);
        b[305] = (byte)Math.Round(Math.Clamp(f.Clutch ?? 0, 0, 1) * 255);
        b[306] = (byte)Math.Round(Math.Clamp(f.HandBrake ?? 0, 0, 1) * 255);
        return b;
    }

    private static void Quad(Span<byte> s, int o, TireQuad? q)
    {
        if (q is not { } v)
            return;
        F(s, o, v.FL);
        F(s, o + 4, v.FR);
        F(s, o + 8, v.RL);
        F(s, o + 12, v.RR);
    }

    private static float CtoF(float c) => c * 9f / 5f + 32f;
    private static void F(Span<byte> s, int o, float v) => BinaryPrimitives.WriteSingleLittleEndian(s[o..], v);
    private static void I(Span<byte> s, int o, int v) => BinaryPrimitives.WriteInt32LittleEndian(s[o..], v);
}
