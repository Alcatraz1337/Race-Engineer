namespace RaceEngineer.Core;

/// <summary>
/// A game telemetry adapter. Enumerating starts it, cancelling stops it.
/// Car/track identity travels on each frame (<see cref="TelemetryFrame.Combo"/>).
/// </summary>
public interface IDataSource
{
    string GameId { get; }
    IAsyncEnumerable<TelemetryFrame> ReadFramesAsync(CancellationToken ct = default);
}
