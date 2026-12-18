using System.Numerics;
using System.Text.Json;
using Microsoft.Data.Sqlite;
using RaceEngineer.Core.Analysis;
using RaceEngineer.Core.Laps;

namespace RaceEngineer.Core.Storage;

/// <summary>Persistent per-combo data: personal best lap trace, fixed corner map, known track length.</summary>
public interface IReferenceStore
{
    LapTrace? GetPersonalBest(ComboKey combo);
    void SavePersonalBest(LapTrace lap);
    bool DeletePersonalBest(ComboKey combo);
    CornerMap? GetCornerMap(ComboKey combo);
    void SaveCornerMap(CornerMap map);
    float? GetTrackLength(ComboKey combo);
}

public sealed class InMemoryReferenceStore : IReferenceStore
{
    private readonly Dictionary<ComboKey, LapTrace> _pb = [];
    private readonly Dictionary<ComboKey, CornerMap> _maps = [];

    public LapTrace? GetPersonalBest(ComboKey combo) => _pb.GetValueOrDefault(combo);
    public void SavePersonalBest(LapTrace lap) => _pb[lap.Combo] = lap;
    public bool DeletePersonalBest(ComboKey combo) => _pb.Remove(combo);
    public CornerMap? GetCornerMap(ComboKey combo) => _maps.GetValueOrDefault(combo);
    public void SaveCornerMap(CornerMap map) => _maps[map.Combo] = map;
    public float? GetTrackLength(ComboKey combo) =>
        _pb.Values.FirstOrDefault(l => l.Combo.Game == combo.Game && l.Combo.TrackId == combo.TrackId)?.Length;
}

/// <summary>SQLite store at %LOCALAPPDATA%\RaceEngineer\race-engineer.db.</summary>
public sealed class SqliteReferenceStore : IReferenceStore, IDisposable
{
    private readonly SqliteConnection _db;
    private readonly Lock _lock = new();

    public SqliteReferenceStore(string path)
    {
        _db = new SqliteConnection(new SqliteConnectionStringBuilder { DataSource = path }.ToString());
        _db.Open();
        Exec("""
            PRAGMA journal_mode = WAL;
            CREATE TABLE IF NOT EXISTS personal_best (
                combo TEXT PRIMARY KEY,
                game TEXT NOT NULL, car_ordinal INTEGER NOT NULL, car_class INTEGER NOT NULL,
                car_pi INTEGER NOT NULL, track_id INTEGER NOT NULL,
                lap_number INTEGER NOT NULL, lap_time REAL NOT NULL, length REAL NOT NULL,
                recorded_at TEXT NOT NULL, trace BLOB NOT NULL);
            CREATE TABLE IF NOT EXISTS corner_map (
                combo TEXT PRIMARY KEY, corners TEXT NOT NULL, created_at TEXT NOT NULL);
            """);
    }

    public LapTrace? GetPersonalBest(ComboKey combo)
    {
        lock (_lock)
        {
            using var cmd = Cmd("SELECT lap_number, lap_time, recorded_at, trace FROM personal_best WHERE combo = $c", ("$c", combo.ToString()));
            using var r = cmd.ExecuteReader();
            if (!r.Read()) return null;
            return new LapTrace
            {
                Combo = combo,
                LapNumber = r.GetInt32(0),
                LapTime = r.GetFloat(1),
                RecordedAt = DateTime.Parse(r.GetString(2)),
                Points = TraceCodec.Decode((byte[])r[3]),
            };
        }
    }

    public void SavePersonalBest(LapTrace lap)
    {
        lock (_lock)
        {
            using var cmd = Cmd("""
                INSERT OR REPLACE INTO personal_best
                (combo, game, car_ordinal, car_class, car_pi, track_id, lap_number, lap_time, length, recorded_at, trace)
                VALUES ($c, $g, $co, $cc, $pi, $t, $n, $lt, $len, $at, $tr)
                """,
                ("$c", lap.Combo.ToString()), ("$g", lap.Combo.Game), ("$co", lap.Combo.Car.Ordinal),
                ("$cc", lap.Combo.Car.Class), ("$pi", lap.Combo.Car.PerformanceIndex), ("$t", lap.Combo.TrackId),
                ("$n", lap.LapNumber), ("$lt", lap.LapTime), ("$len", lap.Length),
                ("$at", lap.RecordedAt.ToString("O")), ("$tr", TraceCodec.Encode(lap.Points)));
            cmd.ExecuteNonQuery();
        }
    }

