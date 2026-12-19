using System;
using System.Collections.Generic;
using System.Collections.Concurrent;
using System.Linq;
using System.IO;
using System.Diagnostics;
using System.Threading;
using System.Threading.Tasks;
using NAudio.CoreAudioApi;
using NAudio.Wave;
using NAudio.Wave.SampleProviders;

namespace PulseRoute;

/// <summary>
/// Real-time, shared-mode mixer. Every source is normalized to 48 kHz stereo float
/// and can be sent to any selected A/B bus. It intentionally owns no WPF objects.
/// </summary>
public sealed class AudioRouter : IDisposable
{
    private readonly WaveFormat _mixFormat;
    private readonly int _sampleRate;
    private readonly MMDeviceEnumerator _devices = new();
    private readonly ConcurrentDictionary<string, ChannelFeed> _channels = new();
    private readonly Dictionary<string, OutputBus> _buses = [];
    private readonly Dictionary<string, float> _outputGains = [];
    private readonly Dictionary<string, int> _outputDelays = [];
    private readonly Dictionary<string, (OutputSignal Signal, int TapId, AudioOverNetworkSender Sender)> _networkSenders = [];
    private readonly Dictionary<string, AudioOverNetworkReceiver> _networkReceivers = [];
    private BusRecorder? _busRecorder;
    private int _bufferSize = 256;
    private bool _wasapiExclusive;
    public event Action<string, string>? OutputFaulted;
    public int BufferSize => _bufferSize;
    public int SampleRate => _sampleRate;
    public bool WasapiExclusive => _wasapiExclusive;
    public void SetWasapiExclusive(bool enabled) => _wasapiExclusive = enabled;
    // Physical Exclusive outputs retain event refill and its jitter margin. VB virtual
    // cables need padding-based polling: their event cadence can lag the sample clock.
    public static int WasapiLatencyMilliseconds(int samples, int rate, bool exclusive) =>
        WasapiLatencyMilliseconds(samples, rate, exclusive, exclusive);
    public static int WasapiLatencyMilliseconds(int samples, int rate, bool exclusive, bool eventSync) =>
        Math.Clamp((int)Math.Ceiling(samples * 1000d / rate), exclusive && eventSync ? 20 : 10, 100);
    public static bool UseWasapiEventSync(bool exclusive, string endpointName, string interfaceName = "")
    {
        return ShouldUseWasapiExclusive(exclusive, endpointName, interfaceName);
    }
    public static bool ShouldUseWasapiExclusive(bool requested, string endpointName, string interfaceName = "")
    {
        var name = endpointName + " " + interfaceName;
        return requested && !name.Contains("VB-Audio", StringComparison.OrdinalIgnoreCase)
            && !name.Contains("CABLE", StringComparison.OrdinalIgnoreCase)
            && !name.Contains("Voicemeeter", StringComparison.OrdinalIgnoreCase)
            && !name.Contains("Virtual Audio Cable", StringComparison.OrdinalIgnoreCase);
    }
    public AudioRouter(int sampleRate = 48000)
    {
        _sampleRate = sampleRate is 44100 or 48000 ? sampleRate : 48000;
        _mixFormat = WaveFormat.CreateIeeeFloatWaveFormat(_sampleRate, 2);
    }

    public void SetBufferSize(int samples)
    {
        _bufferSize = samples is 128 or 256 or 512 or 1024 ? samples : 256;
        foreach (var item in _buses.Keys.ToArray())
        {
            if (!_buses.TryGetValue(item, out var current) || current.DeviceId is null) continue;
            try
            {
                var endpoint = _devices.GetDevice(current.DeviceId);
                TrySetOutputDevice(item, new AudioEndpoint(endpoint.ID, endpoint.FriendlyName, DataFlow.Render), out _);
            }
            catch { }
        }
    }

    public void SetOutputGain(string bus, float decibels)
    {
        _outputGains[bus] = decibels;
        if (_buses.TryGetValue(bus, out var output)) output.Signal.SetGain(decibels);
    }

    public (float Left, float Right) GetOutputLevels(string bus) =>
        _buses.TryGetValue(bus, out var output) ? output.Signal.Levels : (0, 0);
    public (float Left, float Right) GetOutputPeaks(string bus) =>
        _buses.TryGetValue(bus, out var output) ? output.Signal.PeakLevels : (0, 0);
    public bool GetOutputClip(string bus) => _buses.TryGetValue(bus, out var output) && output.Signal.ClipLatched;
    public void ClearOutputClip(string bus) { if (_buses.TryGetValue(bus, out var output)) output.Signal.ClearClip(); }
    public IReadOnlyList<AudioQueueDiagnostic> GetQueueDiagnostics() => _channels
        .SelectMany(channel => channel.Value.GetDiagnostics(channel.Key))
        .OrderBy(item => item.ChannelId, StringComparer.OrdinalIgnoreCase)
        .ThenBy(item => item.Bus, StringComparer.OrdinalIgnoreCase)
        .ToArray();
    public IReadOnlyList<AudioOutputDiagnostic> GetOutputDiagnostics() => _buses
        .Select(bus => new AudioOutputDiagnostic(bus.Key, bus.Value.Signal.Timing.Callbacks, bus.Value.Signal.Timing.MaximumGapMilliseconds))
        .OrderBy(item => item.Bus, StringComparer.OrdinalIgnoreCase)
        .ToArray();
    public void ResetRuntimeDiagnostics()
    {
        foreach (var channel in _channels.Values) channel.ResetDiagnostics();
        foreach (var bus in _buses.Values) bus.Signal.ResetTiming();
    }
    public async Task<OutputCycleMeasurement?> MeasureOutputCycleAsync(string bus, int callbackCount = 40)
    {
        if (!_buses.TryGetValue(bus, out var output)) return null;
        callbackCount = Math.Clamp(callbackCount, 8, 200);
        var completion = new TaskCompletionSource<double[]>(TaskCreationOptions.RunContinuationsAsynchronously);
        var clock = Stopwatch.StartNew();
        var timestamps = new List<double>(callbackCount + 1);
        var gate = new object();
        var tapId = 0;
        tapId = output.Signal.AddTap((_, _, _) =>
        {
            lock (gate)
            {
                timestamps.Add(clock.Elapsed.TotalMilliseconds);
                if (timestamps.Count >= callbackCount + 1) completion.TrySetResult(timestamps.ToArray());
            }
        });
        try
        {
            var completed = await Task.WhenAny(completion.Task, Task.Delay(3000)).ConfigureAwait(false);
            if (completed != completion.Task) return null;
            var values = await completion.Task.ConfigureAwait(false);
            var intervals = values.Zip(values.Skip(1), (left, right) => right - left).OrderBy(value => value).ToArray();
            return new OutputCycleMeasurement(values[0], Percentile(intervals, .50), Percentile(intervals, .95), intervals[^1], intervals.Length);
        }
        finally { output.Signal.RemoveTap(tapId); }
    }
    private static double Percentile(double[] values, double percentile)
    {
        if (values.Length == 0) return 0;
        var index = Math.Clamp((int)Math.Ceiling(values.Length * percentile) - 1, 0, values.Length - 1);
        return values[index];
    }
    public void SetOutputDelay(string bus, int milliseconds)
    {
        _outputDelays[bus] = Math.Clamp(milliseconds, 0, 1000);
        if (_buses.TryGetValue(bus, out var output)) output.Signal.SetDelayMilliseconds(_outputDelays[bus], _sampleRate);
    }

