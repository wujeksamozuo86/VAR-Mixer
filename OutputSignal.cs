using System;
using System.Diagnostics;
using System.Threading;
using NAudio.Wave;

namespace PulseRoute;

// Read by WASAPI. The UI polls stored peaks and never runs on the audio thread.
public sealed class OutputSignal : ISampleProvider
{
    private readonly ISampleProvider _source;
    private float _gain = 1, _left, _right, _peakLeft, _peakRight;
    private int _clip;
    private readonly float[] _delay = new float[48000 * 2];
    private int _delayIndex, _delaySamples;
    private long _updated;
    private long _lastReadTimestamp, _maximumReadGapMicroseconds, _readCallbacks;
    public Action<float[], int, int>? Tap { get; set; }
    private readonly System.Collections.Concurrent.ConcurrentDictionary<int, Action<float[], int, int>> _tapSinks = new();
    private int _tapId;
    public int AddTap(Action<float[], int, int> tap) { var id = Interlocked.Increment(ref _tapId); _tapSinks[id] = tap; return id; }
    public void RemoveTap(int id) => _tapSinks.TryRemove(id, out _);
    public OutputTimingSnapshot Timing
    {
        get
        {
            var maximum = Volatile.Read(ref _maximumReadGapMicroseconds) / 1000d;
            return new OutputTimingSnapshot(Interlocked.Read(ref _readCallbacks), maximum);
        }
    }
    public void ResetTiming()
    {
        Interlocked.Exchange(ref _readCallbacks, 0);
        Interlocked.Exchange(ref _maximumReadGapMicroseconds, 0);
        Interlocked.Exchange(ref _lastReadTimestamp, 0);
    }
    public WaveFormat WaveFormat => _source.WaveFormat;
    public OutputSignal(ISampleProvider source) => _source = source;
    public void SetGain(float db) => Volatile.Write(ref _gain, (float)Math.Pow(10, Math.Clamp(db, -60, 12) / 20d));
    public (float Left, float Right) Levels => Environment.TickCount64 - Volatile.Read(ref _updated) > 300
        ? (0, 0) : (Volatile.Read(ref _left), Volatile.Read(ref _right));
    public (float Left, float Right) PeakLevels => (Volatile.Read(ref _peakLeft), Volatile.Read(ref _peakRight));
    public bool ClipLatched => Volatile.Read(ref _clip) != 0;
    public void ClearClip() => Volatile.Write(ref _clip, 0);
    public void SetDelayMilliseconds(int milliseconds, int sampleRate)
    {
        var samples = Math.Clamp((int)Math.Round(milliseconds * sampleRate / 1000d), 0, 48000);
        _delayIndex = 0;
        Volatile.Write(ref _delaySamples, samples * 2);
    }
    public int Read(float[] buffer, int offset, int count)
    {
        var now = Stopwatch.GetTimestamp();
        var previous = Interlocked.Exchange(ref _lastReadTimestamp, now);
        if (previous != 0)
        {
            var gapMicroseconds = (long)Math.Round((now - previous) * 1_000_000d / Stopwatch.Frequency);
            UpdateMaximum(ref _maximumReadGapMicroseconds, gapMicroseconds);
        }
        Interlocked.Increment(ref _readCallbacks);
        var read = _source.Read(buffer, offset, count);
        var gain = Volatile.Read(ref _gain); float left = 0, right = 0;
        for (var i = 0; i < read; i++)
        {
            var sample = buffer[offset + i] * gain;
            var absolute = Math.Abs(sample);
            if (absolute >= 0.99f) Volatile.Write(ref _clip, 1);
            // Final safety limiter: never send a sample above 0 dBFS to the device.
            sample = Math.Clamp(sample, -0.98f, 0.98f);
            var delaySamples = Volatile.Read(ref _delaySamples);
            if (delaySamples > 0)
            {
                var delayed = _delay[_delayIndex];
                _delay[_delayIndex] = sample;
                sample = delayed;
                _delayIndex = (_delayIndex + 1) % delaySamples;
            }
            buffer[offset + i] = sample;
            if ((i & 1) == 0) left = Math.Max(left, Math.Abs(sample));
            else right = Math.Max(right, Math.Abs(sample));
        }
        Volatile.Write(ref _left, left); Volatile.Write(ref _right, right);
        Volatile.Write(ref _peakLeft, Math.Max(left, Volatile.Read(ref _peakLeft) * 0.985f));
        Volatile.Write(ref _peakRight, Math.Max(right, Volatile.Read(ref _peakRight) * 0.985f));
        Volatile.Write(ref _updated, Environment.TickCount64);
        Tap?.Invoke(buffer, offset, read);
        foreach (var sink in _tapSinks.Values) { try { sink(buffer, offset, read); } catch { } }
        return read;
    }

    private static void UpdateMaximum(ref long target, long value)
    {
        var current = Volatile.Read(ref target);
        while (value > current)
        {
            var observed = Interlocked.CompareExchange(ref target, value, current);
            if (observed == current) return;
            current = observed;
        }
    }
}

public readonly record struct OutputTimingSnapshot(long Callbacks, double MaximumGapMilliseconds);
