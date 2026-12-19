using RaceEngineer.Core;
using RaceEngineer.Core.Simulation;
using RaceEngineer.Forza;

namespace RaceEngineer.Tests;

public class ForzaPacketWriterTests
{
    [Fact]
    public void Written_packets_parse_back_to_the_same_frame()
    {
        var track = SyntheticTrack.Default();
        var src = track.GenerateFrames([track.DriveLap()], new CarIdentity(5, 6, 777), 42).Skip(500).First();
        Assert.True(ForzaPacketParser.TryParse(ForzaPacketWriter.Write(src, 1234f), out var p));
        var f = new ForzaFrameMapper().Map(p)!;
        Assert.Equal(src.Position, f.Position);
        Assert.Equal(src.SpeedKmh, f.SpeedKmh, 2);
        Assert.Equal(src.Throttle, f.Throttle, 2);
        Assert.Equal(src.TireTempC.FL, f.TireTempC.FL, 2);
        Assert.Equal(src.Car, f.Car);
        Assert.Equal(42, f.TrackId);
        Assert.Equal(src.LapNumber, f.LapNumber);
        Assert.Equal(src.CurrentLapTime!.Value, f.CurrentLapTime!.Value, 3);
        Assert.Equal(src.EngineMaxRpm, f.EngineMaxRpm);
        Assert.Equal(src.LocalAcceleration, f.LocalAcceleration);
        Assert.Equal(src.Suspension, f.Suspension);
    }

    [Fact]
    public void Extended_fields_round_trip()
    {
        var track = SyntheticTrack.Default();
        var src = track.GenerateFrames([track.DriveLap()], new CarIdentity(5, 6, 777), 42).Skip(500).First() with
        {
            Velocity = new(1, 2, 3), AngularVelocity = new(4, 5, 6), Orientation = new(0.1f, 0.2f, 0.3f),
            TireSlipRatio = new(0.1f, 0.2f, 0.3f, 0.4f), TireSlipAngle = new(1.1f, 1.2f, 1.3f, 1.4f),
            TireCombinedSlip = new(2.1f, 2.2f, 2.3f, 2.4f), RumbleStrip = new(1, 0, 0, 1),
            PuddleDepth = new(0.5f, 0, 0, 0.25f), PowerW = 300000f, TorqueNm = 500f, Boost = 14f,
            RaceTime = 612.5f, Clutch = 1f, HandBrake = 0f,
        };
        Assert.True(ForzaPacketParser.TryParse(ForzaPacketWriter.Write(src, 1234f), out var p));
        var f = new ForzaFrameMapper().Map(p)!;
        Assert.Equal(src.Velocity, f.Velocity); Assert.Equal(src.AngularVelocity, f.AngularVelocity);
        Assert.Equal(src.Orientation, f.Orientation); Assert.Equal(src.TireSlipRatio, f.TireSlipRatio);
        Assert.Equal(src.TireSlipAngle, f.TireSlipAngle); Assert.Equal(src.TireCombinedSlip, f.TireCombinedSlip);
        Assert.Equal(src.RumbleStrip, f.RumbleStrip); Assert.Equal(src.PuddleDepth, f.PuddleDepth);
        Assert.Equal(300000f, f.PowerW); Assert.Equal(500f, f.TorqueNm); Assert.Equal(14f, f.Boost);
        Assert.Equal(612.5f, f.RaceTime); Assert.Equal(1f, f.Clutch); Assert.Equal(0f, f.HandBrake);
    }
}
