namespace RaceEngineer.Forza;

/// <summary>Raw fields of a Forza Motorsport "Dash" packet, in game units.</summary>
public struct ForzaPacket
{
    public bool IsRaceOn;
    public uint TimestampMs;
    public float EngineMaxRpm;
    public float CurrentEngineRpm;
    /// <summary>Car-local acceleration, m/s²: X right, Y up, Z forward.</summary>
    public float AccelerationX, AccelerationY, AccelerationZ;
    /// <summary>0 = fully extended, 1 = fully compressed.</summary>
    public float SuspensionFL, SuspensionFR, SuspensionRL, SuspensionRR;
    public int CarOrdinal;
    public int CarClass;
    public int CarPerformanceIndex;
    public float PositionX, PositionY, PositionZ;
    /// <summary>m/s</summary>
    public float Speed;
    /// <summary>°F</summary>
    public float TireTempFL, TireTempFR, TireTempRL, TireTempRR;
    /// <summary>0–1</summary>
    public float Fuel;
    public float DistanceTraveled;
    public float BestLap, LastLap, CurrentLap;
    public ushort LapNumber;
    public byte RacePosition;
    public byte Accel, Brake;
    public byte Gear;
    public sbyte Steer;

    /// <summary>True for 331-byte FM8 packets carrying tire wear and track ordinal.</summary>
    public bool HasFm8Extension;
    public float TireWearFL, TireWearFR, TireWearRL, TireWearRR;
    public int TrackOrdinal;
}
