using System;
using System.Collections.Generic;
using System.IO;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;

namespace PulseRoute;

public sealed class AppSettings
{
    public List<ChannelSettings> Channels { get; set; } = [];
    public List<BusSettings> Buses { get; set; } = [];
    public Dictionary<string, List<string>> VirtualRoutes { get; set; } = [];
    public Dictionary<string, float> VirtualGains { get; set; } = [];
    public Dictionary<string, bool> VirtualMuted { get; set; } = [];
    public ThemeSettings Theme { get; set; } = new();
    public bool Autostart { get; set; }
    public bool StartInTray { get; set; }
    public int InterfaceScalePercent { get; set; }
    public int BufferSize { get; set; } = 256;
    public int SampleRate { get; set; } = 48000;
    public bool AutoDucker { get; set; }
    public float AutoDuckerAmount { get; set; } = -12;
    public bool WasapiExclusive { get; set; }
}

public sealed class ThemeSettings
{
    public string WindowBackground { get; set; } = "#111318";
    public string HeaderBackground { get; set; } = "#191C21";
    public string PanelBackground { get; set; } = "#1C2025";
    public string ButtonBackground { get; set; } = "#282C32";
    public string ButtonBorder { get; set; } = "#40454D";
    public string PanelBorder { get; set; } = "#343A42";
    public string TextColor { get; set; } = "#EEF1F5";
    public string SecondaryText { get; set; } = "#9BA5B4";
    public string AccentColor { get; set; } = "#40E0D0";
    public string ActiveButton { get; set; } = "#246541";
    public string ActiveButtonDark { get; set; } = "#173D2A";
    public string ActiveText { get; set; } = "#A1FFD0";
    public string MeterColor { get; set; } = "#48E890";
    public string ComboBackground { get; set; } = "#272B30";
    public string ComboText { get; set; } = "#EEF1F5";
    public string ComboListBackground { get; set; } = "#23272D";
    public string ComboListText { get; set; } = "#EEF1F5";
    public void UpgradeLegacyDefaults()
    {
        var defaults = new ThemeSettings();
        var legacy = new Dictionary<string, string>
        {
            [nameof(WindowBackground)] = "#101216", [nameof(HeaderBackground)] = "#15191F",
            [nameof(PanelBackground)] = "#191D23", [nameof(ButtonBackground)] = "#252B34",
            [nameof(ButtonBorder)] = "#3A4350", [nameof(PanelBorder)] = "#303743",
            [nameof(AccentColor)] = "#39D8FF", [nameof(ActiveButton)] = "#308451",
            [nameof(ActiveButtonDark)] = "#103B27", [nameof(ActiveText)] = "#8DFFB8",
            [nameof(ComboBackground)] = "#F7F7F7", [nameof(ComboText)] = "#000000",
            [nameof(ComboListBackground)] = "#FFFFFF", [nameof(ComboListText)] = "#000000"
        };
        foreach (var item in legacy)
        {
            var property = typeof(ThemeSettings).GetProperty(item.Key)!;
            if (string.Equals((string?)property.GetValue(this), item.Value, StringComparison.OrdinalIgnoreCase))
                property.SetValue(this, property.GetValue(defaults));
        }
        var midnight = new Dictionary<string, string>
        {
            [nameof(WindowBackground)] = "#0D141D", [nameof(HeaderBackground)] = "#151F2A",
            [nameof(PanelBackground)] = "#17222D", [nameof(ButtonBackground)] = "#24313D",
            [nameof(ButtonBorder)] = "#435462", [nameof(PanelBorder)] = "#354754",
            [nameof(ActiveButton)] = "#17685F", [nameof(ActiveButtonDark)] = "#123D3D",
            [nameof(ActiveText)] = "#A1FFF0", [nameof(ComboBackground)] = "#1C2935",
            [nameof(ComboListBackground)] = "#202D39"
        };
        foreach (var item in midnight)
        {
            var property = typeof(ThemeSettings).GetProperty(item.Key)!;
            if (string.Equals((string?)property.GetValue(this), item.Value, StringComparison.OrdinalIgnoreCase))
                property.SetValue(this, property.GetValue(defaults));
        }
    }
    public ThemeSettings Clone() => new()
    {
        WindowBackground = WindowBackground, HeaderBackground = HeaderBackground, PanelBackground = PanelBackground,
        ButtonBackground = ButtonBackground, ButtonBorder = ButtonBorder, PanelBorder = PanelBorder,
        TextColor = TextColor, SecondaryText = SecondaryText, AccentColor = AccentColor,
        ActiveButton = ActiveButton, ActiveButtonDark = ActiveButtonDark, ActiveText = ActiveText,
        MeterColor = MeterColor, ComboBackground = ComboBackground, ComboText = ComboText,
        ComboListBackground = ComboListBackground, ComboListText = ComboListText
    };
}

