using System;
using System.Collections.Generic;
using System.IO;
using System.Diagnostics;
using System.Linq;
using System.Runtime.InteropServices;
using NAudio.CoreAudioApi;
using NAudio.CoreAudioApi.Interfaces;
using NAudio.Wave;

namespace PulseRoute;

public sealed record AudioEndpoint(string Id, string Name, DataFlow Flow)
{
    public override string ToString() => Name;
}
public sealed record VirtualInputSession(string InputName, string Application);

/// <summary>Thin WASAPI layer. Capture callbacks never touch WPF controls directly.</summary>
public sealed class AudioService : IDisposable
{
    public const int VirtualInputBufferMilliseconds = 10;
    public const int PhysicalInputBufferMilliseconds = 10;
    private readonly MMDeviceEnumerator _enumerator = new();

    public IReadOnlyList<AudioEndpoint> GetEndpoints(DataFlow flow)
    {
        var endpoints = new List<AudioEndpoint>();
        try
        {
            foreach (var device in _enumerator.EnumerateAudioEndPoints(flow, DeviceState.Active))
            {
                using (device) endpoints.Add(new AudioEndpoint(device.ID, device.FriendlyName, flow));
            }
        }
        catch (COMException) { /* No audio endpoint/service: the UI can still start. */ }
        if (flow == DataFlow.Render)
        {
            try
            {
                foreach (var driver in AsioOut.GetDriverNames())
                    endpoints.Add(new AudioEndpoint("asio:" + driver, "ASIO · " + driver, DataFlow.Render));
            }
            catch (Exception ex) { DiagnosticLog.Add("Nie udało się odczytać sterowników ASIO: " + ex.Message); }
            foreach (var ks in KernelStreamingAudio.GetDevices().Where(x => x.Output))
                endpoints.Add(new AudioEndpoint("ks:" + ks.Index, "WDM-KS · " + ks.Name, DataFlow.Render));
        }
        else
        {
            foreach (var ks in KernelStreamingAudio.GetDevices().Where(x => x.Input))
                endpoints.Add(new AudioEndpoint("ks:" + ks.Index, "WDM-KS · " + ks.Name, DataFlow.Capture));
            foreach (var asio in KernelStreamingAudio.GetDevices(3).Where(x => x.Input))
                endpoints.Add(new AudioEndpoint("asio-pa:" + asio.Index, "ASIO Input · " + asio.Name, DataFlow.Capture));
        }
        return endpoints;
    }

    public AudioCaptureSession StartCapture(AudioEndpoint endpoint, Action<float, float> meter, Action<byte[], int, WaveFormat>? samples = null)
    {
        if (endpoint.Id.StartsWith("ks:", StringComparison.OrdinalIgnoreCase) && int.TryParse(endpoint.Id[3..], out var ksIndex))
        {
            var ksFormat = WaveFormat.CreateIeeeFloatWaveFormat(48000, 2);
            var ksCapture = KernelStreamingAudio.OpenInput(ksIndex, ksFormat, 256);
            var ksSession = new AudioCaptureSession(ksCapture, meter, samples);
            ksSession.Start();
            return ksSession;
        }
        if (endpoint.Id.StartsWith("asio-pa:", StringComparison.OrdinalIgnoreCase) && int.TryParse(endpoint.Id[8..], out var asioIndex))
        {
            var asioFormat = WaveFormat.CreateIeeeFloatWaveFormat(48000, 2);
            var asioCapture = KernelStreamingAudio.OpenInput(asioIndex, asioFormat, 256);
            var asioSession = new AudioCaptureSession(asioCapture, meter, samples);
            asioSession.Start();
            return asioSession;
        }
        var device = _enumerator.GetDevice(endpoint.Id);
        IWaveIn capture = endpoint.Flow == DataFlow.Render
            ? new LowLatencyLoopbackCapture(device, VirtualInputBufferMilliseconds)
            : new LowLatencyWasapiCapture(device, PhysicalInputBufferMilliseconds);
        if (endpoint.Flow == DataFlow.Render)
            DiagnosticLog.Add($"Wirtualne wejście '{endpoint.Name}': przechwytywanie loopback zdarzeniowe z buforem {VirtualInputBufferMilliseconds} ms.");
        else
            DiagnosticLog.Add($"Wejście fizyczne '{endpoint.Name}': przechwytywanie zdarzeniowe z buforem {PhysicalInputBufferMilliseconds} ms.");
        var session = new AudioCaptureSession(capture, meter, samples);
        session.Start();
        return session;
    }

    public float? GetEndpointVolumeScalar(AudioEndpoint endpoint)
    {
        try
        {
            using var device = _enumerator.GetDevice(endpoint.Id);
            return device.AudioEndpointVolume.MasterVolumeLevelScalar;
        }
        catch { return null; }
    }