    public bool StartBusRecording(string path, IEnumerable<string> buses, out string? error)
    {
        error = null;
        var selected = buses.Distinct(StringComparer.OrdinalIgnoreCase).ToArray();
        if (selected.Length == 0) { error = "Wybierz co najmniej jeden bus A/B."; return false; }
        var unavailable = selected.Where(bus => !_buses.ContainsKey(bus)).ToArray();
        if (unavailable.Length > 0) { error = "Przypisz wybrane busy do urządzeń wyjściowych: " + string.Join(", ", unavailable); return false; }
        try
        {
            StopBusRecording(); _busRecorder = new BusRecorder(path, selected);
            foreach (var bus in selected)
            {
                var selectedBus = bus;
                _buses[bus].Signal.Tap = (samples, offset, count) => _busRecorder?.Accept(selectedBus, samples, offset, count);
            }
            return true;
        }
        catch (Exception ex) { error = ex.Message; StopBusRecording(); return false; }
    }
    public void StopBusRecording()
    {
        foreach (var bus in _buses.Values) bus.Signal.Tap = null;
        _busRecorder?.Dispose(); _busRecorder = null;
    }

    public bool TrySetOutputDevice(string bus, AudioEndpoint? endpoint, out string? error)
    {
        error = null;
        // OutputSignal is replaced when a device changes; detach a network tap first so
        // a reconnect cannot leave an orphaned sender running on the old signal.
        StopNetworkSend(bus);
        if (endpoint is null)
        {
            if (_buses.Remove(bus, out var removed)) removed.Dispose();
            return true;
        }
        try
        {
            if (endpoint.Id.StartsWith("asio:", StringComparison.OrdinalIgnoreCase))
            {
                var asioBus = new OutputBus(bus, endpoint.Id[5..], _mixFormat, _sampleRate, _outputGains.GetValueOrDefault(bus), _outputDelays.GetValueOrDefault(bus), _bufferSize, (name, fault) => OutputFaulted?.Invoke(name, fault));
                foreach (var channel in _channels.Values)
                    if (channel.Routes.Contains(bus)) asioBus.Add(channel);
                if (_buses.Remove(bus, out var previousAsio)) previousAsio.Dispose();
                _buses[bus] = asioBus;
                return true;
            }
            if (endpoint.Id.StartsWith("ks:", StringComparison.OrdinalIgnoreCase) && int.TryParse(endpoint.Id[3..], out var ksIndex))
            {
                var ksBus = new OutputBus(bus, ksIndex, _mixFormat, _sampleRate, _outputGains.GetValueOrDefault(bus), _outputDelays.GetValueOrDefault(bus), _bufferSize, (name, fault) => OutputFaulted?.Invoke(name, fault));
                foreach (var channel in _channels.Values)
                    if (channel.Routes.Contains(bus)) ksBus.Add(channel);
                if (_buses.Remove(bus, out var previousKs)) previousKs.Dispose();
                _buses[bus] = ksBus;
                return true;
            }
            var device = _devices.GetDevice(endpoint.Id);
            var replacement = new OutputBus(bus, device, _mixFormat, _sampleRate, _outputGains.GetValueOrDefault(bus), _outputDelays.GetValueOrDefault(bus), _bufferSize, _wasapiExclusive, (name, error) => OutputFaulted?.Invoke(name, error));
            foreach (var channel in _channels.Values)
                if (channel.Routes.Contains(bus)) replacement.Add(channel);
            if (_buses.Remove(bus, out var previous)) previous.Dispose();
            _buses[bus] = replacement;
            return true;
        }
        catch (Exception ex)
        {
            error = ex.Message;
            DiagnosticLog.Add($"Błąd otwarcia wyjścia {bus}: {ex.Message}");
            return false;
        }
    }

    public void ConfigureChannel(string id, WaveFormat sourceFormat)
    {
        if (_channels.TryRemove(id, out var old))
        {
            foreach (var bus in _buses.Values) bus.Remove(old);
            old.Dispose();
        }
        _channels[id] = new ChannelFeed(sourceFormat, _mixFormat, _sampleRate, () => GetReferenceLevel());
    }

    public void Submit(string id, byte[] buffer, int count)
    {
        if (_channels.TryGetValue(id, out var channel)) channel.Write(buffer, count);
    }

    public void SetRoute(string id, string bus, bool enabled)
    {
        if (!_channels.TryGetValue(id, out var channel)) return;
        if (enabled)
        {
            channel.Routes.Add(bus);
            if (_buses.TryGetValue(bus, out var output)) output.Add(channel);
        }
        else
        {
            channel.Routes.Remove(bus);
            if (_buses.TryGetValue(bus, out var output)) output.Remove(channel);
        }
    }

    public void SetGain(string id, float decibels)
    {
        if (_channels.TryGetValue(id, out var channel)) channel.SetGain(decibels);
    }

    public void SetMuted(string id, bool muted)
    {
        if (_channels.TryGetValue(id, out var channel)) channel.SetMuted(muted);
    }

    public void SetSolo(string id, bool solo)
    {
        if (!_channels.TryGetValue(id, out var channel)) return;
        channel.SetSolo(solo);
        var anySolo = _channels.Values.Any(x => x.IsSolo);
        foreach (var item in _channels.Values) item.SetSoloMode(anySolo);
    }

    public void SetDsp(string id, float compressor, float gate, float denoiser, float reverb, float fx, float delay, float pan, bool voiceEnabled = false, string voicePreset = "Naturalny", float voiceDepth = 0, float voiceMix = 60, float voiceRate = 100, float voiceTone = 50, float voicePitch = 0, float voiceFormant = 0, string? vst3Path = null)
    {
        if (_channels.TryGetValue(id, out var channel)) channel.SetDsp(compressor, gate, denoiser, reverb, fx, delay, pan, voiceEnabled, voicePreset, voiceDepth, voiceMix, voiceRate, voiceTone, voicePitch, voiceFormant, vst3Path);
    }

