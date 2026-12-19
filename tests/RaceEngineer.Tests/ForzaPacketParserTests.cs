using RaceEngineer.Forza;

namespace RaceEngineer.Tests;

public class ForzaPacketParserTests
{
    [Fact]
    public void Parses_sled_and_extended_dash_fields()
    {
        var b = new ForzaPacketBuilder().Velocity(1, 2, 3).AngularVelocity(4, 5, 6).Orientation(0.1f, 0.2f, 0.3f)
            .SlipRatio(0.1f, 0.2f, 0.3f, 0.4f).Rumble(1, 0, 0, 1).Puddle(0.5f, 0, 0, 0.25f)
            .SlipAngle(1.1f, 1.2f, 1.3f, 1.4f).CombinedSlip(2.1f, 2.2f, 2.3f, 2.4f)
            .Power(300000).Torque(500).Boost(14).RaceTime(612.5f).Clutch(255).HandBrake(128)
            .DrivingLine(-5).AiBrake(7).Build();
        Assert.True(ForzaPacketParser.TryParse(b, out var p));
        Assert.Equal(2f, p.VelocityY); Assert.Equal(6f, p.AngularVelocityZ); Assert.Equal(0.3f, p.Roll);
        Assert.Equal(0.4f, p.TireSlipRatioRR); Assert.Equal(1, p.WheelOnRumbleStripRR); Assert.Equal(0.25f, p.WheelInPuddleDepthRR);
        Assert.Equal(1.3f, p.TireSlipAngleRL); Assert.Equal(2.1f, p.TireCombinedSlipFL);
        Assert.Equal(300000f, p.Power); Assert.Equal(500f, p.Torque); Assert.Equal(14f, p.Boost); Assert.Equal(612.5f, p.CurrentRaceTime);
        Assert.Equal(255, p.Clutch); Assert.Equal(128, p.HandBrake); Assert.Equal(-5, p.NormalizedDrivingLine); Assert.Equal(7, p.NormalizedAIBrakeDifference);
    }

    [Fact]
    public void Parses_all_used_fields_from_fm8_packet()
    {
        var bytes = new ForzaPacketBuilder()
            .Timestamp(123456).Rpm(7200f).MaxRpm(9000f).Car(1234, 5, 812)
            .Acceleration(4.5f, -0.5f, -12f).Suspension(0.1f, 0.6f, 0.3f, 0.9f)
            .Position(1.5f, -2.5f, 3.25f).SpeedMps(50f)
            .TireTempsF(180f, 181f, 182f, 183f).Fuel(0.75f).Distance(1500f)
            .Laps(100.5f, 101.25f, 30f).LapNumber(3).RacePosition(4)
            .Accel(255).Brake(128).Gear(4).Steer(-64)
            .TireWear(0.1f, 0.2f, 0.3f, 0.4f).Track(860)
            .Build();

        Assert.True(ForzaPacketParser.TryParse(bytes, out var p));
        Assert.True(p.IsRaceOn);
        Assert.Equal(123456u, p.TimestampMs);
        Assert.Equal(7200f, p.CurrentEngineRpm);
        Assert.Equal(9000f, p.EngineMaxRpm);
        Assert.Equal((4.5f, -0.5f, -12f), (p.AccelerationX, p.AccelerationY, p.AccelerationZ));
        Assert.Equal((0.1f, 0.6f, 0.3f, 0.9f), (p.SuspensionFL, p.SuspensionFR, p.SuspensionRL, p.SuspensionRR));
        Assert.Equal(1234, p.CarOrdinal);
        Assert.Equal(5, p.CarClass);
        Assert.Equal(812, p.CarPerformanceIndex);
        Assert.Equal((1.5f, -2.5f, 3.25f), (p.PositionX, p.PositionY, p.PositionZ));
        Assert.Equal(50f, p.Speed);
        Assert.Equal((180f, 181f, 182f, 183f), (p.TireTempFL, p.TireTempFR, p.TireTempRL, p.TireTempRR));
        Assert.Equal(0.75f, p.Fuel);
        Assert.Equal(1500f, p.DistanceTraveled);
        Assert.Equal((100.5f, 101.25f, 30f), (p.BestLap, p.LastLap, p.CurrentLap));
        Assert.Equal(3, p.LapNumber);
        Assert.Equal(4, p.RacePosition);
        Assert.Equal(255, p.Accel);
        Assert.Equal(128, p.Brake);
        Assert.Equal(4, p.Gear);
        Assert.Equal(-64, p.Steer);
        Assert.True(p.HasFm8Extension);
        Assert.Equal((0.1f, 0.2f, 0.3f, 0.4f), (p.TireWearFL, p.TireWearFR, p.TireWearRL, p.TireWearRR));
        Assert.Equal(860, p.TrackOrdinal);
    }

    [Fact]
    public void Parses_fm7_packet_without_extension()
    {
        var bytes = new ForzaPacketBuilder(311).SpeedMps(10f).Build();
        Assert.True(ForzaPacketParser.TryParse(bytes, out var p));
        Assert.False(p.HasFm8Extension);
        Assert.Equal(10f, p.Speed);
    }

    [Theory]
    [InlineData(0)]
    [InlineData(232)]
    [InlineData(324)]
    [InlineData(400)]
    public void Rejects_other_lengths(int length)
    {
        Assert.False(ForzaPacketParser.TryParse(new byte[length], out _));
    }
}
