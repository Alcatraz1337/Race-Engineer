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
}
