using System;
using System.Collections.Generic;
using System.Linq;
using NAudio.Wave;
using PortAudioSharp;

namespace PulseRoute;

/// <summary>WDM-KS host API through PortAudio. The callback is deliberately tiny and audio-thread safe.</summary>
public static class KernelStreamingAudio
{
    private const int PaWdmKs = 11;
    private static readonly object Gate = new();
    private static bool _initialized;

    private static void EnsureInitialized()
    {
        lock (Gate)
        {
            if (_initialized) return;
            PortAudio.Initialize();
            _initialized = true;
        }
    }

    public static IReadOnlyList<(int Index, string Name, bool Input, bool Output)> GetDevices(int hostApiType = PaWdmKs)
    {
        try
        {
            EnsureInitialized();
            var result = new List<(int, string, bool, bool)>();
            for (var i = 0; i < PortAudio.DeviceCount; i++)
            {
                var info = PortAudio.GetDeviceInfo(i);
                if (info.hostApi != hostApiType) continue;
                result.Add((i, info.name ?? $"WDM-KS {i}", info.maxInputChannels > 0, info.maxOutputChannels > 0));
            }
            return result;
        }
        catch (Exception ex)
        {
            DiagnosticLog.Add("WDM-KS: nie można enumerować urządzeń: " + ex.Message);
            return Array.Empty<(int, string, bool, bool)>();
        }
    }

    public static bool Available => GetDevices().Count > 0;

    public static IWavePlayer OpenOutput(int deviceIndex, WaveFormat format, int bufferFrames, ISampleProvider source)
        => new KernelStreamingOutput(deviceIndex, format, bufferFrames, source);
    public static IWaveIn OpenInput(int deviceIndex, WaveFormat format, int bufferFrames)
        => new KernelStreamingInput(deviceIndex, format, bufferFrames);

    private sealed class KernelStreamingOutput : IWavePlayer
    {
        private readonly Stream _stream;
        private readonly WaveFormat _format;
        private PlaybackState _state;
        private float _volume = 1;
        public event EventHandler<StoppedEventArgs>? PlaybackStopped;
        public PlaybackState PlaybackState => _state;
        public float Volume { get => _volume; set => _volume = Math.Clamp(value, 0, 1); }
        public WaveFormat OutputWaveFormat => _format;

        public KernelStreamingOutput(int deviceIndex, WaveFormat format, int bufferFrames, ISampleProvider source)
        {
            _format = format;
            var parameters = new StreamParameters { device = deviceIndex, channelCount = format.Channels, sampleFormat = SampleFormat.Float32, suggestedLatency = Math.Max(0.01, bufferFrames / (double)format.SampleRate), hostApiSpecificStreamInfo = IntPtr.Zero };
            var pcmBuffer = new float[Math.Max(1, bufferFrames * format.Channels)];
            Stream.Callback callback = (IntPtr input, IntPtr output, uint frames, ref StreamCallbackTimeInfo timeInfo, StreamCallbackFlags flags, IntPtr userData) =>
            {
                var samples = checked((int)frames * format.Channels);
                if (samples > pcmBuffer.Length) pcmBuffer = new float[samples];
                var read = source.Read(pcmBuffer, 0, samples);
                if (read < samples) Array.Clear(pcmBuffer, read, samples - read);
                if (_volume != 1) for (var i = 0; i < samples; i++) pcmBuffer[i] *= _volume;
                System.Runtime.InteropServices.Marshal.Copy(pcmBuffer, 0, output, samples);
                return StreamCallbackResult.Continue;
            };
            _stream = new Stream(null, parameters, format.SampleRate, (uint)bufferFrames, StreamFlags.NoFlag, callback, null);
            _stream.SetFinishedCallback(_ =>
            {
                _state = PlaybackState.Stopped;
                PlaybackStopped?.Invoke(this, new StoppedEventArgs(null));
            });
        }
        public void Init(IWaveProvider waveProvider) { }
        public void Play() { _stream.Start(); _state = PlaybackState.Playing; }
        public void Pause() { _stream.Stop(); _state = PlaybackState.Paused; }
        public void Stop() { _stream.Stop(); _state = PlaybackState.Stopped; }
        public void Dispose() { try { _stream.Stop(); } catch { } _stream.Dispose(); _state = PlaybackState.Stopped; }
    }

    private sealed class KernelStreamingInput : IWaveIn
    {
        private readonly Stream _stream;
        private WaveFormat _format;
        public event EventHandler<WaveInEventArgs>? DataAvailable;
        public event EventHandler<StoppedEventArgs>? RecordingStopped;
        public WaveFormat WaveFormat { get => _format; set => _format = value; }
        public KernelStreamingInput(int deviceIndex, WaveFormat format, int bufferFrames)
        {
            _format = format;
            var parameters = new StreamParameters { device = deviceIndex, channelCount = format.Channels, sampleFormat = SampleFormat.Float32, suggestedLatency = Math.Max(0.01, bufferFrames / (double)format.SampleRate), hostApiSpecificStreamInfo = IntPtr.Zero };
            var byteBuffer = new byte[Math.Max(1, bufferFrames * format.Channels * 4)];
            Stream.Callback callback = (IntPtr input, IntPtr output, uint frames, ref StreamCallbackTimeInfo timeInfo, StreamCallbackFlags flags, IntPtr userData) =>
            {
                var bytes = checked((int)frames * format.Channels * 4);
                if (bytes > byteBuffer.Length) byteBuffer = new byte[bytes];
                System.Runtime.InteropServices.Marshal.Copy(input, byteBuffer, 0, bytes);
                DataAvailable?.Invoke(this, new WaveInEventArgs(byteBuffer, bytes));
                return StreamCallbackResult.Continue;
            };
            _stream = new Stream(parameters, null, format.SampleRate, (uint)bufferFrames, StreamFlags.NoFlag, callback, null);
            _stream.SetFinishedCallback(_ => RecordingStopped?.Invoke(this, new StoppedEventArgs(null)));
        }
        public void StartRecording() => _stream.Start();
        public void StopRecording() { try { _stream.Stop(); } catch { } }
        public void Dispose() { StopRecording(); _stream.Dispose(); }
    }
}
