using System.Numerics;
using RaceEngineer.Core;

namespace RaceEngineer.Forza;

/// <summary>
/// Converts Forza packets to <see cref="TelemetryFrame"/>. Stateful: Forza only reports cumulative
/// DistanceTraveled, so lap distance is measured from where the current lap number started.
/// </summary>
public sealed class ForzaFrameMapper
{
    public const string GameId = "fm8";

    private int _lapNumber = -1;
    private float _lapStartDistance;

    public TelemetryFrame? Map(in ForzaPacket p)
    {
        if (!p.IsRaceOn)
            return null;

        if (p.LapNumber != _lapNumber)
        {
            // First packet of the session on lap 0: the lap started at distance 0.
            // Otherwise (lap change, or joining mid-session) the lap starts here.
            _lapStartDistance = _lapNumber < 0 && p.LapNumber == 0 ? 0f : p.DistanceTraveled;
            _lapNumber = p.LapNumber;
        }

        return new TelemetryFrame
        {
            Game = GameId,
            TimestampMs = p.TimestampMs,
            LapDistance = p.DistanceTraveled - _lapStartDistance,
            Position = new Vector3(p.PositionX, p.PositionY, p.PositionZ),
            SpeedKmh = p.Speed * 3.6f,
            Throttle = p.Accel / 255f,
            Brake = p.Brake / 255f,
            Steer = Math.Clamp(p.Steer / 127f, -1f, 1f),
            // FM8: 0 = reverse, 11 = neutral / between gears mid-shift.
            Gear = p.Gear switch { 0 => -1, 11 => 0, _ => p.Gear },
            Rpm = p.CurrentEngineRpm,
            EngineMaxRpm = p.EngineMaxRpm > 0 ? p.EngineMaxRpm : null,
            LocalAcceleration = new Vector3(p.AccelerationX, p.AccelerationY, p.AccelerationZ),
            Suspension = new TireQuad(p.SuspensionFL, p.SuspensionFR, p.SuspensionRL, p.SuspensionRR),
            TireTempC = new TireQuad(FtoC(p.TireTempFL), FtoC(p.TireTempFR), FtoC(p.TireTempRL), FtoC(p.TireTempRR)),
            TireWear = p.HasFm8Extension ? new TireQuad(p.TireWearFL, p.TireWearFR, p.TireWearRL, p.TireWearRR) : null,
            Fuel = p.Fuel,
            LapNumber = p.LapNumber,
            RacePosition = p.RacePosition == 0 ? null : p.RacePosition,
            CurrentLapTime = p.CurrentLap,
            LastLapTime = p.LastLap > 0 ? p.LastLap : null,
            BestLapTime = p.BestLap > 0 ? p.BestLap : null,
            Car = new CarIdentity(p.CarOrdinal, p.CarClass, p.CarPerformanceIndex),
            TrackId = p.TrackOrdinal,
            Velocity = new Vector3(p.VelocityX, p.VelocityY, p.VelocityZ),
            AngularVelocity = new Vector3(p.AngularVelocityX, p.AngularVelocityY, p.AngularVelocityZ),
            Orientation = new Vector3(p.Yaw, p.Pitch, p.Roll),
            TireSlipRatio = new TireQuad(p.TireSlipRatioFL, p.TireSlipRatioFR, p.TireSlipRatioRL, p.TireSlipRatioRR),
            TireSlipAngle = new TireQuad(p.TireSlipAngleFL, p.TireSlipAngleFR, p.TireSlipAngleRL, p.TireSlipAngleRR),
            TireCombinedSlip = new TireQuad(p.TireCombinedSlipFL, p.TireCombinedSlipFR, p.TireCombinedSlipRL, p.TireCombinedSlipRR),
            RumbleStrip = new TireQuad(Kerb(p.WheelOnRumbleStripFL), Kerb(p.WheelOnRumbleStripFR), Kerb(p.WheelOnRumbleStripRL), Kerb(p.WheelOnRumbleStripRR)),
            PuddleDepth = new TireQuad(p.WheelInPuddleDepthFL, p.WheelInPuddleDepthFR, p.WheelInPuddleDepthRL, p.WheelInPuddleDepthRR),
            PowerW = p.Power,
            TorqueNm = p.Torque,
            Boost = p.Boost,
            RaceTime = p.CurrentRaceTime,
            Clutch = p.Clutch / 255f,
            HandBrake = p.HandBrake / 255f,
        };
    }

    private static float Kerb(int v) => v != 0 ? 1f : 0f;

    private static float FtoC(float f) => (f - 32f) * 5f / 9f;
}