    public IReadOnlyList<VirtualInputSession> GetVirtualInputSessions()
    {
        var result = new List<VirtualInputSession>();
        foreach (var device in _enumerator.EnumerateAudioEndPoints(DataFlow.Render, DeviceState.Active))
        {
            try
            {
                var virtualInput = device.FriendlyName.Contains("Voicemeeter", StringComparison.OrdinalIgnoreCase)
                    || device.FriendlyName.Contains("VB-Audio", StringComparison.OrdinalIgnoreCase)
                    || device.FriendlyName.Contains("CABLE", StringComparison.OrdinalIgnoreCase);
                if (!virtualInput) continue;
                var sessions = device.AudioSessionManager.Sessions;
                for (var i = 0; i < sessions.Count; i++)
                {
                    using var session = sessions[i];
                    if (session.State != AudioSessionState.AudioSessionStateActive) continue;
                    var app = session.DisplayName;
                    if (string.IsNullOrWhiteSpace(app))
                    {
                        try { using var process = Process.GetProcessById((int)session.GetProcessID); app = process.ProcessName; }
                        catch { app = "Aplikacja systemowa"; }
                    }
                    result.Add(new VirtualInputSession(device.FriendlyName, app));
                }
            }
            catch { /* Disconnected endpoints are skipped until the next refresh. */ }
            finally { device.Dispose(); }
        }
        return result;
    }

    public IReadOnlyList<AudioEndpoint> GetVirtualInputEndpoints()
    {
        // Absence of VB-CABLE/Voicemeeter is a supported state, not a startup error.
        return GetEndpoints(DataFlow.Render)
            .Where(x => x.Name.Contains("Voicemeeter", StringComparison.OrdinalIgnoreCase)
                || x.Name.Contains("VB-Audio", StringComparison.OrdinalIgnoreCase)
                || x.Name.Contains("CABLE", StringComparison.OrdinalIgnoreCase))
            .ToList();
    }

    public void Dispose() => _enumerator.Dispose();
}

/// <summary>
/// NAudio's public WasapiLoopbackCapture constructor uses the 100 ms default
/// inherited from WasapiCapture. Virtual mixer inputs need a much shorter
/// event-driven capture period, while retaining WASAPI loopback and shared-mode conversion.
/// </summary>
internal sealed class LowLatencyLoopbackCapture : WasapiCapture
{
    public LowLatencyLoopbackCapture(MMDevice device, int bufferMilliseconds)
        : base(device, true, bufferMilliseconds)
    {
    }

    protected override AudioClientStreamFlags GetAudioClientStreamFlags() =>
        AudioClientStreamFlags.Loopback | base.GetAudioClientStreamFlags();
}

/// <summary>Event-driven physical capture with the same short cadence as virtual inputs.</summary>
internal sealed class LowLatencyWasapiCapture : WasapiCapture
{
    public LowLatencyWasapiCapture(MMDevice device, int bufferMilliseconds)
        : base(device, true, bufferMilliseconds)
    {
    }
}

public sealed class AudioCaptureSession : IDisposable
{
    private readonly IWaveIn _capture;
    private readonly Action<float, float> _meter;
    private readonly Action<byte[], int, WaveFormat>? _samples;
    private WaveFileWriter? _writer;
    private bool _disposed;

    internal AudioCaptureSession(IWaveIn capture, Action<float, float> meter, Action<byte[], int, WaveFormat>? samples = null)
    {
        _capture = capture;
        _meter = meter;
        _samples = samples;
        _capture.DataAvailable += OnData;
    }

    public bool IsRecording => _writer is not null;
    public WaveFormat WaveFormat => _capture.WaveFormat;
    public void Start() => _capture.StartRecording();

    public void StartRecording(string path)
    {
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        _writer?.Dispose();
        _writer = new WaveFileWriter(path, _capture.WaveFormat);
    }

    public void StopRecording() { _writer?.Dispose(); _writer = null; }

    private void OnData(object? sender, WaveInEventArgs e)
    {
        _writer?.Write(e.Buffer, 0, e.BytesRecorded);
        _samples?.Invoke(e.Buffer, e.BytesRecorded, _capture.WaveFormat);
        var (left, right) = PeakStereo(e.Buffer, e.BytesRecorded, _capture.WaveFormat);
        _meter(left, right);
    }

    private static (float Left, float Right) PeakStereo(byte[] buffer, int count, WaveFormat format)
    {
        float left = 0, right = 0;
        var channels = Math.Max(1, format.Channels);
        if (format.Encoding == WaveFormatEncoding.IeeeFloat && format.BitsPerSample == 32)
        {
            for (var offset = 0; offset + 3 < count; offset += 4)
            {
                var sample = Math.Abs(BitConverter.ToSingle(buffer, offset));
                if ((offset / 4) % channels == 0) left = Math.Max(left, sample); else right = Math.Max(right, sample);
            }
        }
        else if (format.BitsPerSample == 16)
        {
            for (var offset = 0; offset + 1 < count; offset += 2)
            {
                var sample = Math.Abs(BitConverter.ToInt16(buffer, offset) / 32768f);
                if ((offset / 2) % channels == 0) left = Math.Max(left, sample); else right = Math.Max(right, sample);
            }
        }
        return (Math.Min(left, 1), Math.Min(channels == 1 ? left : right, 1));
    }

    public void Dispose()
    {
        if (_disposed) return;
        _disposed = true;
        StopRecording();
        _capture.DataAvailable -= OnData;
        _capture.StopRecording();
        _capture.Dispose();
    }
}
