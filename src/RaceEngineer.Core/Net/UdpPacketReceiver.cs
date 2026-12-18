using System.Diagnostics;
using System.Net;
using System.Net.Sockets;
using System.Runtime.CompilerServices;
using RaceEngineer.Core.Recording;

namespace RaceEngineer.Core.Net;

/// <summary>
/// Receives raw UDP datagrams on localhost. Optionally forwards every datagram unchanged to another
/// endpoint (games only accept one Data Out target, so this lets SimHub etc. run alongside).
/// </summary>
public sealed class UdpPacketReceiver : IDisposable
{
    private readonly UdpClient _client;
    private readonly UdpClient? _forwarder;
    private readonly IPEndPoint? _forwardTo;

    public int Port { get; }

    public UdpPacketReceiver(int port, IPEndPoint? forwardTo = null)
    {
        _client = new UdpClient(new IPEndPoint(IPAddress.Any, port));
        _client.Client.ReceiveBufferSize = 1 << 20;
        Port = ((IPEndPoint)_client.Client.LocalEndPoint!).Port;
        if (forwardTo is not null)
        {
            _forwardTo = forwardTo;
            _forwarder = new UdpClient();
        }
    }

    public async IAsyncEnumerable<RawPacket> ReceiveAsync([EnumeratorCancellation] CancellationToken ct = default)
    {
        var clock = Stopwatch.StartNew();
        while (!ct.IsCancellationRequested)
        {
            UdpReceiveResult result;
            try
            {
                result = await _client.ReceiveAsync(ct);
            }
            catch (OperationCanceledException)
            {
                yield break;
            }
            catch (SocketException)
            {
                // ICMP port-unreachable from a previous forward can surface here on Windows; keep listening.
                continue;
            }

            if (_forwarder is not null)
            {
                try { _forwarder.Send(result.Buffer, result.Buffer.Length, _forwardTo); }
                catch (SocketException) { /* forward target not listening; ignore */ }
            }

            yield return new RawPacket(clock.Elapsed, result.Buffer);
        }
    }

    public void Dispose()
    {
        _client.Dispose();
        _forwarder?.Dispose();
    }
}
