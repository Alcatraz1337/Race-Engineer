using System.Net;
using System.Net.Sockets;
using RaceEngineer.Core.Net;
using RaceEngineer.Core.Recording;
using RaceEngineer.Forza;

namespace RaceEngineer.Tests;

public class PacketRecordingTests
{
    private static MemoryStream Record(params RawPacket[] packets)
    {
        var ms = new MemoryStream();
        using (var w = new PacketRecordingWriter(new NonClosingStream(ms), "fm8"))
            foreach (var p in packets) w.Write(p);
        ms.Position = 0;
        return ms;
    }

    [Fact]
    public void Round_trips_packets()
    {
        var a = new RawPacket(TimeSpan.FromMilliseconds(1), [1, 2, 3]);
        var b = new RawPacket(TimeSpan.FromMilliseconds(17), new byte[331]);
        using var r = PacketRecordingReader.Open(Record(a, b));
        Assert.Equal("fm8", r.GameId);
        var all = r.ReadAll().ToList();
        Assert.Equal(2, all.Count);
        Assert.Equal(a.Offset, all[0].Offset);
        Assert.Equal(a.Data, all[0].Data);
        Assert.Equal(331, all[1].Data.Length);
    }

    [Fact]
    public void Tolerates_truncated_tail()
    {
        var ms = Record(new RawPacket(TimeSpan.Zero, [9, 9]), new RawPacket(TimeSpan.FromSeconds(1), new byte[100]));
        var truncated = new MemoryStream(ms.ToArray()[..^50]);
        using var r = PacketRecordingReader.Open(truncated);
        Assert.Single(r.ReadAll());
    }

    [Fact]
    public void Rejects_bad_magic()
    {
        Assert.Throws<InvalidDataException>(() => PacketRecordingReader.Open(new MemoryStream(new byte[20])));
    }

    [Fact]
    public async Task Source_over_recording_yields_race_on_frames_in_order()
    {
        var path = Path.Combine(Path.GetTempPath(), $"re-test-{Guid.NewGuid():N}.rerc");
        try
        {
            using (var w = new PacketRecordingWriter(path, "fm8"))
            {
                w.Write(new RawPacket(TimeSpan.Zero, new ForzaPacketBuilder().IsRaceOn(false).Build()));
                w.Write(new RawPacket(TimeSpan.FromMilliseconds(16), new ForzaPacketBuilder().Distance(1).Build()));
                w.Write(new RawPacket(TimeSpan.FromMilliseconds(32), new byte[10]));
                w.Write(new RawPacket(TimeSpan.FromMilliseconds(48), new ForzaPacketBuilder().Distance(2).Build()));
            }
            var source = ForzaMotorsportSource.FromRecording(path, speed: 0);
            var frames = new List<float>();
            await foreach (var f in source.ReadFramesAsync())
                frames.Add(f.LapDistance);
            Assert.Equal([1f, 2f], frames);
            Assert.Equal(1, source.RejectedPackets);
        }
        finally
        {
            File.Delete(path);
        }
    }

    private sealed class NonClosingStream(Stream inner) : Stream
    {
        public override bool CanRead => inner.CanRead;
        public override bool CanSeek => inner.CanSeek;
        public override bool CanWrite => inner.CanWrite;
        public override long Length => inner.Length;
        public override long Position { get => inner.Position; set => inner.Position = value; }
        public override void Flush() => inner.Flush();
        public override int Read(byte[] buffer, int offset, int count) => inner.Read(buffer, offset, count);
        public override long Seek(long offset, SeekOrigin origin) => inner.Seek(offset, origin);
        public override void SetLength(long value) => inner.SetLength(value);
        public override void Write(byte[] buffer, int offset, int count) => inner.Write(buffer, offset, count);
        protected override void Dispose(bool disposing) => Flush();
    }
}

public class UdpPacketReceiverTests
{
    [Fact]
    public async Task Receives_and_forwards()
    {
        using var forwardTarget = new UdpClient(new IPEndPoint(IPAddress.Loopback, 0));
        var forwardEp = (IPEndPoint)forwardTarget.Client.LocalEndPoint!;
        using var receiver = new UdpPacketReceiver(0, forwardEp);
        using var sender = new UdpClient();
        using var cts = new CancellationTokenSource(TimeSpan.FromSeconds(5));

        var payload = new byte[] { 1, 2, 3, 4 };
        await sender.SendAsync(payload, new IPEndPoint(IPAddress.Loopback, receiver.Port), cts.Token);

        await using var e = receiver.ReceiveAsync(cts.Token).GetAsyncEnumerator(cts.Token);
        Assert.True(await e.MoveNextAsync());
        Assert.Equal(payload, e.Current.Data);

        var forwarded = await forwardTarget.ReceiveAsync(cts.Token);
        Assert.Equal(payload, forwarded.Buffer);
    }
}
