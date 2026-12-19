using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using NAudio.Wave;

namespace PulseRoute;

public sealed class BusRecorder : IDisposable
{
    private static readonly WaveFormat Format = WaveFormat.CreateIeeeFloatWaveFormat(48000, 2);
    private readonly Dictionary<string, BufferedWaveProvider> _sources;
    private readonly WaveFileWriter _writer;
    private readonly CancellationTokenSource _stop = new();
    private volatile bool _closing;
    private readonly Task _worker;
    private readonly object _gate = new();

    public BusRecorder(string path, IEnumerable<string> buses)
    {
        _sources = buses.Distinct(StringComparer.OrdinalIgnoreCase).ToDictionary(bus => bus,
            _ => new BufferedWaveProvider(Format) { DiscardOnBufferOverflow = true, BufferDuration = TimeSpan.FromSeconds(3) });
        _writer = new WaveFileWriter(path, Format);
        _worker = Task.Run(WriteLoop);
    }
    public void Accept(string bus, float[] samples, int offset, int count)
    {
        if (!_sources.TryGetValue(bus, out var source)) return;
        var bytes = new byte[count * sizeof(float)];
        Buffer.BlockCopy(samples, offset, bytes, 0, bytes.Length);
        source.AddSamples(bytes, 0, bytes.Length);
    }
    private void WriteLoop()
    {
        const int frames = 480 * 2;
        var bytes = new byte[frames * sizeof(float)]; var mixed = new float[frames]; var input = new float[frames];
        while (!_closing || HasBufferedData())
        {
            Array.Clear(mixed, 0, mixed.Length); var got = 0;
            foreach (var source in _sources.Values)
            {
                var requested = _closing ? Math.Min(source.BufferedBytes, bytes.Length) : bytes.Length;
                if (requested <= 0 || (!_closing && source.BufferedBytes < bytes.Length)) continue;
                var read = source.Read(bytes, 0, requested); if (read <= 0) continue;
                Buffer.BlockCopy(bytes, 0, input, 0, read); var count = read / sizeof(float);
                for (var i = 0; i < count; i++) mixed[i] += input[i]; got = Math.Max(got, count);
            }
            if (got > 0)
            {
                for (var i = 0; i < got; i++) mixed[i] = Math.Clamp(mixed[i], -1f, 1f);
                Buffer.BlockCopy(mixed, 0, bytes, 0, got * sizeof(float));
                lock (_gate) _writer.Write(bytes, 0, got * sizeof(float));
            }
            Thread.Sleep(5);
        }
    }
    private bool HasBufferedData() => _sources.Values.Any(source => source.BufferedBytes > 0);
    public void Dispose()
    {
        _closing = true;
        try { _worker.Wait(1500); } catch { }
        _stop.Cancel();
        lock (_gate) _writer.Dispose(); _stop.Dispose();
    }
}
