namespace RaceEngineer.Core.Recording;

/// <summary>
/// Records raw packets for later replay/tuning. The file is only created when the first packet arrives,
/// so running the app without the game leaves no empty recordings. Old recordings are pruned.
/// </summary>
public sealed class SessionRecorder(string gameId, string? directory = null) : IDisposable
{
    private readonly Lock _lock = new();
    private PacketRecordingWriter? _writer;

    public string? CurrentPath => _writer?.Path;

    public void Write(RawPacket packet)
    {
        lock (_lock)
        {
            _writer ??= new PacketRecordingWriter(
                Path.Combine(directory ?? AppPaths.Recordings, $"{gameId}-{DateTime.Now:yyyyMMdd-HHmmss}.rerc"), gameId);
            _writer.Write(packet);
        }
    }

    /// <summary>Deletes recordings older than the given age and keeps total size under a cap.</summary>
    public static void Prune(TimeSpan maxAge, long maxTotalBytes, string? directory = null)
    {
        var files = new DirectoryInfo(directory ?? AppPaths.Recordings).GetFiles("*.rerc")
            .OrderByDescending(f => f.LastWriteTimeUtc).ToList();
        long total = 0;
        foreach (var f in files)
        {
            total += f.Length;
            if (DateTime.UtcNow - f.LastWriteTimeUtc > maxAge || total > maxTotalBytes)
            {
                try { f.Delete(); } catch (IOException) { }
            }
        }
    }

    public void Dispose()
    {
        lock (_lock)
        {
            _writer?.Dispose();
            _writer = null;
        }
    }
}
