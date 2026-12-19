using System;
using System.IO;
using Vst3HostSharp;

namespace PulseRoute;

/// <summary>Small real-time VST3 effect bridge. The plugin is fed fixed 256-frame stereo blocks.</summary>
public sealed class Vst3EffectProcessor : IDisposable
{
    private readonly Vst3Plugin _plugin;
    private readonly float[] _left = new float[256];
    private readonly float[] _right = new float[256];
    private bool _ready;

    public string Path { get; }
    public Vst3EffectProcessor(string path)
    {
        Path = path;
        _plugin = new Vst3Plugin(path);
        _plugin.InitializePlugin(256, 48000, IntPtr.Zero);
        _ready = _plugin.AudioProcessor?.managedProcessData.Inputs?.Length > 0 && _plugin.AudioProcessor.managedProcessData.Outputs?.Length > 0;
    }

    public void Process(float[] buffer, int offset, int count)
    {
        if (!_ready || count < 2) return;
        var frames = count / 2;
        var pos = 0;
        while (pos + 256 <= frames)
        {
            var data = _plugin.AudioProcessor.managedProcessData;
            var input = data.Inputs[0]; var output = data.Outputs[0];
            if (input.ChannelBuffers32.Length < 2 || output.ChannelBuffers32.Length < 2) return;
            for (var i = 0; i < 256; i++) { _left[i] = buffer[offset + (pos + i) * 2]; _right[i] = buffer[offset + (pos + i) * 2 + 1]; input.ChannelBuffers32[0][i] = _left[i]; input.ChannelBuffers32[1][i] = _right[i]; }
            _plugin.AudioProcessor.PerformProcessData();
            for (var i = 0; i < 256; i++) { buffer[offset + (pos + i) * 2] = output.ChannelBuffers32[0][i]; buffer[offset + (pos + i) * 2 + 1] = output.ChannelBuffers32[1][i]; }
            pos += 256;
        }
    }

    public void Dispose() { try { _plugin.Dispose(); } catch { } }
}