    public bool DeletePersonalBest(ComboKey combo)
    {
        lock (_lock)
        {
            using var cmd = Cmd("DELETE FROM personal_best WHERE combo = $c", ("$c", combo.ToString()));
            return cmd.ExecuteNonQuery() > 0;
        }
    }

    public CornerMap? GetCornerMap(ComboKey combo)
    {
        lock (_lock)
        {
            using var cmd = Cmd("SELECT corners FROM corner_map WHERE combo = $c", ("$c", combo.ToString()));
            return cmd.ExecuteScalar() is string json
                ? new CornerMap(combo, JsonSerializer.Deserialize<CornerDto[]>(json)!.Select(d => d.ToCorner()).ToList())
                : null;
        }
    }

    public void SaveCornerMap(CornerMap map)
    {
        lock (_lock)
        {
            var json = JsonSerializer.Serialize(map.Corners.Select(CornerDto.From).ToArray());
            using var cmd = Cmd("INSERT OR REPLACE INTO corner_map (combo, corners, created_at) VALUES ($c, $j, $at)",
                ("$c", map.Combo.ToString()), ("$j", json), ("$at", DateTime.Now.ToString("O")));
            cmd.ExecuteNonQuery();
        }
    }

    public float? GetTrackLength(ComboKey combo)
    {
        lock (_lock)
        {
            // Any car's PB on this track tells us the lap length.
            using var cmd = Cmd("SELECT AVG(length) FROM personal_best WHERE game = $g AND track_id = $t",
                ("$g", combo.Game), ("$t", combo.TrackId));
            return cmd.ExecuteScalar() is double d ? (float)d : null;
        }
    }

    public void Dispose() => _db.Dispose();

    private void Exec(string sql)
    {
        using var cmd = _db.CreateCommand();
        cmd.CommandText = sql;
        cmd.ExecuteNonQuery();
    }

    private SqliteCommand Cmd(string sql, params (string name, object value)[] args)
    {
        var cmd = _db.CreateCommand();
        cmd.CommandText = sql;
        foreach (var (name, value) in args)
            cmd.Parameters.AddWithValue(name, value);
        return cmd;
    }

    private sealed record CornerDto(int Number, float[] Entry, float[] Apex, float[] Exit, bool IsBraking)
    {
        public static CornerDto From(Corner c) => new(c.Number, V(c.Entry), V(c.Apex), V(c.Exit), c.IsBraking);
        public Corner ToCorner() => new(Number, V(Entry), V(Apex), V(Exit), IsBraking);
        private static float[] V(Vector3 v) => [v.X, v.Y, v.Z];
        private static Vector3 V(float[] a) => new(a[0], a[1], a[2]);
    }
}

/// <summary>Compact binary encoding of trace points (~36 bytes per 2 m).</summary>
public static class TraceCodec
{
    public static byte[] Encode(IReadOnlyList<TracePoint> pts)
    {
        using var ms = new MemoryStream(pts.Count * 36 + 4);
        using var w = new BinaryWriter(ms);
        w.Write(pts.Count);
        foreach (var p in pts)
        {
            w.Write(p.Distance); w.Write(p.Time);
            w.Write(p.Position.X); w.Write(p.Position.Y); w.Write(p.Position.Z);
            w.Write(p.SpeedKmh); w.Write(p.Throttle); w.Write(p.Brake);
            w.Write((sbyte)p.Gear);
        }
        w.Flush();
        return ms.ToArray();
    }

    public static List<TracePoint> Decode(byte[] data)
    {
        using var r = new BinaryReader(new MemoryStream(data));
        var n = r.ReadInt32();
        var list = new List<TracePoint>(n);
        for (var i = 0; i < n; i++)
        {
            list.Add(new TracePoint(r.ReadSingle(), r.ReadSingle(),
                new Vector3(r.ReadSingle(), r.ReadSingle(), r.ReadSingle()),
                r.ReadSingle(), r.ReadSingle(), r.ReadSingle(), r.ReadSByte()));
        }
        return list;
    }
}