    public void SetPan(string id, float pan)
    {
        if (_channels.TryGetValue(id, out var channel)) channel.SetPan(pan);
    }
    public void SetEq(string id, float bass, float mid, float treble)
    {
        if (_channels.TryGetValue(id, out var channel)) channel.SetEq(bass, mid, treble);
    }
    public void SetEqAdvanced(string id, float bass, float mid, float treble, float bassFrequency, float midFrequency, float trebleFrequency, float q)
    { if (_channels.TryGetValue(id, out var channel)) channel.SetEqAdvanced(bass, mid, treble, bassFrequency, midFrequency, trebleFrequency, q); }
    public void SetMono(string id, bool mono) { if (_channels.TryGetValue(id, out var channel)) channel.SetMono(mono); }
    public void SetStereoWidth(string id, float width) { if (_channels.TryGetValue(id, out var channel)) channel.SetStereoWidth(width); }
    public void SetSwapChannels(string id, bool swap) { if (_channels.TryGetValue(id, out var channel)) channel.SetSwapChannels(swap); }
    public void SetNotches(string id, bool notch50, bool notch60) { if (_channels.TryGetValue(id, out var channel)) channel.SetNotches(notch50, notch60); }
    public void SetEchoCancellation(string id, bool enabled) { if (_channels.TryGetValue(id, out var channel)) channel.SetEchoCancellation(enabled); }
    public bool StartNetworkSend(string bus, string host, int port, out string? error)
    {
        error = null;
        try
        {
            if (!_buses.TryGetValue(bus, out var output))
            {
                output = new OutputBus(bus, _mixFormat, _sampleRate, _outputGains.GetValueOrDefault(bus), _outputDelays.GetValueOrDefault(bus), _bufferSize, (name, fault) => OutputFaulted?.Invoke(name, fault));
                foreach (var channel in _channels.Values) if (channel.Routes.Contains(bus)) output.Add(channel);
                _buses[bus] = output;
            }
            StopNetworkSend(bus);
            var sender = new AudioOverNetworkSender(host, port, _sampleRate);
            var tap = output.Signal.AddTap((samples, offset, count) => sender.Enqueue(samples, offset, count));
            _networkSenders[bus] = (output.Signal, tap, sender); return true;
        }
        catch (Exception ex) { error = ex.Message; return false; }
    }
    public bool StopNetworkSend(string bus)
    {
        if (!_networkSenders.Remove(bus, out var item)) return false;
        item.Signal.RemoveTap(item.TapId); item.Sender.Dispose(); return true;
    }
    public bool StartNetworkReceive(string id, int port, out string? error)
    {
        error = null;
        try
        {
            StopNetworkReceive(id);
            ConfigureChannel(id, WaveFormat.CreateIeeeFloatWaveFormat(_sampleRate, 2));
            var receiver = new AudioOverNetworkReceiver(port, samples =>
            {
                var bytes = new byte[samples.Length * 4]; Buffer.BlockCopy(samples, 0, bytes, 0, bytes.Length); Submit(id, bytes, bytes.Length);
            });
            _networkReceivers[id] = receiver; return true;
        }
        catch (Exception ex) { error = ex.Message; return false; }
    }
    public bool StopNetworkReceive(string id) { if (!_networkReceivers.Remove(id, out var receiver)) return false; receiver.Dispose(); RemoveChannel(id); return true; }
    public IReadOnlyList<AonStatus> GetNetworkStatus() => _networkSenders.Select(x => new AonStatus("Wysyłanie", x.Key, 0, x.Value.Sender.PacketsSent, 0, 0, DateTime.MinValue)).Concat(_networkReceivers.Select(x => new AonStatus("Odbiór", x.Key, x.Value.Port, 0, x.Value.PacketsReceived, x.Value.PacketsLost, x.Value.LastPacketUtc))).ToArray();
    public bool IsNetworkSending(string bus) => _networkSenders.ContainsKey(bus);
    public bool IsNetworkReceiving(string id) => _networkReceivers.ContainsKey(id);
    private float GetReferenceLevel()
    {
        var peak = 0f;
        foreach (var bus in _buses.Values)
        {
            var levels = bus.Signal.Levels;
            peak = Math.Max(peak, Math.Max(levels.Left, levels.Right));
        }
        return peak;
    }
    public void UpdateAutoDucker(string? sourceId, bool enabled, float amountDb = -12)
    {
        var sourceLevel = sourceId is not null && _channels.TryGetValue(sourceId, out var source) ? source.Peak : 0;
        var active = enabled && sourceLevel > 0.045f;
        foreach (var pair in _channels) pair.Value.SetDuckerDb(active && pair.Key != sourceId ? amountDb : 0);
    }

    public void RemoveChannel(string id)
    {
        if (!_channels.TryRemove(id, out var channel)) return;
        foreach (var bus in _buses.Values) bus.Remove(channel);
        channel.Dispose();
    }

    public void Dispose()
    {
        StopBusRecording();
        foreach (var bus in _networkSenders.Keys.ToArray()) StopNetworkSend(bus);
        foreach (var id in _networkReceivers.Keys.ToArray()) StopNetworkReceive(id);
        foreach (var bus in _buses.Values) bus.Dispose();
        foreach (var channel in _channels.Values) channel.Dispose();
        _devices.Dispose();
    }

