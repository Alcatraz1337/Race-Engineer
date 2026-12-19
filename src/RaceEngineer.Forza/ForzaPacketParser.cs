using System.Buffers.Binary;

namespace RaceEngineer.Forza;

/// <summary>
/// Parses FM7 Dash (311 bytes) and FM8 (331 bytes = Dash + TireWear×4 + TrackOrdinal) packets. Little-endian.
/// </summary>
public static class ForzaPacketParser
{
    public const int Fm7DashLength = 311;
    public const int Fm8Length = 331;

    public static bool TryParse(ReadOnlySpan<byte> b, out ForzaPacket p)
    {
        p = default;
        if (b.Length != Fm7DashLength && b.Length != Fm8Length)
            return false;

        p.IsRaceOn = I32(b, 0) != 0;
        p.TimestampMs = BinaryPrimitives.ReadUInt32LittleEndian(b[4..]);
        p.EngineMaxRpm = F32(b, 8);
        p.CurrentEngineRpm = F32(b, 16);
        p.AccelerationX = F32(b, 20);
        p.AccelerationY = F32(b, 24);
        p.AccelerationZ = F32(b, 28);
        p.SuspensionFL = F32(b, 68);
        p.SuspensionFR = F32(b, 72);
        p.SuspensionRL = F32(b, 76);
        p.SuspensionRR = F32(b, 80);
        p.CarOrdinal = I32(b, 212);
        p.CarClass = I32(b, 216);
        p.CarPerformanceIndex = I32(b, 220);
        p.PositionX = F32(b, 232);
        p.PositionY = F32(b, 236);
        p.PositionZ = F32(b, 240);
        p.Speed = F32(b, 244);
        p.TireTempFL = F32(b, 256);
        p.TireTempFR = F32(b, 260);
        p.TireTempRL = F32(b, 264);
        p.TireTempRR = F32(b, 268);
        p.Fuel = F32(b, 276);
        p.DistanceTraveled = F32(b, 280);
        p.BestLap = F32(b, 284);
        p.LastLap = F32(b, 288);
        p.CurrentLap = F32(b, 292);
        p.LapNumber = BinaryPrimitives.ReadUInt16LittleEndian(b[300..]);
        p.RacePosition = b[302];
        p.Accel = b[303];
        p.Brake = b[304];
        p.Gear = b[307];
        p.Steer = unchecked((sbyte)b[308]);

        p.VelocityX = F32(b, 32);
        p.VelocityY = F32(b, 36);
        p.VelocityZ = F32(b, 40);
        p.AngularVelocityX = F32(b, 44);
        p.AngularVelocityY = F32(b, 48);
        p.AngularVelocityZ = F32(b, 52);
        p.Yaw = F32(b, 56);
        p.Pitch = F32(b, 60);
        p.Roll = F32(b, 64);
        p.TireSlipRatioFL = F32(b, 84);
        p.TireSlipRatioFR = F32(b, 88);
        p.TireSlipRatioRL = F32(b, 92);
        p.TireSlipRatioRR = F32(b, 96);
        p.WheelOnRumbleStripFL = I32(b, 116);
        p.WheelOnRumbleStripFR = I32(b, 120);
        p.WheelOnRumbleStripRL = I32(b, 124);
        p.WheelOnRumbleStripRR = I32(b, 128);
        p.WheelInPuddleDepthFL = F32(b, 132);
        p.WheelInPuddleDepthFR = F32(b, 136);
        p.WheelInPuddleDepthRL = F32(b, 140);
        p.WheelInPuddleDepthRR = F32(b, 144);
        p.TireSlipAngleFL = F32(b, 164);
        p.TireSlipAngleFR = F32(b, 168);
        p.TireSlipAngleRL = F32(b, 172);
        p.TireSlipAngleRR = F32(b, 176);
        p.TireCombinedSlipFL = F32(b, 180);
        p.TireCombinedSlipFR = F32(b, 184);
        p.TireCombinedSlipRL = F32(b, 188);
        p.TireCombinedSlipRR = F32(b, 192);
        p.Power = F32(b, 248);
        p.Torque = F32(b, 252);
        p.Boost = F32(b, 272);
        p.CurrentRaceTime = F32(b, 296);
        p.Clutch = b[305];
        p.HandBrake = b[306];
        p.NormalizedDrivingLine = unchecked((sbyte)b[309]);
        p.NormalizedAIBrakeDifference = unchecked((sbyte)b[310]);

        if (b.Length == Fm8Length)
        {
            p.HasFm8Extension = true;
            p.TireWearFL = F32(b, 311);
            p.TireWearFR = F32(b, 315);
            p.TireWearRL = F32(b, 319);
            p.TireWearRR = F32(b, 323);
            p.TrackOrdinal = I32(b, 327);
        }
        return true;
    }

    private static int I32(ReadOnlySpan<byte> b, int o) => BinaryPrimitives.ReadInt32LittleEndian(b[o..]);
    private static float F32(ReadOnlySpan<byte> b, int o) => BinaryPrimitives.ReadSingleLittleEndian(b[o..]);
}
