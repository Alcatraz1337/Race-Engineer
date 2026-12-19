using RaceEngineer.Core;
using RaceEngineer.Forza;

namespace RaceEngineer.Tests;

public class ForzaFrameMapperTests
{
    private static ForzaPacket Parse(ForzaPacketBuilder b)
    {
        Assert.True(ForzaPacketParser.TryParse(b.Build(), out var p));
        return p;
    }

    [Fact]
    public void Maps_extended_fields()
    {
        var f = new ForzaFrameMapper().Map(Parse(new ForzaPacketBuilder().Puddle(0.5f, 0, 0, 0.25f).CombinedSlip(2.1f, 2.2f, 2.3f, 2.4f)
            .Rumble(1, 0, 0, 1).RaceTime(612.5f).Clutch(255).HandBrake(0).Velocity(1, 2, 3).Orientation(0.1f, 0.2f, 0.3f)))!;
        Assert.Equal(new TireQuad(0.5f, 0, 0, 0.25f), f.PuddleDepth);
        Assert.Equal(2.4f, f.TireCombinedSlip!.Value.RR);
        Assert.Equal(new TireQuad(1, 0, 0, 1), f.RumbleStrip);
        Assert.Equal(612.5f, f.RaceTime); Assert.Equal(1f, f.Clutch); Assert.Equal(0f, f.HandBrake);
        Assert.Equal(new System.Numerics.Vector3(1, 2, 3), f.Velocity);
        Assert.Equal(new System.Numerics.Vector3(0.1f, 0.2f, 0.3f), f.Orientation);
    }

    [Fact]
    public void Ignores_packets_when_race_is_off()
    {
        var mapper = new ForzaFrameMapper();
        Assert.Null(mapper.Map(Parse(new ForzaPacketBuilder().IsRaceOn(false))));
    }

    [Fact]
    public void Converts_units()
    {
        var f = new ForzaFrameMapper().Map(Parse(new ForzaPacketBuilder()
            .SpeedMps(10f).TireTempsF(212f, 32f, 122f, 176f)
            .Accel(255).Brake(0).Steer(-127).Gear(3).Fuel(0.5f)
            .TireWear(0.1f, 0.2f, 0.3f, 0.4f).Car(1, 2, 700).Track(9)
            .Laps(90f, 91f, 12f).Timestamp(5000)))!;

        Assert.Equal("fm8", f.Game);
        Assert.Equal(36f, f.SpeedKmh, 3);
        Assert.Equal(100f, f.TireTempC.FL, 3);
        Assert.Equal(0f, f.TireTempC.FR, 3);
        Assert.Equal(50f, f.TireTempC.RL, 3);
        Assert.Equal(80f, f.TireTempC.RR, 3);
        Assert.Equal(1f, f.Throttle, 3);
        Assert.Equal(0f, f.Brake, 3);
        Assert.Equal(-1f, f.Steer, 3);
        Assert.Equal(3, f.Gear);
        Assert.Equal(0.5f, f.Fuel);
        Assert.Equal(0.4f, f.TireWear!.Value.RR);
        Assert.Equal(new Core.CarIdentity(1, 2, 700), f.Car);
        Assert.Equal(9, f.TrackId);
        Assert.Equal(91f, f.LastLapTime);
        Assert.Equal(90f, f.BestLapTime);
        Assert.Equal(12f, f.CurrentLapTime);
        Assert.Equal(5000, f.TimestampMs);
    }

    [Fact]
    public void Gear_zero_is_reverse()
    {
        var f = new ForzaFrameMapper().Map(Parse(new ForzaPacketBuilder().Gear(0)))!;
        Assert.Equal(-1, f.Gear);
    }

    [Fact]
    public void Gear_eleven_is_neutral()
    {
        var f = new ForzaFrameMapper().Map(Parse(new ForzaPacketBuilder().Gear(11)))!;
        Assert.Equal(0, f.Gear);
    }

    [Fact]
    public void Zero_lap_times_are_null()
    {
        var f = new ForzaFrameMapper().Map(Parse(new ForzaPacketBuilder().Laps(0, 0, 0)))!;
        Assert.Null(f.LastLapTime);
        Assert.Null(f.BestLapTime);
    }

    [Fact]
    public void Lap_distance_resets_on_lap_change()
    {
        var mapper = new ForzaFrameMapper();
        Assert.Equal(100f, mapper.Map(Parse(new ForzaPacketBuilder().LapNumber(0).Distance(100f)))!.LapDistance, 3);
        Assert.Equal(4000f, mapper.Map(Parse(new ForzaPacketBuilder().LapNumber(0).Distance(4000f)))!.LapDistance, 3);
        Assert.Equal(0f, mapper.Map(Parse(new ForzaPacketBuilder().LapNumber(1).Distance(4010f)))!.LapDistance, 3);
        Assert.Equal(90f, mapper.Map(Parse(new ForzaPacketBuilder().LapNumber(1).Distance(4100f)))!.LapDistance, 3);
    }

    [Fact]
    public void Fm7_packet_has_no_wear()
    {
        var f = new ForzaFrameMapper().Map(Parse(new ForzaPacketBuilder(311)))!;
        Assert.Null(f.TireWear);
    }
}