    private sealed class ChannelFeed : IDisposable
    {
        private readonly OutputPath _monitor;
        private readonly WaveFormat _mixFormat;
        private readonly int _sampleRate;
        private readonly ConcurrentDictionary<string, OutputPath> _paths = new();
        private float _gain;
        private bool _muted;
        private bool _solo;
        private bool _soloMode;
        private float _duckerDb;
        public bool IsSolo => _solo;
        public float Peak => _monitor.Dsp.Peak;
        private (float Compressor, float Gate, float Denoiser, float Reverb, float Fx, float Delay, float Pan, bool VoiceEnabled, string VoicePreset, float VoiceDepth, float VoiceMix, float VoiceRate, float VoiceTone, float VoicePitch, float VoiceFormant, string? Vst3Path) _dspValues;
        private float _eqBass, _eqMid, _eqTreble;
        private readonly Func<float> _echoReference;
        private bool _echoCancellation;
        private bool _mono;
        private float _stereoWidth = 100;
        private bool _swapChannels;
        private bool _notch50, _notch60;
        private long _lastWriteTimestamp, _firstWriteTimestamp, _writeCount, _maximumWriteGapMicroseconds;
        public readonly ISampleProvider Samples;
        public readonly HashSet<string> Routes = [];
        public ChannelFeed(WaveFormat source, WaveFormat mixFormat, int sampleRate, Func<float> echoReference) { _mixFormat = mixFormat; _sampleRate = sampleRate; _echoReference = echoReference; _monitor = CreatePath(source); Samples = _monitor.Samples; }
        private OutputPath CreatePath(WaveFormat source)
        {
            var buffer = new BufferedWaveProvider(source) { DiscardOnBufferOverflow = true, BufferDuration = TimeSpan.FromSeconds(1) };
            var statistics = new PathStatistics(buffer);
            ISampleProvider provider = new MonitoredSampleProvider(buffer.ToSampleProvider(), statistics);
            if (provider.WaveFormat.SampleRate != _mixFormat.SampleRate) provider = new WdlResamplingSampleProvider(provider, _mixFormat.SampleRate);
            if (provider.WaveFormat.Channels == 1) provider = new MonoToStereoSampleProvider(provider);
            if (provider.WaveFormat.Channels > 2)
            {
                var mux = new MultiplexingSampleProvider(new[] { provider }, 2);
                mux.ConnectInputToOutput(0, 0); mux.ConnectInputToOutput(1, 1); provider = mux;
            }
            var dsp = new DspSampleProvider(provider, _sampleRate, _echoReference);
            return new OutputPath(buffer, dsp, new VolumeSampleProvider(dsp), statistics);
        }
        public ISampleProvider AddOutput(string bus)
        {
            var path = CreatePath(_monitor.Buffer.WaveFormat);
            path.Volume.Volume = EffectiveGain();
            path.Dsp.Set(_dspValues.Compressor, _dspValues.Gate, _dspValues.Denoiser, _dspValues.Reverb, _dspValues.Fx, _dspValues.Delay, _dspValues.Pan, _dspValues.VoiceEnabled, _dspValues.VoicePreset, _dspValues.VoiceDepth, _dspValues.VoiceMix, _dspValues.VoiceRate, _dspValues.VoiceTone, _dspValues.VoicePitch, _dspValues.VoiceFormant, _dspValues.Vst3Path);
            path.Dsp.SetEchoCancellation(_echoCancellation);
            _paths[bus] = path; return path.Samples;
        }
        public ISampleProvider GetOutput(string bus) => _paths.TryGetValue(bus, out var path) ? path.Samples : Samples;
        public void RemoveOutput(string bus) => _paths.TryRemove(bus, out _);
        public void Write(byte[] data, int count)
        {
            var now = Stopwatch.GetTimestamp();
            if (Interlocked.Increment(ref _writeCount) == 1)
                Interlocked.CompareExchange(ref _firstWriteTimestamp, now, 0);
            var previous = Interlocked.Exchange(ref _lastWriteTimestamp, now);
            if (previous != 0)
            {
                var gap = (long)Math.Round((now - previous) * 1_000_000d / Stopwatch.Frequency);
                UpdateMaximum(ref _maximumWriteGapMicroseconds, gap);
            }
            WriteToPath(_monitor, data, count, now);
            foreach (var path in _paths.Values) WriteToPath(path, data, count, now);
        }
        private static void WriteToPath(OutputPath path, byte[] data, int count, long timestamp)
        {
            path.Statistics.BeforeWrite(count, timestamp);
            path.Buffer.AddSamples(data, 0, count);
            path.Statistics.AfterWrite();
        }
        public IEnumerable<AudioQueueDiagnostic> GetDiagnostics(string channelId)
        {
            var captureGap = Volatile.Read(ref _maximumWriteGapMicroseconds) / 1000d;
            var writes = Interlocked.Read(ref _writeCount);
            var first = Volatile.Read(ref _firstWriteTimestamp);
            var last = Volatile.Read(ref _lastWriteTimestamp);
            var averageCapturePeriod = writes > 1 && last > first
                ? (last - first) * 1000d / Stopwatch.Frequency / (writes - 1)
                : 0;
            foreach (var pair in _paths)
            {
                var snapshot = pair.Value.Statistics.Snapshot();
                yield return new AudioQueueDiagnostic(channelId, pair.Key, snapshot.CurrentMilliseconds, snapshot.MaximumMilliseconds, snapshot.Underflows, snapshot.DroppedFrames, snapshot.ClockFramesRemoved, snapshot.ClockFramesInserted, captureGap, averageCapturePeriod, writes);
            }
        }
        public void ResetDiagnostics()
        {
            Interlocked.Exchange(ref _maximumWriteGapMicroseconds, 0);
            Interlocked.Exchange(ref _lastWriteTimestamp, 0);
            Interlocked.Exchange(ref _firstWriteTimestamp, 0);
            Interlocked.Exchange(ref _writeCount, 0);
            foreach (var path in _paths.Values) path.Statistics.Reset();
        }
        public void SetGain(float db)
        {
            _gain = db; ApplyVolume();
        }
        public void SetMuted(bool muted)
        {
            _muted = muted; ApplyVolume();
        }
        public void SetSolo(bool solo) => _solo = solo;
        public void SetSoloMode(bool active)
        {
            _soloMode = active;
            ApplyVolume();
        }
        public void SetDuckerDb(float db) { _duckerDb = Math.Clamp(db, -60, 0); ApplyVolume(); }
        private float EffectiveGain() => (_muted || (_soloMode && !_solo)) ? 0 : (float)Math.Pow(10, (_gain + _duckerDb) / 20d);
        private void ApplyVolume() { var gain = EffectiveGain(); _monitor.Volume.Volume = gain; foreach (var path in _paths.Values) path.Volume.Volume = gain; }
        public void SetDsp(float compressor, float gate, float denoiser, float reverb, float fx, float delay, float pan, bool voiceEnabled = false, string voicePreset = "Naturalny", float voiceDepth = 0, float voiceMix = 60, float voiceRate = 100, float voiceTone = 50, float voicePitch = 0, float voiceFormant = 0, string? vst3Path = null)
        {
            _dspValues = (compressor, gate, denoiser, reverb, fx, delay, pan, voiceEnabled, voicePreset, voiceDepth, voiceMix, voiceRate, voiceTone, voicePitch, voiceFormant, vst3Path);
            _monitor.Dsp.Set(compressor, gate, denoiser, reverb, fx, delay, pan, voiceEnabled, voicePreset, voiceDepth, voiceMix, voiceRate, voiceTone, voicePitch, voiceFormant, vst3Path);
            foreach (var path in _paths.Values) path.Dsp.Set(compressor, gate, denoiser, reverb, fx, delay, pan, voiceEnabled, voicePreset, voiceDepth, voiceMix, voiceRate, voiceTone, voicePitch, voiceFormant, vst3Path);
        }
        public void SetPan(float pan)
        {
            _dspValues.Pan = pan;
            _monitor.Dsp.Set(_dspValues.Compressor, _dspValues.Gate, _dspValues.Denoiser, _dspValues.Reverb, _dspValues.Fx, _dspValues.Delay, pan, _dspValues.VoiceEnabled, _dspValues.VoicePreset, _dspValues.VoiceDepth, _dspValues.VoiceMix, _dspValues.VoiceRate, _dspValues.VoiceTone, _dspValues.VoicePitch, _dspValues.VoiceFormant, _dspValues.Vst3Path);
            foreach (var path in _paths.Values) path.Dsp.Set(_dspValues.Compressor, _dspValues.Gate, _dspValues.Denoiser, _dspValues.Reverb, _dspValues.Fx, _dspValues.Delay, pan, _dspValues.VoiceEnabled, _dspValues.VoicePreset, _dspValues.VoiceDepth, _dspValues.VoiceMix, _dspValues.VoiceRate, _dspValues.VoiceTone, _dspValues.VoicePitch, _dspValues.VoiceFormant, _dspValues.Vst3Path);
        }
        public void SetEq(float bass, float mid, float treble)
        {
            _eqBass = bass; _eqMid = mid; _eqTreble = treble;
            _monitor.Dsp.SetEq(bass, mid, treble);
            foreach (var path in _paths.Values) path.Dsp.SetEq(bass, mid, treble);
        }
        public void SetEqAdvanced(float bass, float mid, float treble, float bassFrequency, float midFrequency, float trebleFrequency, float q)
        { _monitor.Dsp.SetEqAdvanced(bass, mid, treble, bassFrequency, midFrequency, trebleFrequency, q); foreach (var path in _paths.Values) path.Dsp.SetEqAdvanced(bass, mid, treble, bassFrequency, midFrequency, trebleFrequency, q); }
        public void SetMono(bool mono) { _mono = mono; _monitor.Dsp.SetMono(mono); foreach (var path in _paths.Values) path.Dsp.SetMono(mono); }
        public void SetStereoWidth(float width) { _stereoWidth = width; _monitor.Dsp.SetStereoWidth(width); foreach (var path in _paths.Values) path.Dsp.SetStereoWidth(width); }
        public void SetSwapChannels(bool swap) { _swapChannels = swap; _monitor.Dsp.SetSwapChannels(swap); foreach (var path in _paths.Values) path.Dsp.SetSwapChannels(swap); }
        public void SetNotches(bool notch50, bool notch60) { _notch50 = notch50; _notch60 = notch60; _monitor.Dsp.SetNotches(notch50, notch60); foreach (var path in _paths.Values) path.Dsp.SetNotches(notch50, notch60); }
        public void SetEchoCancellation(bool enabled) { _echoCancellation = enabled; _monitor.Dsp.SetEchoCancellation(enabled); foreach (var path in _paths.Values) path.Dsp.SetEchoCancellation(enabled); }
        public void Dispose() => _paths.Clear();
        private sealed record OutputPath(BufferedWaveProvider Buffer, DspSampleProvider Dsp, VolumeSampleProvider Volume, PathStatistics Statistics)
        { public ISampleProvider Samples => Volume; }