public sealed class ChannelSettings
{
    public string Id { get; set; } = "";
    public string Name { get; set; } = "";
    public bool Muted { get; set; }
    public string? SourceId { get; set; }
    public int SourceFlow { get; set; }
    public float Gain { get; set; } = -12;
    public List<string> Routes { get; set; } = [];
    public bool VoiceFxEnabled { get; set; }
    public string VoiceFxPreset { get; set; } = "Naturalny";
    public float VoiceFxDepth { get; set; }
    public float VoiceFxMix { get; set; } = 60;
    public float VoiceFxRate { get; set; } = 100;
    public float VoiceFxTone { get; set; } = 50;
    public float VoiceFxPitch { get; set; }
    public float VoiceFxFormant { get; set; }
    public float EqBass { get; set; }
    public float EqMid { get; set; }
    public float EqTreble { get; set; }
    public bool Mono { get; set; }
    public float StereoWidth { get; set; } = 100;
    public bool SwapChannels { get; set; }
    public bool Notch50Hz { get; set; }
    public bool Notch60Hz { get; set; }
    public bool EchoCancellation { get; set; }
    public float EqBassFrequency { get; set; } = 120;
    public float EqMidFrequency { get; set; } = 1000;
    public float EqTrebleFrequency { get; set; } = 8000;
    public float EqQ { get; set; } = .8f;
    public string? Vst3Path { get; set; }
}

public sealed class BusSettings
{
    public float Gain { get; set; } = 0;
    public string Bus { get; set; } = "";
    public string Name { get; set; } = "";
    public string? DeviceId { get; set; }
    public string? FallbackDeviceId { get; set; }
    public int DelayMs { get; set; }
}

public sealed class SettingsStore
{
    private readonly SemaphoreSlim _writeGate = new(1, 1);
    private static readonly JsonSerializerOptions Json = new() { WriteIndented = true };
    public static string DataDirectory => Environment.GetEnvironmentVariable("VAR_MIXER_DATA_DIR") ?? Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "PulseRoute");
    private readonly string _path = Path.Combine(DataDirectory, "settings.json");
    public SettingsStore(string? path = null) { if (path is not null) _path = path; }
    public async Task SaveAsync(AppSettings settings)
    {
        await _writeGate.WaitAsync().ConfigureAwait(false);
        try { await Task.Run(() => Save(settings)).ConfigureAwait(false); }
        finally { _writeGate.Release(); }
    }
    public AppSettings Load()
    {
        foreach (var file in new[] { _path, _path + ".preupdate.json" })
        { try { if (File.Exists(file)) return JsonSerializer.Deserialize<AppSettings>(File.ReadAllText(file), Json) ?? new(); } catch { } }
        return new();
    }
    public void BackupForUpdate() { if (File.Exists(_path)) File.Copy(_path, _path + ".preupdate.json", true); }
    public void Save(AppSettings settings)
    {
        try
        {
            Directory.CreateDirectory(Path.GetDirectoryName(_path)!);
            var temp = _path + ".tmp";
            File.WriteAllText(temp, JsonSerializer.Serialize(settings, Json));
            File.Move(temp, _path, true);
        }
        catch { /* Configuration must never take down audio. */ }
    }
}
