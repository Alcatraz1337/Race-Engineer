using RaceEngineer.Core.Laps;
using RaceEngineer.Core.Storage;

namespace RaceEngineer.Core.Analysis;

/// <summary>Everything known about one finished lap; shared by the AI coach, rule fallback and overlay.</summary>
public sealed record LapReport
{
    public required ComboKey Combo { get; init; }
    public required int LapNumber { get; init; }
    public required float LapTime { get; init; }
    public required LapKind Kind { get; init; }
    /// <summary>Beat (not just set) a previously stored personal best.</summary>
    public bool IsNewPersonalBest { get; init; }
    /// <summary>Within a few hundredths of the stored personal best.</summary>
    public bool TiedPersonalBest { get; init; }
    /// <summary>First valid lap ever for this combo; it became the PB by default.</summary>
    public bool IsFirstReference { get; init; }
    public LapComparison? VsPrevious { get; init; }
    public LapComparison? VsBest { get; init; }
    public CornerMap? CornerMap { get; init; }

    /// <summary>The comparison worth coaching on: PB if we have one, else the previous lap.</summary>
    public LapComparison? Primary => VsBest ?? VsPrevious;
}

/// <summary>
/// Owns reference laps: previous valid lap in this session and the stored personal best per combo.
/// Corner maps are detected once per combo and then fixed, so "T4" always means the same corner.
/// </summary>
public sealed class LapCoordinator(IReferenceStore store, AnalysisSettings? settings = null)
{
    private const float TieSeconds = 0.05f;
    private readonly LapAnalyzer _analyzer = new(settings);
    private readonly AnalysisSettings _settings = settings ?? new AnalysisSettings();
    private readonly Dictionary<ComboKey, LapTrace> _previous = [];
    private readonly Dictionary<ComboKey, float> _sessionLength = [];

    /// <summary>Raised when the reference used for live track position changes (new PB, new map, deletion).</summary>
    public event Action<ComboKey>? ReferenceChanged;

    public float? TrackLength(ComboKey combo) =>
        store.GetTrackLength(combo) ?? (_sessionLength.TryGetValue(combo, out var l) ? l : null);

    /// <summary>Best lap to locate the car on: PB, else the last valid lap of this session.</summary>
    public LapTrace? LiveReference(ComboKey combo) => store.GetPersonalBest(combo) ?? _previous.GetValueOrDefault(combo);

    public CornerMap? CornerMap(ComboKey combo) => store.GetCornerMap(combo);

    public bool DeletePersonalBest(ComboKey combo)
    {
        var deleted = store.DeletePersonalBest(combo);
        if (deleted) ReferenceChanged?.Invoke(combo);
        return deleted;
    }

    /// <summary>Analyse a finished lap. Returns null when the lap isn't worth coaching (partial, rewound...).</summary>
    public LapReport? OnLapCompleted(CompletedLap lap)
    {
        var combo = lap.Trace.Combo;
        if (lap.IsReferenceEligible)
            _sessionLength[combo] = lap.Trace.Length;
        if (!lap.IsCoachable)
            return null;

        var pb = store.GetPersonalBest(combo);
        var prev = _previous.GetValueOrDefault(combo);

        var map = store.GetCornerMap(combo);
        if (map is null)
        {
            var source = pb ?? (lap.IsReferenceEligible ? lap.Trace : prev);
            if (source is not null)
            {
                var corners = CornerDetector.Detect(source, _settings);
                if (corners.Count > 0)
                {
                    map = new CornerMap(combo, corners);
                    store.SaveCornerMap(map);
                    ReferenceChanged?.Invoke(combo);
                }
            }
        }
        var effectiveMap = map ?? new CornerMap(combo, []);

        var report = new LapReport
        {
            Combo = combo,
            LapNumber = lap.Trace.LapNumber,
            LapTime = lap.Trace.LapTime,
            Kind = lap.Kind,
            VsPrevious = prev is null ? null : _analyzer.Compare(lap.Trace, prev, effectiveMap),
            VsBest = pb is null ? null : _analyzer.Compare(lap.Trace, pb, effectiveMap),
            CornerMap = map,
        };

        if (lap.IsReferenceEligible)
        {
            _previous[combo] = lap.Trace;
            if (pb is null || lap.Trace.LapTime < pb.LapTime)
            {
                store.SavePersonalBest(lap.Trace);
                report = report with { IsNewPersonalBest = pb is not null, IsFirstReference = pb is null };
                ReferenceChanged?.Invoke(combo);
            }
            else if (prev is null)
            {
                ReferenceChanged?.Invoke(combo); // first session lap: live reference may have just appeared
            }
        }

        if (pb is not null && !report.IsNewPersonalBest && MathF.Abs(lap.Trace.LapTime - pb.LapTime) <= TieSeconds)
            report = report with { TiedPersonalBest = true };

        return report;
    }
}