        private sealed class MonitoredSampleProvider : ISampleProvider
        {
            private readonly ISampleProvider _source;
            private readonly PathStatistics _statistics;
            public WaveFormat WaveFormat => _source.WaveFormat;
            public MonitoredSampleProvider(ISampleProvider source, PathStatistics statistics) { _source = source; _statistics = statistics; }
            public int Read(float[] buffer, int offset, int count)
            {
                _statistics.BeforeRead(count);
                return _source.Read(buffer, offset, count);
            }
        }

        /// <summary>
        /// Physical and virtual audio devices use independent clocks. A difference of only
        /// 100 ppm accumulates about one second of latency in three hours. This provider
        /// keeps the queue near 32 ms by resampling an occasional block by one frame.
        /// The correction is spread over the whole block, so it is inaudible and avoids
        /// the periodic 80 ms queue flush previously needed to prevent growing latency.
        /// </summary>
        private sealed class AdaptiveClockSampleProvider : ISampleProvider
        {
            private const double TargetQueueMilliseconds = 32;
            private const double MinimumQueueForStretchMilliseconds = 10;
            private const double PpmPerMillisecond = 30;
            private const double MaximumSpeedUpPpm = 3000;
            private const double MaximumSlowDownPpm = 1500;
            private readonly ISampleProvider _source;
            private readonly BufferedWaveProvider _buffer;
            private readonly PathStatistics _statistics;
            private float[] _scratch = Array.Empty<float>();
            private double _correctionPhase;
            public WaveFormat WaveFormat => _source.WaveFormat;

            public AdaptiveClockSampleProvider(ISampleProvider source, BufferedWaveProvider buffer, PathStatistics statistics)
            {
                _source = source;
                _buffer = buffer;
                _statistics = statistics;
            }

            public int Read(float[] output, int offset, int count)
            {
                var channels = Math.Max(1, WaveFormat.Channels);
                var outputFrames = count / channels;
                if (outputFrames < 2) return _source.Read(output, offset, count);

                var queueMilliseconds = _buffer.BufferedBytes * 1000d / Math.Max(1, _buffer.WaveFormat.AverageBytesPerSecond);
                var error = queueMilliseconds - TargetQueueMilliseconds;
                var ppm = Math.Clamp(error * PpmPerMillisecond, -MaximumSlowDownPpm, MaximumSpeedUpPpm);
                if (queueMilliseconds < MinimumQueueForStretchMilliseconds && ppm < 0) ppm = 0;
                _correctionPhase += ppm * outputFrames / 1_000_000d;

                var correctionFrames = 0;
                if (_correctionPhase >= 1)
                {
                    correctionFrames = 1;
                    _correctionPhase -= 1;
                }
                else if (_correctionPhase <= -1 && outputFrames > 2)
                {
                    correctionFrames = -1;
                    _correctionPhase += 1;
                }

                if (correctionFrames == 0) return _source.Read(output, offset, count);

                var inputFrames = outputFrames + correctionFrames;
                var inputSamples = inputFrames * channels;
                if (_scratch.Length < inputSamples) _scratch = new float[inputSamples];
                var read = _source.Read(_scratch, 0, inputSamples);
                if (read < inputSamples) Array.Clear(_scratch, Math.Max(0, read), inputSamples - Math.Max(0, read));

                var scale = (inputFrames - 1d) / (outputFrames - 1d);
                for (var frame = 0; frame < outputFrames; frame++)
                {
                    var sourcePosition = frame * scale;
                    var firstFrame = Math.Min(inputFrames - 1, (int)sourcePosition);
                    var secondFrame = Math.Min(inputFrames - 1, firstFrame + 1);
                    var fraction = (float)(sourcePosition - firstFrame);
                    for (var channel = 0; channel < channels; channel++)
                    {
                        var first = _scratch[firstFrame * channels + channel];
                        var second = _scratch[secondFrame * channels + channel];
                        output[offset + frame * channels + channel] = first + (second - first) * fraction;
                    }
                }
                _statistics.RecordClockCorrection(correctionFrames);
                return count;
            }
        }

        private sealed class PathStatistics
        {
            private const int MaximumRealtimeQueueMilliseconds = 80;
            private readonly BufferedWaveProvider _buffer;
            private readonly int _bytesPerSample;
            private long _maximumQueueMicroseconds, _droppedBytes, _underflows, _lastWriteTimestamp, _expectedWriteIntervalMicroseconds, _writes, _clockFramesRemoved, _clockFramesInserted;
            private int _starvationActive;
            public PathStatistics(BufferedWaveProvider buffer)
            {
                _buffer = buffer;
                _bytesPerSample = Math.Max(1, buffer.WaveFormat.BlockAlign / Math.Max(1, buffer.WaveFormat.Channels));
            }
            public void BeforeWrite(int count, long timestamp)
            {
                var maximumRealtimeBytes = (long)_buffer.WaveFormat.AverageBytesPerSecond * MaximumRealtimeQueueMilliseconds / 1000;
                var staleBytes = _buffer.BufferedBytes;
                if (staleBytes > maximumRealtimeBytes)
                {
                    Interlocked.Add(ref _droppedBytes, staleBytes);
                    _buffer.ClearBuffer();
                }
                var free = Math.Max(0, _buffer.BufferLength - _buffer.BufferedBytes);
                if (count > free) Interlocked.Add(ref _droppedBytes, count - free);
                var previous = Interlocked.Exchange(ref _lastWriteTimestamp, timestamp);
                if (previous != 0 && timestamp > previous)
                {
                    var interval = (long)Math.Round((timestamp - previous) * 1_000_000d / Stopwatch.Frequency);
                    var expected = Volatile.Read(ref _expectedWriteIntervalMicroseconds);
                    var smoothed = expected == 0 ? interval : (long)Math.Round(expected * .9d + interval * .1d);
                    Volatile.Write(ref _expectedWriteIntervalMicroseconds, Math.Max(1, smoothed));
                }
                Interlocked.Exchange(ref _starvationActive, 0);
                Interlocked.Increment(ref _writes);
            }
            public void AfterWrite()
            {
                var microseconds = BytesToMicroseconds(_buffer.BufferedBytes);
                UpdateMaximum(ref _maximumQueueMicroseconds, microseconds);
            }
            public void RecordClockCorrection(int frames)
            {
                if (frames > 0) Interlocked.Add(ref _clockFramesRemoved, frames);
                else if (frames < 0) Interlocked.Add(ref _clockFramesInserted, -frames);
            }
            public void BeforeRead(int requestedSamples)
            {
                var lastWrite = Volatile.Read(ref _lastWriteTimestamp);
                if (lastWrite == 0) return;
                var neededBytes = (long)requestedSamples * _bytesPerSample;
                if (_buffer.BufferedBytes >= neededBytes) return;
                var elapsedMicroseconds = (Stopwatch.GetTimestamp() - lastWrite) * 1_000_000d / Stopwatch.Frequency;
                var expected = Volatile.Read(ref _expectedWriteIntervalMicroseconds);
                var stalledAfter = Math.Max(30_000d, expected > 0 ? expected * 2.5d : 30_000d);
                if (elapsedMicroseconds >= stalledAfter && Interlocked.Exchange(ref _starvationActive, 1) == 0)
                    Interlocked.Increment(ref _underflows);
            }
            public QueueStatisticsSnapshot Snapshot()
            {
                var current = BytesToMicroseconds(_buffer.BufferedBytes) / 1000d;
                var maximum = Volatile.Read(ref _maximumQueueMicroseconds) / 1000d;
                var droppedFrames = Interlocked.Read(ref _droppedBytes) / Math.Max(1, _buffer.WaveFormat.BlockAlign);
                return new QueueStatisticsSnapshot(current, maximum, Interlocked.Read(ref _underflows), droppedFrames, Interlocked.Read(ref _clockFramesRemoved), Interlocked.Read(ref _clockFramesInserted), Interlocked.Read(ref _writes));
            }
            public void Reset()
            {
                Interlocked.Exchange(ref _maximumQueueMicroseconds, BytesToMicroseconds(_buffer.BufferedBytes));
                Interlocked.Exchange(ref _droppedBytes, 0);
                Interlocked.Exchange(ref _underflows, 0);
                Interlocked.Exchange(ref _writes, 0);
                Interlocked.Exchange(ref _lastWriteTimestamp, 0);
                Interlocked.Exchange(ref _expectedWriteIntervalMicroseconds, 0);
                Interlocked.Exchange(ref _starvationActive, 0);
                Interlocked.Exchange(ref _clockFramesRemoved, 0);
                Interlocked.Exchange(ref _clockFramesInserted, 0);
            }
            private long BytesToMicroseconds(long bytes) => (long)Math.Round(bytes * 1_000_000d / Math.Max(1, _buffer.WaveFormat.AverageBytesPerSecond));
        }
        private readonly record struct QueueStatisticsSnapshot(double CurrentMilliseconds, double MaximumMilliseconds, long Underflows, long DroppedFrames, long ClockFramesRemoved, long ClockFramesInserted, long Writes);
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

