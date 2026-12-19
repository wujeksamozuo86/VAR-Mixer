using System;
using System.Diagnostics;
using System.Runtime.InteropServices;
using System.Threading;

namespace PulseRoute;

/// <summary>Sample-based monotonic clock for audio paths without a hardware render clock.</summary>
public sealed class AudioPacer : IDisposable
{
    private readonly int _sampleRate;
    private double _deadline = Stopwatch.GetTimestamp();
    private readonly bool _timerPeriod;
    public AudioPacer(int sampleRate)
    {
        if (sampleRate <= 0) throw new ArgumentOutOfRangeException(nameof(sampleRate));
        _sampleRate = sampleRate;
        if (OperatingSystem.IsWindows()) _timerPeriod = timeBeginPeriod(1) == 0;
    }
    public void WaitAfterFrames(int frames, CancellationToken token)
    {
        _deadline += frames * (double)Stopwatch.Frequency / _sampleRate;
        var now = Stopwatch.GetTimestamp();
        // Resume from a long stall without flooding the network with a catch-up burst.
        if (now - _deadline > Stopwatch.Frequency / 10d) _deadline = now;
        while (!token.IsCancellationRequested)
        {
            var remainingMs = (_deadline - Stopwatch.GetTimestamp()) * 1000d / Stopwatch.Frequency;
            if (remainingMs <= 0) break;
            if (token.WaitHandle.WaitOne(Math.Max(1, (int)Math.Ceiling(remainingMs)))) break;
        }
    }
    public void Dispose() { if (_timerPeriod) timeEndPeriod(1); }
    [DllImport("winmm.dll")] private static extern uint timeBeginPeriod(uint period);
    [DllImport("winmm.dll")] private static extern uint timeEndPeriod(uint period);
}
