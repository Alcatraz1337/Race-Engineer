namespace RaceEngineer.Core.Strategy;

/// <summary>Laps of fuel left, and which tyre reaches the wear limit first.</summary>
public sealed record Projection(float? FuelLaps, int? WorstTyre /*0 FL,1 FR,2 RL,3 RR*/, float? TyreLapsToLimit, TireQuad? WearPerLap);

/// <summary>Whether the car can reach the flag, or when to box and why.</summary>
/// <remarks><c>Reason</c> is "fuel", "tyres" or "fuel and tyres": what is short, or (when good to the end) what is known to be fine.</remarks>
public sealed record PitCall(bool GoodToEnd, int? BoxLap, string? Reason);

public static class Projections
{
    public static Projection Project(IReadOnlyList<StintLap> stint, float? fuelPerLap, float? fuelNow, StrategySettings s)
    {
        float? fuelLaps = fuelPerLap is > 0 && fuelNow is { } now ? now / fuelPerLap.Value : null;

        var clean = stint.Where(l => l.Clean && l.WearAtEnd is not null).ToList();
        if (clean.Count < 2 || clean[^1].LapNumber <= clean[0].LapNumber)
            return new Projection(fuelLaps, null, null, null);

        var first = clean[0];
        var last = clean[^1];
        float between = last.LapNumber - first.LapNumber;
        var a = first.WearAtEnd!.Value;
        var b = last.WearAtEnd!.Value;
        var rate = new TireQuad((b.FL - a.FL) / between, (b.FR - a.FR) / between,
            (b.RL - a.RL) / between, (b.RR - a.RR) / between);

        float[] wear = [b.FL, b.FR, b.RL, b.RR];
        float[] rates = [rate.FL, rate.FR, rate.RL, rate.RR];
        int? worst = null;
        float best = float.MaxValue;
        for (var i = 0; i < 4; i++)
        {
            float laps;
            if (wear[i] >= s.TyreLimit) laps = 0;
            else if (rates[i] <= 0) continue; // not wearing: never reaches the limit
            else laps = (s.TyreLimit - wear[i]) / rates[i];
            if (laps < best) { best = laps; worst = i; }
        }
        return new Projection(fuelLaps, worst, worst is null ? null : best, rate);
    }

    public static PitCall? PitWindow(Projection p, int lapsCompleted, int raceLaps)
    {
        if (p.FuelLaps is null && p.TyreLapsToLimit is null) return null;
        var toGo = raceLaps - lapsCompleted;
        var fuelShort = p.FuelLaps is { } f && f < toGo;
        var tyresShort = p.TyreLapsToLimit is { } t && t < toGo;
        if (!fuelShort && !tyresShort)
        {
            // Only claim what has actually been measured; tyres that measurably don't wear count as known.
            var fuelKnown = p.FuelLaps is not null;
            var tyresKnown = p.TyreLapsToLimit is not null || p.WearPerLap is not null;
            return new PitCall(true, null, fuelKnown && tyresKnown ? "fuel and tyres" : fuelKnown ? "fuel" : "tyres");
        }

        var limiting = MathF.Min(fuelShort ? p.FuelLaps!.Value : float.MaxValue,
            tyresShort ? p.TyreLapsToLimit!.Value : float.MaxValue);
        var reason = fuelShort && tyresShort ? "fuel and tyres" : fuelShort ? "fuel" : "tyres";
        return new PitCall(false, lapsCompleted + (int)MathF.Floor(limiting), reason);
    }
}