    private sealed class DspSampleProvider : ISampleProvider
    {
        private readonly ISampleProvider _source;
        private readonly int _sampleRate;
        private float _compressor, _gate, _denoiser, _reverb, _fx, _delay, _pan, _envelope, _eqBass, _eqMid, _eqTreble, _peak, _noiseFloor = 0.008f;
        private readonly Biquad _eqLow = new(), _eqMiddle = new(), _eqHigh = new();
        private int _feedbackHold;
        private bool _mono;
        private float _stereoWidth = 100;
        private bool _swapChannels;
        private bool _notch50, _notch60;
        private readonly Func<float> _echoReference;
        private bool _echoCancellation;
        private readonly Biquad _notch = new();
        public float Peak => Volatile.Read(ref _peak);
        private bool _voiceEnabled; private string _voicePreset = "Naturalny"; private float _voiceDepth, _voiceMix = 60, _voiceRate = 100, _voiceTone = 50, _voicePitch, _voiceFormant, _voicePhase, _voiceFilter; private Vst3EffectProcessor? _vst3;
        private float _voicePrevious;
        private readonly float[] _reverbLine = new float[11520];
        private readonly float[] _delayLine = new float[36480];
        private int _reverbIndex, _delayIndex;
        public WaveFormat WaveFormat => _source.WaveFormat;
        public DspSampleProvider(ISampleProvider source, int sampleRate, Func<float> echoReference) { _source = source; _sampleRate = sampleRate; _echoReference = echoReference; }
        public void Set(float compressor, float gate, float denoiser, float reverb, float fx, float delay, float pan, bool voiceEnabled = false, string voicePreset = "Naturalny", float voiceDepth = 0, float voiceMix = 60, float voiceRate = 100, float voiceTone = 50, float voicePitch = 0, float voiceFormant = 0, string? vst3Path = null)
        {
            _compressor = compressor; _gate = gate; _denoiser = denoiser; _reverb = reverb; _fx = fx; _delay = delay; _pan = pan;
            _voiceEnabled = voiceEnabled; _voicePreset = voicePreset; _voiceDepth = voiceDepth; _voiceMix = Math.Clamp(voiceMix, 0, 100); _voiceRate = Math.Clamp(voiceRate, 20, 300); _voiceTone = Math.Clamp(voiceTone, 0, 100); _voicePitch = Math.Clamp(voicePitch, -12, 12); _voiceFormant = Math.Clamp(voiceFormant, -12, 12);
            if (!string.Equals(_vst3?.Path, vst3Path, StringComparison.OrdinalIgnoreCase)) { _vst3?.Dispose(); _vst3 = null; if (!string.IsNullOrWhiteSpace(vst3Path) && File.Exists(vst3Path)) { try { _vst3 = new Vst3EffectProcessor(vst3Path); } catch { _vst3 = null; } } }
        }
        public void SetEq(float bass, float mid, float treble)
        {
            _eqBass = Math.Clamp(bass, -12, 12); _eqMid = Math.Clamp(mid, -12, 12); _eqTreble = Math.Clamp(treble, -12, 12);
            _eqLow.Configure(_sampleRate, 120, .8f, _eqBass); _eqMiddle.Configure(_sampleRate, 1000, .9f, _eqMid); _eqHigh.Configure(_sampleRate, 8000, .8f, _eqTreble);
        }
        public void SetEqAdvanced(float bass, float mid, float treble, float bassFrequency, float midFrequency, float trebleFrequency, float q)
        {
            _eqBass = Math.Clamp(bass, -12, 12); _eqMid = Math.Clamp(mid, -12, 12); _eqTreble = Math.Clamp(treble, -12, 12);
            _eqLow.Configure(_sampleRate, Math.Clamp(bassFrequency, 20, 500), q, _eqBass); _eqMiddle.Configure(_sampleRate, Math.Clamp(midFrequency, 100, 8000), q, _eqMid); _eqHigh.Configure(_sampleRate, Math.Clamp(trebleFrequency, 1000, 18000), q, _eqTreble);
        }
        public void SetMono(bool mono) => _mono = mono;
        public void SetStereoWidth(float width) => _stereoWidth = Math.Clamp(width, 0, 200);
        public void SetSwapChannels(bool swap) => _swapChannels = swap;
        public void SetNotches(bool notch50, bool notch60) { _notch50 = notch50; _notch60 = notch60; _notch.ConfigureNotch(_sampleRate, notch60 ? 60 : 50); }
        public void SetEchoCancellation(bool enabled) => _echoCancellation = enabled;
        public int Read(float[] buffer, int offset, int count)
        {
            var read = _source.Read(buffer, offset, count);
            var threshold = 0.60f;
            var ratio = 1 + _compressor / 10f;
            var gateThreshold = _gate / 100f * 0.12f;
            var denoiseThreshold = _denoiser / 100f * 0.04f;
            var reverbMix = _reverb / 100f * 0.45f;
            var fxDrive = 1 + _fx / 100f * 4f;
            var delayMix = _delay / 100f * 0.45f;
            var left = _pan > 0 ? 1 - _pan : 1;
            var right = _pan < 0 ? 1 + _pan : 1;
            for (var i = offset; i < offset + read; i++)
            {
                var sample = buffer[i]; var absolute = MathF.Abs(sample);
                if (_echoCancellation)
                {
                    var reference = _echoReference();
                    if (reference > .08f)
                    {
                        var suppression = Math.Clamp(1f - (reference - .08f) * 2.8f, .12f, 1f);
                        sample *= suppression;
                    }
                }
                _envelope = MathF.Max(absolute, _envelope * 0.997f);
                if (_denoiser > 0)
                {
                    if (absolute < 0.12f) _noiseFloor = _noiseFloor * 0.995f + absolute * 0.005f;
                    var adaptiveThreshold = MathF.Max(denoiseThreshold, _noiseFloor * (1.8f + _denoiser / 100f * 2.2f));
                    if (absolute < adaptiveThreshold) sample *= 0.08f;
                }
                if (_envelope < gateThreshold) sample = 0;
                else if (absolute > threshold) sample = MathF.CopySign(threshold + (absolute - threshold) / ratio, sample);
                if (_fx > 0) sample = MathF.Tanh(sample * fxDrive) / MathF.Tanh(fxDrive);
                if (_voiceEnabled && _voicePreset != "Naturalny") sample = ApplyVoice(sample);
                var reverb = _reverbLine[_reverbIndex];
                _reverbLine[_reverbIndex] = sample + reverb * 0.52f;
                _reverbIndex = (_reverbIndex + 1) % _reverbLine.Length;
                var delayed = _delayLine[_delayIndex];
                _delayLine[_delayIndex] = sample + delayed * 0.35f;
                _delayIndex = (_delayIndex + 1) % _delayLine.Length;
                sample += reverb * reverbMix + delayed * delayMix;
                if (absolute > 0.92f) _feedbackHold = Math.Min(_feedbackHold + 1, 4800); else _feedbackHold = Math.Max(0, _feedbackHold - 2);
                if (_feedbackHold > 1200) sample *= 0.22f;
                var channel = ((i - offset) & 1);
                sample = _eqLow.Process(sample, channel); sample = _eqMiddle.Process(sample, channel); sample = _eqHigh.Process(sample, channel);
                if (_notch50 || _notch60) sample = _notch.Process(sample, channel);
                buffer[i] = sample * (((i - offset) & 1) == 0 ? left : right);
            }
            _vst3?.Process(buffer, offset, read);
            if (_mono)
            {
                for (var i = offset; i + 1 < offset + read; i += 2)
                {
                    var mono = (buffer[i] + buffer[i + 1]) * 0.5f; buffer[i] = mono; buffer[i + 1] = mono;
                }
            }
            else if (_stereoWidth != 100)
            {
                for (var i = offset; i + 1 < offset + read; i += 2)
                {
                    var mid = (buffer[i] + buffer[i + 1]) * .5f;
                    var side = (buffer[i] - buffer[i + 1]) * .5f * (_stereoWidth / 100f);
                    buffer[i] = mid + side; buffer[i + 1] = mid - side;
                }
            }
            if (_swapChannels)
            {
                for (var i = offset; i + 1 < offset + read; i += 2) (buffer[i], buffer[i + 1]) = (buffer[i + 1], buffer[i]);
            }
            var peak = 0f;
            for (var i = offset; i < offset + read; i++) peak = Math.Max(peak, Math.Abs(buffer[i]));
            Volatile.Write(ref _peak, peak);
            return read;
        }
        private sealed class Biquad
        {
            private float _b0 = 1, _b1, _b2, _a1, _a2;
            private readonly float[] _x1 = new float[2], _x2 = new float[2], _y1 = new float[2], _y2 = new float[2];
            public void Configure(int sampleRate, float frequency, float q, float gainDb)
            {
                var a = MathF.Pow(10, gainDb / 40f); var w = 2 * MathF.PI * frequency / sampleRate; var alpha = MathF.Sin(w) / (2 * q); var c = MathF.Cos(w);
                var b0 = 1 + alpha * a; var b1 = -2 * c; var b2 = 1 - alpha * a; var a0 = 1 + alpha / a; var a1 = -2 * c; var a2 = 1 - alpha / a;
                _b0 = b0 / a0; _b1 = b1 / a0; _b2 = b2 / a0; _a1 = a1 / a0; _a2 = a2 / a0;
            }
            public void ConfigureNotch(int sampleRate, float frequency)
            {
                var w = 2 * MathF.PI * frequency / sampleRate; var c = MathF.Cos(w); var alpha = MathF.Sin(w) / (2 * 12f); var a0 = 1 + alpha;
                _b0 = 1 / a0; _b1 = -2 * c / a0; _b2 = 1 / a0; _a1 = -2 * c / a0; _a2 = (1 - alpha) / a0;
            }
            public float Process(float input, int channel)
            {
                var output = _b0 * input + _b1 * _x1[channel] + _b2 * _x2[channel] - _a1 * _y1[channel] - _a2 * _y2[channel];
                _x2[channel] = _x1[channel]; _x1[channel] = input; _y2[channel] = _y1[channel]; _y1[channel] = output; return output;
            }
        }
        private float ApplyVoice(float dry)
        {
            var frequency = _voicePreset switch { "Robot" => 95f, "Radio" => 145f, "Demon" => 55f, "Alien" => 310f, _ => 120f };
            frequency *= MathF.Pow(2f, _voicePitch / 12f) * (1f + _voiceDepth / 200f) * (_voiceRate / 100f);
            _voicePhase += 2f * MathF.PI * frequency / _sampleRate; if (_voicePhase > MathF.PI * 2) _voicePhase -= MathF.PI * 2;
            var carrier = MathF.Sin(_voicePhase);
            var processed = _voicePreset switch
            {
                "Robot" => dry * carrier,
                "Radio" => (dry - _voicePrevious * (0.90f + _voiceTone / 1000f)) * (1.5f + _voiceTone / 100f),
                "Demon" => MathF.Tanh(dry * (1.5f + _voiceTone / 12f + _voiceDepth / 18f)) * 0.8f,
                "Alien" => MathF.Tanh(dry * (1.5f + _voiceTone / 40f)) * (0.55f + carrier * 0.45f),
                _ => dry
            };
            var formant = _voiceFormant / 12f;
            var filtered = _voiceFilter + (dry - _voiceFilter) * (0.08f + MathF.Abs(formant) * 0.08f);
            _voiceFilter = filtered;
            if (formant < 0) processed = processed * 0.7f + filtered * 0.3f; else if (formant > 0) processed += (dry - filtered) * formant * 0.8f;
            _voicePrevious = dry;
            var mix = _voiceMix / 100f; return dry * (1f - mix) + processed * mix;
        }
    }

