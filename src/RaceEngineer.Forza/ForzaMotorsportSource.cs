using System.Net;
using System.Runtime.CompilerServices;
using RaceEngineer.Core;
using RaceEngineer.Core.Net;
using RaceEngineer.Core.Recording;

namespace RaceEngineer.Forza;

/// <summary>Forza Motorsport (2023) data source over live UDP or a recording.</summary>
public sealed class ForzaMotorsportSource : IDataSource
{
    private readonly Func<CancellationToken, IAsyncEnumerable<RawPacket>> _packets;
    private readonly PacketRecordingWriter? _recorder;

    public string GameId => ForzaFrameMapper.GameId;

    /// <summary>Raw packets that didn't parse (wrong game/format selected in Data Out).</summary>
    public long RejectedPackets { get; private set; }
    public long ReceivedPackets { get; private set; }

    public ForzaMotorsportSource(Func<CancellationToken, IAsyncEnumerable<RawPacket>> packets, PacketRecordingWriter? recorder = null)
    {
        _packets = packets;
        _recorder = recorder;
    }

    public static ForzaMotorsportSource FromUdp(int port, IPEndPoint? forwardTo = null, PacketRecordingWriter? recorder = null) =>
        new(ct => ReceiveUdp(port, forwardTo, ct), recorder);

    public static ForzaMotorsportSource FromRecording(string path, double speed) =>
        new(ct => ReadRecording(path, speed, ct));

    public async IAsyncEnumerable<TelemetryFrame> ReadFramesAsync([EnumeratorCancellation] CancellationToken ct = default)
    {
        var mapper = new ForzaFrameMapper();
        await foreach (var raw in _packets(ct).WithCancellation(ct))
        {
            ReceivedPackets++;
            _recorder?.Write(raw);
            if (!ForzaPacketParser.TryParse(raw.Data, out var packet))
            {
                RejectedPackets++;
                continue;
            }
            var frame = mapper.Map(packet);
            if (frame is not null)
                yield return frame;
        }
    }

    private static async IAsyncEnumerable<RawPacket> ReceiveUdp(int port, IPEndPoint? forwardTo, [EnumeratorCancellation] CancellationToken ct)
    {
        using var receiver = new UdpPacketReceiver(port, forwardTo);
        await foreach (var p in receiver.ReceiveAsync(ct))
            yield return p;
    }

    private static async IAsyncEnumerable<RawPacket> ReadRecording(string path, double speed, [EnumeratorCancellation] CancellationToken ct)
    {
        using var reader = PacketRecordingReader.Open(path);
        await foreach (var p in reader.ReadAsync(speed, ct))
            yield return p;
    }
}
