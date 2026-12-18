using System.Diagnostics;
using System.Runtime.CompilerServices;
using System.Text;

namespace RaceEngineer.Core.Recording;

/// <summary>One raw datagram plus when it arrived, relative to the start of the stream.</summary>
public readonly record struct RawPacket(TimeSpan Offset, byte[] Data);

/// <summary>
/// .rerc file: "RERC" | u16 version | u8 len + UTF-8 game id | repeat (i64 offset ticks | u16 length | bytes).
/// Uncompressed so a crash leaves everything up to the last record readable.
/// </summary>
internal static class RecordingFormat
{
    public static ReadOnlySpan<byte> Magic => "RERC"u8;
    public const ushort Version = 1;
}

public sealed class PacketRecordingWriter : IDisposable
{
    private readonly BinaryWriter _w;

    public string? Path { get; }
    public long PacketCount { get; private set; }

    public PacketRecordingWriter(string path, string gameId)
        : this(new FileStream(path, FileMode.CreateNew, FileAccess.Write, FileShare.Read, 1 << 16), gameId)
    {
        Path = path;
    }

    public PacketRecordingWriter(Stream stream, string gameId)
    {
        _w = new BinaryWriter(stream, Encoding.UTF8, leaveOpen: false);
        _w.Write(RecordingFormat.Magic);
        _w.Write(RecordingFormat.Version);
        var id = Encoding.UTF8.GetBytes(gameId);
        _w.Write((byte)id.Length);
        _w.Write(id);
        _w.Flush();
    }

    public void Write(RawPacket packet)
    {
        _w.Write(packet.Offset.Ticks);
        _w.Write((ushort)packet.Data.Length);
        _w.Write(packet.Data);
        PacketCount++;
        // Hand each packet to the OS (not an fsync) so a killed process loses nothing.
        _w.Flush();
    }

    public void Dispose() => _w.Dispose();
}

public sealed class PacketRecordingReader : IDisposable
{
    private readonly BinaryReader _r;

    public string GameId { get; }

    private PacketRecordingReader(Stream stream)
    {
        _r = new BinaryReader(stream, Encoding.UTF8, leaveOpen: false);
        Span<byte> magic = stackalloc byte[4];
        if (stream.ReadAtLeast(magic, 4, throwOnEndOfStream: false) != 4 || !magic.SequenceEqual(RecordingFormat.Magic))
            throw new InvalidDataException("Not a RaceEngineer recording (bad magic).");
        var version = _r.ReadUInt16();
        if (version != RecordingFormat.Version)
            throw new InvalidDataException($"Unsupported recording version {version}.");
        GameId = Encoding.UTF8.GetString(_r.ReadBytes(_r.ReadByte()));
    }

    public static PacketRecordingReader Open(string path) =>
        new(new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite, 1 << 16));

    public static PacketRecordingReader Open(Stream stream) => new(stream);

    /// <summary>Reads all packets; a truncated final record (crash mid-write) is silently dropped.</summary>
    public IEnumerable<RawPacket> ReadAll()
    {
        while (TryReadNext(out var p))
            yield return p;
    }

    /// <summary>Replays packets. speed 0 = as fast as possible, 1 = realtime, 2 = double speed.</summary>
    public async IAsyncEnumerable<RawPacket> ReadAsync(double speed, [EnumeratorCancellation] CancellationToken ct = default)
    {
        var clock = Stopwatch.StartNew();
        foreach (var p in ReadAll())
        {
            ct.ThrowIfCancellationRequested();
            if (speed > 0)
            {
                var due = TimeSpan.FromTicks((long)(p.Offset.Ticks / speed));
                var wait = due - clock.Elapsed;
                if (wait > TimeSpan.FromMilliseconds(1))
                    await Task.Delay(wait, ct);
            }
            yield return p;
        }
    }

    private bool TryReadNext(out RawPacket packet)
    {
        packet = default;
        try
        {
            var ticks = _r.ReadInt64();
            var len = _r.ReadUInt16();
            var data = _r.ReadBytes(len);
            if (data.Length != len)
                return false;
            packet = new RawPacket(TimeSpan.FromTicks(ticks), data);
            return true;
        }
        catch (EndOfStreamException)
        {
            return false;
        }
    }

    public void Dispose() => _r.Dispose();
}
