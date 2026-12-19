using System;
using System.Buffers.Binary;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.Linq;
using System.Net;
using System.Net.Sockets;
using System.Threading;
using System.Threading.Tasks;

namespace PulseRoute;

/// <summary>Lightweight LAN audio transport used by VAR Mixer. It deliberately uses small UDP packets
/// containing 32-bit float stereo PCM; this keeps latency predictable and makes a future Android client simple.</summary>
public sealed class AudioOverNetworkSender : IDisposable
{
    private const int Header = 24, PacketFrames = 144, PacketSamples = PacketFrames * 2;
    private readonly UdpClient _udp = new(AddressFamily.InterNetwork);
    private readonly BlockingCollection<byte[]> _queue = new(64);
    private readonly CancellationTokenSource _stop = new();
    private readonly IPEndPoint _target;
    private readonly int _sampleRate;
    private readonly Task _worker;
    private uint _sequence;
    private readonly object _packetGate = new();
    private readonly float[] _pending = new float[PacketSamples];
    private int _pendingCount;
    private int _disposed;
    public long PacketsSent { get; private set; }
    public AudioOverNetworkSender(string host, int port, int sampleRate)
    {
        var address = IPAddress.TryParse(host, out var parsed) ? parsed : Dns.GetHostAddresses(host).First(x => x.AddressFamily == AddressFamily.InterNetwork);
        _target = new IPEndPoint(address, Math.Clamp(port, 1024, 65535)); _sampleRate = sampleRate;
        _worker = Task.Factory.StartNew(Worker, CancellationToken.None, TaskCreationOptions.LongRunning, TaskScheduler.Default);
    }
    public void Enqueue(float[] samples, int offset, int count)
    {
        lock (_packetGate)
        {
            if (Volatile.Read(ref _disposed) != 0) return;
            for (var pos = 0; pos < count;)
            {
                var n = Math.Min(PacketSamples - _pendingCount, count - pos);
                Array.Copy(samples, offset + pos, _pending, _pendingCount, n);
                pos += n; _pendingCount += n;
                if (_pendingCount != PacketSamples) continue;
                var packet = new byte[Header + PacketSamples * 4];
                packet[0] = (byte)'V'; packet[1] = (byte)'A'; packet[2] = (byte)'R'; packet[3] = 1;
                BinaryPrimitives.WriteUInt32LittleEndian(packet.AsSpan(4, 4), ++_sequence);
                BinaryPrimitives.WriteInt32LittleEndian(packet.AsSpan(8, 4), _sampleRate);
                BinaryPrimitives.WriteUInt16LittleEndian(packet.AsSpan(12, 2), 2);
                BinaryPrimitives.WriteUInt16LittleEndian(packet.AsSpan(14, 2), PacketFrames);
                BinaryPrimitives.WriteInt64LittleEndian(packet.AsSpan(16, 8), DateTime.UtcNow.Ticks);
                Buffer.BlockCopy(_pending, 0, packet, Header, PacketSamples * 4);
                _pendingCount = 0;
                if (!_queue.TryAdd(packet)) { _queue.TryTake(out _); _queue.TryAdd(packet); }
            }
        }
    }
    private void Worker()
    {
        using var clock = new AudioPacer(_sampleRate);
        try { foreach (var packet in _queue.GetConsumingEnumerable(_stop.Token)) { _udp.Send(packet, packet.Length, _target); PacketsSent++; clock.WaitAfterFrames(PacketFrames, _stop.Token); } }
        catch (OperationCanceledException) { }
        catch { }
    }
    public void Dispose()
    {
        lock (_packetGate) { if (Interlocked.Exchange(ref _disposed, 1) != 0) return; _stop.Cancel(); _queue.CompleteAdding(); }
        _udp.Dispose(); try { _worker.Wait(1000); } catch { }
        if (_worker.IsCompleted) { _stop.Dispose(); _queue.Dispose(); }
    }
}

public sealed class AudioOverNetworkReceiver : IDisposable
{
    private readonly UdpClient _udp;
    private readonly CancellationTokenSource _stop = new();
    private readonly Task _worker;
    private readonly Action<float[]> _onSamples;
    private IPEndPoint _remote = new(IPAddress.Any, 0);
    private long _lastPacket;
    public int Port { get; }
    public long PacketsReceived { get; private set; }
    public long PacketsLost { get; private set; }
    public DateTime LastPacketUtc => _lastPacket == 0 ? DateTime.MinValue : new DateTime(Interlocked.Read(ref _lastPacket), DateTimeKind.Utc);
    public AudioOverNetworkReceiver(int port, Action<float[]> onSamples)
    {
        Port = Math.Clamp(port, 1024, 65535); _onSamples = onSamples; _udp = new UdpClient(AddressFamily.InterNetwork); _udp.Client.Bind(new IPEndPoint(IPAddress.Any, Port)); _udp.Client.ReceiveTimeout = 250; _worker = Task.Run(Worker);
    }
    private void Worker()
    {
        uint previous = 0;
        try
        {
            while (!_stop.IsCancellationRequested)
            {
                byte[] data;
                try { data = _udp.Receive(ref _remote); } catch (SocketException ex) when (ex.SocketErrorCode == SocketError.TimedOut) { continue; }
                if (data.Length < 24 || data[0] != 'V' || data[1] != 'A' || data[2] != 'R' || data[3] != 1) continue;
                var seq = BinaryPrimitives.ReadUInt32LittleEndian(data.AsSpan(4, 4));
                if (previous != 0 && seq > previous + 1) PacketsLost += seq - previous - 1; previous = seq; PacketsReceived++;
                Interlocked.Exchange(ref _lastPacket, DateTime.UtcNow.Ticks);
                var count = (data.Length - 24) / 4; var samples = new float[count]; Buffer.BlockCopy(data, 24, samples, 0, count * 4); _onSamples(samples);
            }
        }
        catch (OperationCanceledException) { } catch (ObjectDisposedException) { } catch { }
    }
    public void Dispose() { _stop.Cancel(); _udp.Dispose(); try { _worker.Wait(250); } catch { } _stop.Dispose(); }
}

public sealed record AonStatus(string Mode, string Address, int Port, long Sent, long Received, long Lost, DateTime LastPacketUtc);