    private sealed class OutputBus : IDisposable
    {
        private readonly string _bus;
        private readonly MixingSampleProvider _mixer;
        private readonly IWavePlayer? _output;
        private CancellationTokenSource? _pumpStop;
        private Task? _pump;
        private readonly string _deviceId;
        private readonly HashSet<ChannelFeed> _inputs = [];
        public OutputSignal Signal { get; }
        public string DeviceId => _deviceId;
        public OutputBus(string bus, WaveFormat mixFormat, int sampleRate, float gain, int delayMs, int bufferSize, Action<string, string>? faulted = null)
        {
            _bus = bus; _deviceId = "network:" + bus; _mixer = new MixingSampleProvider(mixFormat) { ReadFully = true };
            Signal = new OutputSignal(_mixer); Signal.SetGain(gain); Signal.SetDelayMilliseconds(delayMs, sampleRate);
            _pumpStop = new CancellationTokenSource();
            _pump = Task.Factory.StartNew(() =>
            {
                var frames = Math.Max(128, bufferSize);
                var buffer = new float[frames * 2];
                using var clock = new AudioPacer(sampleRate);
                try
                {
                    while (!_pumpStop.IsCancellationRequested)
                    {
                        Signal.Read(buffer, 0, buffer.Length);
                        clock.WaitAfterFrames(frames, _pumpStop.Token);
                    }
                }
                catch (Exception ex) { if (!_pumpStop.IsCancellationRequested) faulted?.Invoke(_bus, ex.Message); }
            }, CancellationToken.None, TaskCreationOptions.LongRunning, TaskScheduler.Default);
        }
        public OutputBus(string bus, MMDevice device, WaveFormat mixFormat, int sampleRate, float gain, int delayMs, int bufferSize, bool exclusive, Action<string, string>? faulted = null)
        {
            _bus = bus;
            _deviceId = device.ID;
            _mixer = new MixingSampleProvider(mixFormat) { ReadFully = true };
            Signal = new OutputSignal(_mixer); Signal.SetGain(gain);
            Signal.SetDelayMilliseconds(delayMs, sampleRate);
            var requestedExclusive = exclusive;
            var actualExclusive = ShouldUseWasapiExclusive(requestedExclusive, device.FriendlyName, device.DeviceFriendlyName);
            var eventSync = UseWasapiEventSync(actualExclusive, device.FriendlyName, device.DeviceFriendlyName);
            var latencyMs = WasapiLatencyMilliseconds(bufferSize, sampleRate, actualExclusive, eventSync);
            WasapiOut? wasapi = null;
            WasapiOut OpenWasapi(AudioClientShareMode mode, bool useEventSync, int bufferMilliseconds, int attempts)
            {
                Exception? lastError = null;
                for (var attempt = 1; attempt <= attempts; attempt++)
                {
                    WasapiOut? candidate = null;
                    try
                    {
                        candidate = new WasapiOut(device, mode, useEventSync, bufferMilliseconds);
                        candidate.Init(Signal);
                        if (attempt > 1) DiagnosticLog.Add($"Wyjście {bus}: urządzenie otwarte przy próbie {attempt}/{attempts}.");
                        return candidate;
                    }
                    catch (Exception ex)
                    {
                        candidate?.Dispose(); lastError = ex;
                        if (attempt < attempts) Thread.Sleep(120);
                    }
                }
                throw lastError ?? new InvalidOperationException("Nie można otworzyć urządzenia audio.");
            }
            try
            {
                wasapi = OpenWasapi(actualExclusive ? AudioClientShareMode.Exclusive : AudioClientShareMode.Shared, eventSync, latencyMs, actualExclusive ? 1 : 3);
            }
            catch (Exception exclusiveError) when (actualExclusive)
            {
                wasapi?.Dispose();
                actualExclusive = false; eventSync = false;
                latencyMs = WasapiLatencyMilliseconds(bufferSize, sampleRate, false, false);
                DiagnosticLog.Add($"Wyjście {bus}: Exclusive niedostępny ({exclusiveError.Message}). Automatyczne przejście na WASAPI Shared.");
                try
                {
                    wasapi = OpenWasapi(AudioClientShareMode.Shared, false, latencyMs, 3);
                }
                catch { wasapi?.Dispose(); throw; }
            }
            catch { wasapi?.Dispose(); throw; }
            _output = wasapi;
            if (requestedExclusive && !actualExclusive)
                DiagnosticLog.Add($"Wyjście {bus}: wirtualny kabel działa w WASAPI Shared dla zgodności; Exclusive pozostaje aktywny dla urządzeń fizycznych.");
            DiagnosticLog.Add($"Wyjście {bus}: WASAPI {(actualExclusive ? "Exclusive" : "Shared")}, {(eventSync ? "zdarzenia" : "odczyt zajętości bufora")}, docelowy bufor {latencyMs} ms, format {wasapi.OutputWaveFormat}");
            _output.PlaybackStopped += (_, args) =>
            {
                if (args.Exception is not null) faulted?.Invoke(_bus, args.Exception.Message);
            };
            _output.Play();
        }
        public OutputBus(string bus, string asioDriver, WaveFormat mixFormat, int sampleRate, float gain, int delayMs, int bufferSize, Action<string, string>? faulted = null)
        {
            _bus = bus;
            _deviceId = "asio:" + asioDriver;
            _mixer = new MixingSampleProvider(mixFormat) { ReadFully = true };
            Signal = new OutputSignal(_mixer); Signal.SetGain(gain);
            Signal.SetDelayMilliseconds(delayMs, sampleRate);
            var asio = new AsioOut(asioDriver);
            _output = asio;
            _output.Init(Signal);
            _output.PlaybackStopped += (_, args) => { if (args.Exception is not null) faulted?.Invoke(_bus, args.Exception.Message); };
            _output.Play();
        }
        public OutputBus(string bus, int ksDeviceIndex, WaveFormat mixFormat, int sampleRate, float gain, int delayMs, int bufferSize, Action<string, string>? faulted = null)
        {
            _bus = bus;
            _deviceId = "ks:" + ksDeviceIndex;
            _mixer = new MixingSampleProvider(mixFormat) { ReadFully = true };
            Signal = new OutputSignal(_mixer); Signal.SetGain(gain);
            Signal.SetDelayMilliseconds(delayMs, sampleRate);
            _output = KernelStreamingAudio.OpenOutput(ksDeviceIndex, mixFormat, bufferSize, Signal);
            _output.Init(Signal);
            _output.PlaybackStopped += (_, args) => { if (args.Exception is not null) faulted?.Invoke(_bus, args.Exception.Message); };
            _output.Play();
        }
        public void Add(ChannelFeed feed)
        {
            if (_inputs.Add(feed)) _mixer.AddMixerInput(feed.AddOutput(_bus));
        }
        public void Remove(ChannelFeed feed)
        {
            if (_inputs.Remove(feed))
            {
                _mixer.RemoveMixerInput(feed.GetOutput(_bus));
                feed.RemoveOutput(_bus);
            }
        }
        public void Dispose()
        {
            foreach (var feed in _inputs.ToArray()) feed.RemoveOutput(_bus);
            _inputs.Clear(); _pumpStop?.Cancel(); try { _pump?.Wait(100); } catch { }
            if (_output is not null) { _output.Stop(); _output.Dispose(); }
        }
    }
}

public readonly record struct AudioQueueDiagnostic(string ChannelId, string Bus, double CurrentQueueMilliseconds, double MaximumQueueMilliseconds, long Underflows, long DroppedFrames, long ClockFramesRemoved, long ClockFramesInserted, double MaximumCaptureGapMilliseconds, double AverageCapturePeriodMilliseconds, long Writes);
public readonly record struct AudioOutputDiagnostic(string Bus, long Callbacks, double MaximumCallbackGapMilliseconds);
public readonly record struct OutputCycleMeasurement(double FirstCallbackMilliseconds, double MedianPeriodMilliseconds, double P95PeriodMilliseconds, double MaximumPeriodMilliseconds, int Samples);
