using System;
using System.Collections.Generic;
using System.IO;
using System.Globalization;
using System.Linq;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Media.Effects;
using System.Windows.Data;
using System.Windows.Input;
using System.Windows.Documents;
using System.Windows.Navigation;
using System.Reflection;
using System.Runtime.InteropServices;
using System.Text.Json;
using Microsoft.Win32;
using Ellipse = System.Windows.Shapes.Ellipse;
using System.Windows.Threading;
using System.Windows.Interop;
using NAudio.CoreAudioApi;
using NAudio.Wave;
using NAudio.Wave.SampleProviders;
using Forms = System.Windows.Forms;
using Button = System.Windows.Controls.Button;
using ComboBox = System.Windows.Controls.ComboBox;

namespace PulseRoute;

public sealed partial class MainWindow : Window
{
    private static string AppVersion
    {
        get { var version = typeof(MainWindow).Assembly.GetName().Version; return $"{version?.Major ?? 2}.{version?.Minor ?? 52:D2}"; }
    }
    private readonly StackPanel _channels = new() { Orientation = Orientation.Horizontal };
    private readonly Grid _outputs = new();
    private readonly System.Windows.Controls.Primitives.UniformGrid _virtualInputs = new() { Columns = 4 };
    private readonly System.Windows.Controls.Primitives.UniformGrid _remoteVirtualInputs = new() { Columns = 4 };
    private readonly TextBlock _virtualStatus = new()
    {
        Text = "Skanowanie wirtualnych wejść…",
        TextWrapping = TextWrapping.Wrap,
        Foreground = Brushes.LightGray,
        FontSize = 13,
        Margin = new Thickness(14),
        VerticalAlignment = VerticalAlignment.Center
    };
    private readonly Dictionary<string, OutputStrip> _outputViews = [];
    private readonly Dictionary<string, VirtualInputCard> _virtualCards = [];
    private readonly HashSet<string> _aonVirtualInputs = [];
    private readonly Dictionary<string, AudioEndpoint> _virtualEndpoints = [];
    private readonly Dictionary<string, float> _systemVolumes = [];
    private readonly Dictionary<string, float> _virtualGains = [];
    private bool _scanning, _initializing = true, _exiting, _shutdownCompleted;
    private readonly DispatcherTimer _saveTimer = new(DispatcherPriority.Background) { Interval = TimeSpan.FromMilliseconds(400) };
    private readonly DispatcherTimer _meterTimer = new(DispatcherPriority.Background) { Interval = TimeSpan.FromMilliseconds(33) };
    private readonly DispatcherTimer _volumeTimer = new(DispatcherPriority.Background) { Interval = TimeSpan.FromMilliseconds(120) };
    private bool _volumePolling, _deviceScanInProgress;
    private float? _lastWindowsVolume;
    private readonly Dictionary<string, HashSet<string>> _virtualRoutes = [];
    private readonly Dictionary<string, AudioCaptureSession> _virtualCaptures = [];
    private readonly List<ChannelStrip> _channelViews = [];
    private readonly AudioService _audio = new();
    private readonly AudioRouter _router;
    private readonly TextBlock _engineStatus = new() { Text = "●  Silnik przygotowany · 48 kHz / 256 próbek", Foreground = Brushes.LightGreen };
    private readonly SettingsStore _settingsStore = new();
    private AppSettings _settings = new();
    private ThemeSettings _theme = new();
    private MixerScaleHost? _scaleHost;
    internal static ThemeSettings CurrentTheme { get; private set; } = new();
    private readonly List<(string Bus, TextBox Name, ComboBox Device, ComboBox Fallback)> _outputControls = [];
    private List<AudioEndpoint> _captureEndpoints = [];
    private List<AudioEndpoint> _renderEndpoints = [];
    private string _deviceSignature = "";
    private readonly ComboBox _recordSource = new();
    private readonly HashSet<string> _recordBuses = [];
    private AudioCaptureSession? _recorderSession;
    private readonly TextBlock _recorderState = new() { Foreground = Brushes.LightGray, Text = "Gotowy do nagrywania" };
    private readonly TextBlock _recorderClock = new() { Text = "00:00:00", FontSize = 26, FontWeight = FontWeights.SemiBold, Margin = new Thickness(0, 5, 0, 5) };
    private DateTime _recordingStartedUtc;
    private readonly Button _record = new() { Content = "● REC", Margin = new Thickness(0, 9, 0, 0) };
    private Forms.NotifyIcon? _tray;
    private bool _recording;
    private readonly DispatcherTimer _sessionTimer = new() { Interval = TimeSpan.FromSeconds(2) };
    private ControlServer? _controlServer;
    private HwndSource? _hotkeySource;
    private const int HotkeyMute = 5101, HotkeyRecord = 5102, HotkeyDiagnostics = 5103;
    [DllImport("user32.dll", SetLastError = true)] private static extern bool RegisterHotKey(IntPtr hWnd, int id, uint modifiers, uint key);
    [DllImport("user32.dll", SetLastError = true)] private static extern bool UnregisterHotKey(IntPtr hWnd, int id);
    private const uint ModControl = 0x0002, ModShift = 0x0004, VkM = 0x4D, VkR = 0x52, VkD = 0x44;
    private readonly System.Diagnostics.Process _process = System.Diagnostics.Process.GetCurrentProcess();
    private DateTime _lastCpuSample = DateTime.UtcNow;
    private TimeSpan _lastCpuTime;
    private double _cpuUsage;
    private readonly DispatcherTimer _longAudioTestTimer = new(DispatcherPriority.Background) { Interval = TimeSpan.FromSeconds(5) };
    private StreamWriter? _longAudioTestWriter;
    private string? _longAudioTestPath;
    private DateTime _longAudioTestStartedUtc;
    private readonly bool _testMode;

    public MainWindow(bool testMode = false)
    {
        _testMode = testMode;
        Title = "VAR Mixer";
        Width = Math.Min(MixerLayout.DefaultWidth, SystemParameters.WorkArea.Width);
        Height = Math.Min(MixerLayout.DefaultHeight, SystemParameters.WorkArea.Height);
        MinWidth = Math.Min(640, SystemParameters.WorkArea.Width); MinHeight = Math.Min(460, SystemParameters.WorkArea.Height);
        WindowStartupLocation = WindowStartupLocation.CenterScreen;
        _settings = _settingsStore.Load();
        _settings.InterfaceScalePercent = MixerScaleHost.Normalize(_settings.InterfaceScalePercent);
        if (_settings.InterfaceScalePercent > 0)
        {
            var scale = _settings.InterfaceScalePercent / 100d;
            Width = Math.Min(MixerScaleHost.DesignWidth * scale + 16, SystemParameters.WorkArea.Width);
            Height = Math.Min(MixerScaleHost.DesignHeight * scale + 40, SystemParameters.WorkArea.Height);
        }
        _router = new AudioRouter(_settings.SampleRate);
        _router.OutputFaulted += HandleOutputFault;
        _router.SetBufferSize(_settings.BufferSize);
        _router.SetWasapiExclusive(_settings.WasapiExclusive);
        if (!_testMode) ApplyAutostart(_settings.Autostart);
        _theme = _settings.Theme ?? new ThemeSettings();
        _theme.UpgradeLegacyDefaults();
        CurrentTheme = _theme;
        Background = Brush("#101216"); Foreground = Brush("#EEF1F5");
        FontFamily = new FontFamily("Segoe UI"); UseLayoutRounding = true;
        MidnightControls.ConfigureCombo(_recordSource);
        _record.Template = RoundedButtonTemplate();
        _record.Background = Brush("#502B30"); _record.Foreground = Brush("#EEF1F5"); _record.BorderBrush = Brush("#9D5158"); _record.Height = 36; _record.HorizontalContentAlignment = HorizontalAlignment.Center;
        _recordSource.Height = 30;
        _outputs.ColumnDefinitions.Add(new ColumnDefinition());
        for (var i = 0; i < 8; i++) _outputs.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        SourceInitialized += (_, _) => MidnightControls.DarkTitleBar(this);
        foreach (var item in _settings.VirtualGains) _virtualGains[item.Key] = item.Value;
        foreach (var item in _settings.VirtualMuted ?? []) _virtualMuted[item.Key] = item.Value;
        foreach (var item in _settings.VirtualRoutes) _virtualRoutes[item.Key] = item.Value.ToHashSet();
        RefreshDevices();
        _scaleHost = new MixerScaleHost((FrameworkElement)BuildLayout(), _settings.InterfaceScalePercent);
        Content = _scaleHost;
        if (_settings.Channels.Count > 0) foreach (var saved in _settings.Channels) AddChannel(saved); else { AddChannel(); AddChannel(); AddChannel(); AddChannel(); AddChannel(); }
        foreach (var bus in new[] { "A1", "A2", "A3", "A4", "A5", "B1", "B2", "B3" }) AddOutput(bus, $"WYJŚCIE {bus}");
        RestoreVirtualRoutes();
        _virtualInputs.Children.Add(_virtualStatus);
        RefreshVirtualInputs(true);
        _sessionTimer.Tick += (_, _) => { RefreshDevicesIfChanged(); RefreshVirtualInputs(false); }; _sessionTimer.Start();
        if (!_testMode) CreateTray();
        _controlServer = new ControlServer(command => Dispatcher.BeginInvoke(new Action(() =>
        {
            if (command == "mute") { var mute = _channelViews.Any(x => !x.IsMuted); foreach (var channel in _channelViews) channel.SetMuted(mute); }
            else if (command == "record") ToggleRecording();
            else if (command == "diagnostics") ShowDiagnosticsDialog();
            else if (command.StartsWith("channel/", StringComparison.OrdinalIgnoreCase))
            {
                var parts = command.Split('/');
                if (parts.Length >= 3 && int.TryParse(parts[1], out var channelIndex) && channelIndex >= 0 && channelIndex < _channelViews.Count && parts[2].Equals("mute", StringComparison.OrdinalIgnoreCase))
                    _channelViews[channelIndex].SetMuted(!_channelViews[channelIndex].IsMuted);
            }
            else if (command.StartsWith("bus/", StringComparison.OrdinalIgnoreCase))
            {
                var parts = command.Split('/');
                if (parts.Length >= 3 && _outputViews.TryGetValue(parts[1].ToUpperInvariant(), out var busView))
                {
                    var delta = parts[2].Equals("down", StringComparison.OrdinalIgnoreCase) ? -1 : 1;
                    busView.Fader.Value = Math.Clamp(busView.Fader.Value + delta, -60, 12);
                    _router.SetOutputGain(parts[1].ToUpperInvariant(), (float)busView.Fader.Value);
                    SaveSettings();
                }
            }
        })));
        if (!_testMode) { _controlServer.Start(); StartPhoneRemote(); }
        _initializing = false;
        if (_settings.StartInTray) Dispatcher.BeginInvoke(new Action(Hide), DispatcherPriority.ApplicationIdle);
        _saveTimer.Tick += async (_, _) => { _saveTimer.Stop(); await _settingsStore.SaveAsync(CreateSnapshot()); };
        _meterTimer.Tick += (_, _) =>
        {
            if (!IsVisible) return;
            var now = DateTime.UtcNow;
            if (_recording) _recorderClock.Text = (now - _recordingStartedUtc).ToString(@"hh\:mm\:ss");
            if ((now - _lastCpuSample).TotalSeconds >= 1)
            {
                _process.Refresh();
                var elapsed = (now - _lastCpuSample).TotalSeconds;
                _cpuUsage = Math.Clamp((_process.TotalProcessorTime - _lastCpuTime).TotalSeconds / Math.Max(.001, elapsed) / Environment.ProcessorCount * 100d, 0, 100);
                _lastCpuTime = _process.TotalProcessorTime; _lastCpuSample = now;
            }
            foreach (var strip in _channelViews) strip.RefreshMeter();
            foreach (var pair in _outputViews)
            {
                var levels = _router.GetOutputLevels(pair.Key);
                var peaks = _router.GetOutputPeaks(pair.Key);
                pair.Value.SetLevels(levels.Left, levels.Right, _router.GetOutputClip(pair.Key), peaks.Left, peaks.Right);
            }
            _router.UpdateAutoDucker(_channelViews.FirstOrDefault(x => x.IsLive)?.Id, _settings.AutoDucker, _settings.AutoDuckerAmount);
        };
        _meterTimer.Start();
        _volumeTimer.Tick += (_, _) => PollSystemVolumes();
        _volumeTimer.Start();
        _longAudioTestTimer.Tick += (_, _) => WriteLongAudioTestSample();
        StateChanged += (_, _) => { if (WindowState == WindowState.Minimized) Hide(); };
        PreviewKeyDown += HandleMixerHotkeys;
        SourceInitialized += (_, _) => RegisterGlobalHotkeys();
        Closing += async (_, e) =>
        {
            if (_shutdownCompleted) return;
            e.Cancel = true;
            await ExitApplication();
        };
    }

    private UIElement BuildLayout()
    {
        var root = new DockPanel();
        root.Children.Add(Header()); DockPanel.SetDock(root.Children[^1], Dock.Top);
        var navigation = new StackPanel { Width = 140, Background = Brush("#15191F"), Margin = new Thickness(0, 0, 0, 0) };
        void Nav(string icon, string caption, Action<Button> action, bool active = false)
        {
            var button = Button(caption); button.Height = 48; button.FontSize = 14; button.Margin = new Thickness(8, 5, 8, 2);
            button.Content = GraphiteIcons.Label(icon, caption, active ? "#FFAD35" : "#EEF1F5", 23);
            button.HorizontalContentAlignment = HorizontalAlignment.Left;
            button.Background = active ? Brush("#44351F") : Brushes.Transparent;
            button.BorderBrush = active ? Brush("#FFAD35") : Brushes.Transparent;
            button.Foreground = active ? Brush("#FFBD57") : Brush("#EEF1F5");
            button.Click += (_, _) => action(button); navigation.Children.Add(button);
        }
        Nav("mixer", "Mikser", _ => { }, true);
        Nav("routing", "Routing", _ => ShowRoutingDialog());
        Nav("cloud", "AON", _ => ShowAudioOverNetworkDialog());
        Nav("settings", "Opcje", ShowOptionsMenu);
        Nav("info", "Info", _ => ShowAboutDialog());
        DockPanel.SetDock(navigation, Dock.Left); root.Children.Add(navigation);
        var content = MixerLayout.Create(_channels, _virtualInputs, _remoteVirtualInputs, _outputs, RecorderCard(), HardwareToolbar());
        root.Children.Add(new ScrollViewer { VerticalScrollBarVisibility = ScrollBarVisibility.Disabled, HorizontalScrollBarVisibility = ScrollBarVisibility.Disabled, Content = content });
        return root;
    }
    private static TextBlock SectionLabel(string text) => new() { Text = text, Foreground = Brush("#88ABC3"), FontWeight = FontWeights.Bold, FontSize = 12, HorizontalAlignment = HorizontalAlignment.Center, Margin = new Thickness(0, 0, 0, 7) };
    public static DockPanel CreateVirtualSection(UIElement recorder, UIElement inputs)
    {
        var panel = new DockPanel { Margin = new Thickness(0, 0, 8, 0) };
        var title = SectionLabel("VIRTUAL INPUTS");
        DockPanel.SetDock(title, Dock.Top); panel.Children.Add(title);
        DockPanel.SetDock(recorder, Dock.Top); panel.Children.Add(recorder);
        panel.Children.Add(new ScrollViewer { VerticalScrollBarVisibility = ScrollBarVisibility.Visible, HorizontalScrollBarVisibility = ScrollBarVisibility.Disabled, Content = inputs });
        return panel;
    }

    private UIElement Header()
    {
        var bar = new DockPanel { Height = 50, Background = Brush("#15191F"), LastChildFill = false };
        var title = new TextBlock { FontWeight = FontWeights.Bold, FontSize = 20, Margin = new Thickness(18, 12, 24, 0) };
        title.Inlines.Add(new Run("V·  ") { Foreground = Brush("#40E0D0"), FontSize = 24 });
        title.Inlines.Add(new Run("VAR Mixer"));
        title.Inlines.Add(new Run("   |   VirtualAudioRoute Mixer  ·  by OkiemTestera") { Foreground = Brush("#39D8FF"), FontSize = 12 });
        title.Inlines.Add(new Run($"    v{AppVersion}") { Foreground = Brush("#FFAD35"), FontSize = 12 });
        bar.Children.Add(title); DockPanel.SetDock(title, Dock.Left);
        _engineStatus.Text = $"●  Silnik przygotowany · {_router.SampleRate / 1000d:0.#} kHz / {_router.BufferSize} próbek";
        _engineStatus.Margin = new Thickness(0, 17, 18, 0);
        bar.Children.Add(_engineStatus); DockPanel.SetDock(_engineStatus, Dock.Right);
        return bar;
    }

    private UIElement HardwareToolbar()
    {
        var bar = new StackPanel { Orientation = Orientation.Horizontal };
        var devices = Button("↻ Urządzenia"); devices.Foreground = Brush("#FFBD57"); devices.BorderBrush = Brush("#896126"); devices.Click += (_, _) => { RefreshDevices(); RefreshVirtualInputs(true); }; bar.Children.Add(devices);
        var add = Button("+ Dodaj kanał"); add.Click += (_, _) => AddChannel(); bar.Children.Add(add);
        var options = Button("⚙ Opcje"); options.Click += (_, _) => ShowOptionsMenu(options); bar.Children.Add(options);
        var info = Button("ⓘ Info"); info.Click += (_, _) => ShowAboutDialog(); bar.Children.Add(info);
        devices.Content = GraphiteIcons.Label("monitor", "Urządzenia", "#FFAD35", 17);
        add.Content = GraphiteIcons.Label("plus", "Dodaj kanał", size: 15);
        options.Content = GraphiteIcons.Label("settings", "Opcje", size: 15);
        info.Content = GraphiteIcons.Label("info", "Info", size: 15);
        foreach (Button button in bar.Children) { button.Height = 28; button.Margin = new Thickness(4, 0, 0, 0); }
        return bar;
    }

    private void ShowOptionsMenu(Button owner)
    {
        var menu = new ContextMenu();
        var theme = new MenuItem { Header = "Motyw" };
        theme.Click += (_, _) => ShowThemeDialog();
        menu.Items.Add(theme);
        var scaleMenu = new MenuItem { Header = $"Skala interfejsu ({(_settings.InterfaceScalePercent == 0 ? $"Auto · {(_scaleHost?.EffectiveScale ?? 1):P0}" : $"{_settings.InterfaceScalePercent}%")})" };
        foreach (var percent in new[] { 0, 75, 85, 100, 125, 150 })
        {
            var item = new MenuItem { Header = percent == 0 ? "Automatyczna" : $"{percent}%", IsCheckable = true, IsChecked = _settings.InterfaceScalePercent == percent };
            item.Click += (_, _) => { _settings.InterfaceScalePercent = percent; _scaleHost?.SetScale(percent); SaveSettings(); };
            scaleMenu.Items.Add(item);
        }
        menu.Items.Add(scaleMenu);
        var autostart = new MenuItem { Header = "Autostart", IsCheckable = true, IsChecked = _settings.Autostart, ToolTip = "Uruchamiaj VAR Mixer razem z systemem Windows" };
        autostart.Click += (_, _) =>
        {
            _settings.Autostart = autostart.IsChecked;
            ApplyAutostart(_settings.Autostart);
            SaveSettings();
        };
        menu.Items.Add(autostart);
        var tray = new MenuItem { Header = "Uruchom w Trayu", IsCheckable = true, IsChecked = _settings.StartInTray, ToolTip = "Uruchamiaj program ukryty w zasobniku systemowym" };
        tray.Click += (_, _) => { _settings.StartInTray = tray.IsChecked; SaveSettings(); };
        menu.Items.Add(tray);
        var ducker = new MenuItem { Header = "Auto Ducker (mikrofon → pozostałe)", IsCheckable = true, IsChecked = _settings.AutoDucker, ToolTip = "Ścisza pozostałe kanały, gdy pierwszy aktywny kanał wykryje mowę" };
        ducker.Click += (_, _) => { _settings.AutoDucker = ducker.IsChecked; SaveSettings(); };
        var duckerAmount = new MenuItem { Header = $"Siła duckera ({_settings.AutoDuckerAmount:0} dB)" };
        foreach (var amount in new[] { -6f, -12f, -18f })
        {
            var item = new MenuItem { Header = $"{amount:0} dB", IsCheckable = true, IsChecked = Math.Abs(_settings.AutoDuckerAmount - amount) < .1f };
            item.Click += (_, _) => { _settings.AutoDuckerAmount = amount; duckerAmount.Header = $"Siła duckera ({amount:0} dB)"; SaveSettings(); };
            duckerAmount.Items.Add(item);
        }
        ducker.Items.Add(duckerAmount);
        menu.Items.Add(ducker);
        menu.Items.Add(new Separator());
        var diagnostics = new MenuItem { Header = "Diagnostyka silnika…" };
        diagnostics.Click += (_, _) => ShowDiagnosticsDialog();
        menu.Items.Add(diagnostics);
        var aon = new MenuItem { Header = "Audio over Network…", ToolTip = "Wysyłaj lub odbieraj dźwięk między komputerami w tej samej sieci" };
        aon.Click += (_, _) => ShowAudioOverNetworkDialog();
        menu.Items.Add(aon);
        var phone = new MenuItem { Header = "Telefon — parowanie i pilot…" }; phone.Click += (_, _) => ShowPhonePairing(); menu.Items.Add(phone);
        var updates = new MenuItem { Header = "Aktualizacje…" }; updates.Click += (_, _) => ShowUpdates(); menu.Items.Add(updates);
        var shortcuts = new MenuItem { Header = "Skróty klawiszowe" };
        shortcuts.Click += (_, _) => MessageBox.Show("Ctrl+Shift+M — wycisz / przywróć wszystkie kanały\nCtrl+Shift+R — rozpocznij / zatrzymaj nagrywanie\nCtrl+Shift+D — otwórz diagnostykę audio", "Skróty VAR Mixer", MessageBoxButton.OK, MessageBoxImage.Information);
        menu.Items.Add(shortcuts);
        var micTest = new MenuItem { Header = "Test mikrofonu…" };
        micTest.Click += (_, _) => ShowMicrophoneTestDialog();
        menu.Items.Add(micTest);
        var audio = new MenuItem { Header = "Ustawienia audio…" };
        audio.Click += (_, _) => ShowAudioSettingsDialog();
        menu.Items.Add(audio);
        menu.Items.Add(new Separator());
        var export = new MenuItem { Header = "Eksportuj ustawienia…" };
        export.Click += (_, _) => ExportSettings();
        menu.Items.Add(export);
        var import = new MenuItem { Header = "Importuj ustawienia…" };
        import.Click += (_, _) => ImportSettings();
        menu.Items.Add(import);
        menu.IsOpen = true;
    }

    private void ShowRoutingDialog()
    {
        var matrix = new StackPanel { Margin = new Thickness(16) };
        foreach (var channel in _channelViews)
        {
            var settings = channel.ToSettings();
            var row = new DockPanel { Margin = new Thickness(0, 4, 0, 4) };
            var name = new TextBlock { Text = settings.Name, Width = 172, VerticalAlignment = VerticalAlignment.Center, TextTrimming = TextTrimming.CharacterEllipsis };
            DockPanel.SetDock(name, Dock.Left); row.Children.Add(name);
            var buttons = new System.Windows.Controls.Primitives.UniformGrid { Columns = 8 };
            foreach (var bus in new[] { "A1", "A2", "A3", "A4", "A5", "B1", "B2", "B3" })
            {
                var button = Button(bus); button.Margin = new Thickness(2); SetButtonActive(button, settings.Routes.Contains(bus));
                button.Click += (_, _) => { var enabled = !channel.ToSettings().Routes.Contains(bus); channel.SetRemoteRoute(bus, enabled); SetButtonActive(button, enabled); };
                buttons.Children.Add(button);
            }
            row.Children.Add(buttons); matrix.Children.Add(row);
        }
        foreach (var item in _virtualCards)
        {
            var card = item.Value;
            var row = new DockPanel { Margin = new Thickness(0, 4, 0, 4) };
            var name = new TextBlock { Text = card.InputName, Width = 172, VerticalAlignment = VerticalAlignment.Center, TextTrimming = TextTrimming.CharacterEllipsis, ToolTip = card.InputName };
            DockPanel.SetDock(name, Dock.Left); row.Children.Add(name);
            var buttons = new System.Windows.Controls.Primitives.UniformGrid { Columns = 8 };
            foreach (var pair in card.RouteButtons)
            {
                var original = pair.Value; var button = Button(pair.Key); button.Margin = new Thickness(2); SetButtonActive(button, original.Effect is not null);
                button.Click += (_, _) => { original.RaiseEvent(new RoutedEventArgs(System.Windows.Controls.Button.ClickEvent)); SetButtonActive(button, original.Effect is not null); };
                buttons.Children.Add(button);
            }
            row.Children.Add(buttons); matrix.Children.Add(row);
        }
        new Window { Title = "Routing — VAR Mixer", Owner = this, WindowStartupLocation = WindowStartupLocation.CenterOwner, Width = 700, Height = 520, Background = Brush("#191D23"), Foreground = Brush("#EEF1F5"), Content = new ScrollViewer { Content = matrix } }.ShowDialog();
    }

    private void ShowAudioOverNetworkDialog()
    {
        var body = new StackPanel { Margin = new Thickness(14) };
        var buses = new[] { "A1", "A2", "A3", "A4", "A5", "B1", "B2", "B3" };
        body.Children.Add(new TextBlock { Text = "Audio over Network", FontSize = 18, FontWeight = FontWeights.Bold, Foreground = Brush("#EEF1F5") });
        body.Children.Add(new TextBlock { Text = "Do 4 niezależnych nadajników i 4 odbiorników LAN. Każdy tor musi mieć własny port.", TextWrapping = TextWrapping.Wrap, Margin = new Thickness(0, 5, 0, 8), Foreground = Brush("#9BA5B4") });
        var sendRows = new List<(ComboBox Bus, TextBox Host, TextBox Port, TextBlock Status)>();
        body.Children.Add(new TextBlock { Text = "NADAJNIKI", FontWeight = FontWeights.Bold, Foreground = Brush("#39D8FF") });
        for (var i = 0; i < 4; i++)
        {
            var grid = new Grid { Margin = new Thickness(0, 3, 0, 3) }; grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(38) }); grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(62) }); grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(125) }); grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(60) }); grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
            grid.Children.Add(new TextBlock { Text = $"#{i + 1}", Foreground = Brush("#9BA5B4"), VerticalAlignment = VerticalAlignment.Center });
            var bus = new ComboBox { ItemsSource = buses, SelectedIndex = i, Height = 20 }; Grid.SetColumn(bus, 1); grid.Children.Add(bus);
            var host = new TextBox { Text = "192.168.1.100", Height = 20, Padding = new Thickness(3, 0, 3, 0), ToolTip = "IP komputera odbiorczego" }; Grid.SetColumn(host, 2); grid.Children.Add(host);
            var portBox = new TextBox { Text = (49000 + i).ToString(), Height = 20, Padding = new Thickness(3, 0, 3, 0) }; Grid.SetColumn(portBox, 3); grid.Children.Add(portBox);
            var actions = new StackPanel { Orientation = Orientation.Horizontal }; var start = Button("Start"); start.Padding = new Thickness(5, 2, 5, 2); var stop = Button("Stop"); stop.Padding = new Thickness(5, 2, 5, 2); stop.Margin = new Thickness(3, 0, 0, 0); var status = new TextBlock { Text = "zatrzymany", Foreground = Brush("#FFB0B0"), Margin = new Thickness(6, 2, 0, 0), FontSize = 10 }; actions.Children.Add(start); actions.Children.Add(stop); actions.Children.Add(status); Grid.SetColumn(actions, 4); grid.Children.Add(actions); body.Children.Add(grid);
            sendRows.Add((bus, host, portBox, status));
            var row = sendRows[^1]; start.Click += (_, _) => { if (!int.TryParse(row.Port.Text, out var port)) { status.Text = "błędny port"; return; } if (_router.StartNetworkSend(row.Bus.SelectedItem?.ToString() ?? buses[i], row.Host.Text.Trim(), port, out _)) status.Text = "AKTYWNY"; else status.Text = "błąd"; }; stop.Click += (_, _) => status.Text = _router.StopNetworkSend(row.Bus.SelectedItem?.ToString() ?? buses[i]) ? "zatrzymany" : "nieaktywny";
        }
        body.Children.Add(new Separator { Margin = new Thickness(0, 5, 0, 5) });
        body.Children.Add(new TextBlock { Text = "ODBIORNIKI — pojawią się jako karty Virtual Inputs", FontWeight = FontWeights.Bold, Foreground = Brush("#39D8FF") });
        var receiveRows = new List<(TextBox Name, TextBox Port, TextBlock Status)>();
        for (var i = 0; i < 4; i++)
        {
            var grid = new Grid { Margin = new Thickness(0, 3, 0, 3) }; grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(38) }); grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(145) }); grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(60) }); grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
            grid.Children.Add(new TextBlock { Text = $"#{i + 1}", Foreground = Brush("#9BA5B4"), VerticalAlignment = VerticalAlignment.Center });
            var name = new TextBox { Text = $"aon-in-{i + 1}", Height = 20, Padding = new Thickness(3, 0, 3, 0) }; Grid.SetColumn(name, 1); grid.Children.Add(name);
            var portBox = new TextBox { Text = (49000 + i).ToString(), Height = 20, Padding = new Thickness(3, 0, 3, 0) }; Grid.SetColumn(portBox, 2); grid.Children.Add(portBox);
            var actions = new StackPanel { Orientation = Orientation.Horizontal }; var start = Button("Start"); start.Padding = new Thickness(5, 2, 5, 2); var stop = Button("Stop"); stop.Padding = new Thickness(5, 2, 5, 2); stop.Margin = new Thickness(3, 0, 0, 0); var status = new TextBlock { Text = "zatrzymany", Foreground = Brush("#FFB0B0"), Margin = new Thickness(6, 2, 0, 0), FontSize = 10 }; actions.Children.Add(start); actions.Children.Add(stop); actions.Children.Add(status); Grid.SetColumn(actions, 3); grid.Children.Add(actions); body.Children.Add(grid);
            receiveRows.Add((name, portBox, status));
            var row = receiveRows[^1]; start.Click += (_, _) => { if (!int.TryParse(row.Port.Text, out var port)) { status.Text = "błędny port"; return; } var id = row.Name.Text.Trim(); if (string.IsNullOrWhiteSpace(id)) { status.Text = "brak nazwy"; return; } if (_router.StartNetworkReceive(id, port, out _)) { AddAonVirtualInput(id, id); status.Text = "AKTYWNY"; } else status.Text = "błąd"; }; stop.Click += (_, _) => { var id = row.Name.Text.Trim(); status.Text = _router.StopNetworkReceive(id) ? "zatrzymany" : "nieaktywny"; RemoveAonVirtualInput(id); };
        }
        var activeNetwork = _router.GetNetworkStatus();
        foreach (var tx in activeNetwork.Where(x => x.Mode == "Wysyłanie"))
            foreach (var row in sendRows.Where(x => string.Equals(x.Bus.SelectedItem?.ToString(), tx.Address, StringComparison.OrdinalIgnoreCase))) row.Status.Text = "AKTYWNY";
        foreach (var rx in activeNetwork.Where(x => x.Mode == "Odbiór").Take(4))
        {
            var row = receiveRows.FirstOrDefault(x => x.Status.Text != "AKTYWNY");
            if (row.Name is null) continue;
            row.Name.Text = rx.Address; row.Port.Text = rx.Port.ToString(); row.Status.Text = "AKTYWNY"; AddAonVirtualInput(rx.Address, rx.Address);
        }
        var phoneTarget = new StackPanel { Margin = new Thickness(0, 9, 0, 3) };
        phoneTarget.Children.Add(new TextBlock { Text = "Sparowany telefon jako cel nadajnika", Foreground = Brush("#39D8FF") });
        var phoneRow = new StackPanel { Orientation = Orientation.Horizontal };
        var phoneChoice = Select("Wybierz sparowany telefon…");
        foreach (var phone in _phoneIdentity?.Phones ?? []) if (!string.IsNullOrEmpty(phone.Address)) phoneChoice.Items.Add(phone);
        phoneChoice.Width = 270; phoneChoice.Margin = new Thickness(0, 0, 6, 0); phoneRow.Children.Add(phoneChoice);
        var phoneSlot = Select("Nadajnik #1", "Nadajnik #2", "Nadajnik #3", "Nadajnik #4"); phoneSlot.Width = 125; phoneSlot.Margin = new Thickness(0, 0, 6, 0); phoneRow.Children.Add(phoneSlot);
        var usePhone = Button("Ustaw telefon"); usePhone.Padding = new Thickness(8, 3, 8, 3); usePhone.Click += (_, _) => { if (phoneChoice.SelectedItem is PairedPhone phone) { var row = sendRows[Math.Max(0, phoneSlot.SelectedIndex)]; row.Host.Text = phone.Address; row.Port.Text = phone.ListenPort.ToString(); } }; phoneRow.Children.Add(usePhone); phoneTarget.Children.Add(phoneRow); body.Children.Add(phoneTarget);
        var statusAll = new TextBlock { TextWrapping = TextWrapping.Wrap, Foreground = Brush("#9BA5B4"), Margin = new Thickness(0, 7, 0, 4) }; body.Children.Add(statusAll);
        var refresh = Button("Odśwież status"); refresh.Click += (_, _) => statusAll.Text = string.Join("\n", _router.GetNetworkStatus().Select(x => $"{x.Mode}: {x.Address}:{x.Port} | TX {x.Sent} | RX {x.Received} | utracone {x.Lost}")); body.Children.Add(refresh);
        var close = Button("Zamknij"); close.HorizontalAlignment = HorizontalAlignment.Right; close.Margin = new Thickness(0, 8, 0, 0); Window? dialog = null; close.Click += (_, _) => dialog?.Close(); body.Children.Add(close);
        dialog = new Window { Title = "Audio over Network — VAR Mixer", Content = body, Width = 690, SizeToContent = SizeToContent.Height, ResizeMode = ResizeMode.NoResize, WindowStartupLocation = WindowStartupLocation.CenterOwner, Owner = this, Background = Brush("#191D23"), Foreground = Brush("#EEF1F5") }; dialog.ShowDialog();
    }

    private static void ApplyAutostart(bool enabled)
    {
        try
        {
            using var key = Microsoft.Win32.Registry.CurrentUser.OpenSubKey(@"Software\Microsoft\Windows\CurrentVersion\Run", writable: true);
            if (key is null) return;
            const string name = "VAR Mixer";
            if (enabled)
            {
                var path = Environment.ProcessPath;
                if (path is not null && System.IO.Path.GetFileName(path).Equals("VAR-Mixer.Host.exe", StringComparison.OrdinalIgnoreCase))
                {
                    var launcher = System.IO.Path.Combine(AppContext.BaseDirectory, "VAR-Mixer.exe");
                    if (System.IO.File.Exists(launcher)) path = launcher;
                }
                if (!string.IsNullOrWhiteSpace(path)) key.SetValue(name, $"\"{path}\"");
            }
            else key.DeleteValue(name, throwOnMissingValue: false);
        }
        catch (Exception ex) { System.Diagnostics.Trace.WriteLine($"Nie można ustawić autostartu: {ex.Message}"); }
    }

    private void ExportSettings()
    {
        var dialog = new SaveFileDialog
        {
            Title = "Eksportuj ustawienia VAR Mixer",
            Filter = "Ustawienia VAR Mixer (*.json)|*.json|Wszystkie pliki (*.*)|*.*",
            FileName = $"VAR-Mixer-settings-{DateTime.Now:yyyy-MM-dd}.json",
            DefaultExt = ".json",
            AddExtension = true
        };
        if (dialog.ShowDialog(this) != true) return;
        try
        {
            var json = JsonSerializer.Serialize(CreateSnapshot(), new JsonSerializerOptions { WriteIndented = true });
            File.WriteAllText(dialog.FileName, json);
            MessageBox.Show("Ustawienia zostały wyeksportowane.", "VAR Mixer", MessageBoxButton.OK, MessageBoxImage.Information);
        }
        catch (Exception ex) { MessageBox.Show($"Nie można wyeksportować ustawień:\n{ex.Message}", "VAR Mixer", MessageBoxButton.OK, MessageBoxImage.Error); }
    }

    private async void ImportSettings()
    {
        var dialog = new OpenFileDialog
        {
            Title = "Importuj ustawienia VAR Mixer",
            Filter = "Ustawienia VAR Mixer (*.json)|*.json|Wszystkie pliki (*.*)|*.*",
            CheckFileExists = true,
            Multiselect = false
        };
        if (dialog.ShowDialog(this) != true) return;
        try
        {
            var imported = JsonSerializer.Deserialize<AppSettings>(File.ReadAllText(dialog.FileName), new JsonSerializerOptions { PropertyNameCaseInsensitive = true });
            if (imported is null) throw new InvalidDataException("Plik nie zawiera ustawień VAR Mixer.");
            imported.Channels ??= []; imported.Buses ??= []; imported.VirtualRoutes ??= []; imported.VirtualGains ??= []; imported.Theme ??= new ThemeSettings();
            await _settingsStore.SaveAsync(imported);
            _settings = imported;
            _settings.InterfaceScalePercent = MixerScaleHost.Normalize(imported.InterfaceScalePercent);
            _scaleHost?.SetScale(_settings.InterfaceScalePercent);
            ApplyThemeVisual(imported.Theme);
            MessageBox.Show("Ustawienia zostały zaimportowane. Uruchom ponownie VAR Mixer, aby zastosować kanały, źródła i routing.", "VAR Mixer", MessageBoxButton.OK, MessageBoxImage.Information);
        }
        catch (Exception ex) { MessageBox.Show($"Nie można zaimportować ustawień:\n{ex.Message}", "VAR Mixer", MessageBoxButton.OK, MessageBoxImage.Error); }
    }

    private void ShowThemeDialog()
    {
        var draft = _theme.Clone();
        var rows = new StackPanel();
        var fields = new List<(string Label, string Property, TextBox Box)>();
        var labels = new Dictionary<string, string>
        {
            [nameof(ThemeSettings.WindowBackground)] = "Tło aplikacji", [nameof(ThemeSettings.HeaderBackground)] = "Tło nagłówka",
            [nameof(ThemeSettings.PanelBackground)] = "Tło paneli", [nameof(ThemeSettings.ButtonBackground)] = "Tło przycisków",
            [nameof(ThemeSettings.ButtonBorder)] = "Obramowanie przycisków", [nameof(ThemeSettings.PanelBorder)] = "Obramowanie paneli",
            [nameof(ThemeSettings.TextColor)] = "Główny kolor czcionki", [nameof(ThemeSettings.SecondaryText)] = "Drugorzędny kolor czcionki",
            [nameof(ThemeSettings.AccentColor)] = "Kolor akcentu", [nameof(ThemeSettings.ActiveButton)] = "Aktywny przycisk",
            [nameof(ThemeSettings.ActiveButtonDark)] = "Cień aktywnego przycisku", [nameof(ThemeSettings.ActiveText)] = "Czcionka aktywnego",
            [nameof(ThemeSettings.MeterColor)] = "Mierniki audio", [nameof(ThemeSettings.ComboBackground)] = "Tło list wyboru",
            [nameof(ThemeSettings.ComboText)] = "Czcionka list wyboru", [nameof(ThemeSettings.ComboListBackground)] = "Tło rozwiniętej listy",
            [nameof(ThemeSettings.ComboListText)] = "Czcionka rozwiniętej listy"
        };
        foreach (var prop in typeof(ThemeSettings).GetProperties(BindingFlags.Instance | BindingFlags.Public).Where(p => p.PropertyType == typeof(string)))
        {
            var box = new TextBox { Text = (string?)prop.GetValue(draft) ?? "#000000", Width = 92, Margin = new Thickness(8, 2, 4, 2) };
            var pick = Button("Wybierz"); pick.Padding = new Thickness(7, 3, 7, 3); pick.Click += (_, _) => PickColor(box);
            var row = new DockPanel { Margin = new Thickness(0, 1, 0, 1) };
            DockPanel.SetDock(pick, Dock.Right); DockPanel.SetDock(box, Dock.Right); row.Children.Add(pick); row.Children.Add(box);
            row.Children.Add(new TextBlock { Text = labels.GetValueOrDefault(prop.Name, prop.Name), VerticalAlignment = VerticalAlignment.Center, Width = 185 }); rows.Children.Add(row);
            fields.Add((prop.Name, prop.Name, box));
        }
        var buttons = new StackPanel { Orientation = Orientation.Horizontal, HorizontalAlignment = HorizontalAlignment.Right, Margin = new Thickness(0, 12, 0, 0) };
        var apply = Button("Zastosuj"); var reset = Button("Przywróć domyślne"); reset.Margin = new Thickness(8, 0, 0, 0); var cancel = Button("Anuluj"); cancel.Margin = new Thickness(8, 0, 0, 0);
        buttons.Children.Add(apply); buttons.Children.Add(reset); buttons.Children.Add(cancel); rows.Children.Add(buttons);
        var scroll = new ScrollViewer { Content = rows, VerticalScrollBarVisibility = ScrollBarVisibility.Auto, Padding = new Thickness(18) };
        var dialog = new Window { Title = "Motyw — VAR Mixer", Content = scroll, Width = 430, Height = 620, ResizeMode = ResizeMode.NoResize, WindowStartupLocation = WindowStartupLocation.CenterOwner, Owner = this, Background = Brush("#191D23"), Foreground = Brush("#EEF1F5") };
        apply.Click += (_, _) =>
        {
            try
            {
                foreach (var item in fields) { var value = item.Box.Text.Trim(); _ = (Color)ColorConverter.ConvertFromString(value); typeof(ThemeSettings).GetProperty(item.Property)!.SetValue(draft, value); }
                ApplyTheme(draft); dialog.Close();
            }
            catch { MessageBox.Show("Każdy kolor musi mieć format HEX, np. #39D8FF.", "Motyw — VAR Mixer", MessageBoxButton.OK, MessageBoxImage.Warning); }
        };
        reset.Click += (_, _) => { var defaults = new ThemeSettings(); foreach (var item in fields) item.Box.Text = (string)typeof(ThemeSettings).GetProperty(item.Property)!.GetValue(defaults)!; };
        cancel.Click += (_, _) => dialog.Close();
        dialog.ShowDialog();
    }

    private static void PickColor(TextBox box)
    {
        using var picker = new System.Windows.Forms.ColorDialog { FullOpen = true };
        try { picker.Color = System.Drawing.ColorTranslator.FromHtml(box.Text); } catch { }
        if (picker.ShowDialog() == System.Windows.Forms.DialogResult.OK) box.Text = $"#{picker.Color.R:X2}{picker.Color.G:X2}{picker.Color.B:X2}";
    }

    private void ApplyTheme(ThemeSettings theme)
    {
        ApplyThemeVisual(theme);
        _settings.Theme = _theme.Clone(); SaveSettings();
    }

    private void ApplyThemeVisual(ThemeSettings theme)
    {
        var old = _theme; _theme = theme.Clone(); CurrentTheme = _theme;
        Background = Brush("#101216"); Foreground = Brush("#EEF1F5");
        ApplyThemeRecursive(this, old, _theme);
    }

    private static void ApplyThemeRecursive(DependencyObject node, ThemeSettings old, ThemeSettings current)
    {
        if (node is ComboBox combo)
        {
            MidnightControls.ConfigureCombo(combo);
        }
        if (node is Button button && button.Effect is not null) SetButtonActive(button, true);
        ReplaceBrush(node, Control.BackgroundProperty, old, current);
        ReplaceBrush(node, Control.ForegroundProperty, old, current);
        ReplaceBrush(node, Border.BorderBrushProperty, old, current);
        for (var i = 0; i < VisualTreeHelper.GetChildrenCount(node); i++) ApplyThemeRecursive(VisualTreeHelper.GetChild(node, i), old, current);
    }

    private static void ReplaceBrush(DependencyObject node, DependencyProperty property, ThemeSettings old, ThemeSettings current)
    {
        Brush? value = node switch
        {
            Control c when property == Control.BackgroundProperty => c.Background,
            Control c when property == Control.ForegroundProperty => c.Foreground,
            Border b when property == Border.BorderBrushProperty => b.BorderBrush,
            _ => null
        };
        if (value is not SolidColorBrush brush) return;
        var mapped = ThemeMap(old, current, brush.Color); if (mapped is null) return;
        if (node is Control control && property == Control.BackgroundProperty) control.Background = Brush(mapped);
        else if (node is Control control2 && property == Control.ForegroundProperty) control2.Foreground = Brush(mapped);
        else if (node is Border border && property == Border.BorderBrushProperty) border.BorderBrush = Brush(mapped);
    }
    private static string? ThemeMap(ThemeSettings old, ThemeSettings current, Color color) =>
        new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase)
        {
            [old.WindowBackground] = current.WindowBackground, [old.HeaderBackground] = current.HeaderBackground, [old.PanelBackground] = current.PanelBackground,
            [old.ButtonBackground] = current.ButtonBackground, [old.ButtonBorder] = current.ButtonBorder, [old.PanelBorder] = current.PanelBorder,
            [old.TextColor] = current.TextColor, [old.SecondaryText] = current.SecondaryText, [old.AccentColor] = current.AccentColor,
            [old.ActiveText] = current.ActiveText, [old.MeterColor] = current.MeterColor
        }.GetValueOrDefault($"#{color.R:X2}{color.G:X2}{color.B:X2}") ??
        new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase)
        {
            [old.WindowBackground] = current.WindowBackground, [old.HeaderBackground] = current.HeaderBackground, [old.PanelBackground] = current.PanelBackground,
            [old.ButtonBackground] = current.ButtonBackground, [old.ButtonBorder] = current.ButtonBorder, [old.PanelBorder] = current.PanelBorder,
            [old.TextColor] = current.TextColor, [old.SecondaryText] = current.SecondaryText, [old.AccentColor] = current.AccentColor,
            [old.ActiveText] = current.ActiveText, [old.MeterColor] = current.MeterColor
        }.FirstOrDefault(x => string.Equals(Normalize(x.Key), $"#{color.R:X2}{color.G:X2}{color.B:X2}", StringComparison.OrdinalIgnoreCase)).Value;
    private static string Normalize(string hex)
    {
        try { var c = (Color)ColorConverter.ConvertFromString(hex); return $"#{c.R:X2}{c.G:X2}{c.B:X2}"; } catch { return hex; }
    }

    private void ShowAboutDialog()
    {
        var body = new StackPanel { Margin = new Thickness(18) };
        body.Children.Add(new TextBlock { Text = "VAR Mixer", FontSize = 22, FontWeight = FontWeights.Bold, Foreground = Brush("#39D8FF") });
        body.Children.Add(new TextBlock { Text = $"VirtualAudioRoute Mixer · v{AppVersion}", Margin = new Thickness(0, 4, 0, 16), Foreground = Brush("#9BA5B4") });
        body.Children.Add(new TextBlock { Text = "Autor", FontWeight = FontWeights.SemiBold });
        body.Children.Add(new TextBlock { Text = "Krzysztof Musiał (OkiemTestera)" });
        body.Children.Add(new TextBlock { Text = "E-mail: wujeksamozuo86@gmail.com", Margin = new Thickness(0, 4, 0, 12) });
        body.Children.Add(new TextBlock { Text = "Data powstania programu: 28.09.2026", Margin = new Thickness(0, 0, 0, 12) });
        body.Children.Add(new TextBlock { Text = "VAR Mixer to mikser i router audio dla Windows. Pozwala kierować dźwięk z mikrofonu, aplikacji i wirtualnych kabli do wybranych głośników, słuchawek oraz wyjść dla OBS.", TextWrapping = TextWrapping.Wrap, Margin = new Thickness(0, 0, 0, 12) });
        body.Children.Add(new TextBlock { Text = "Jeśli program Ci się podoba, możesz wesprzeć autora przelewem przez PayPal.", TextWrapping = TextWrapping.Wrap, Foreground = Brush("#9EF8C1") });
        var close = Button("Zamknij"); close.HorizontalAlignment = HorizontalAlignment.Right; close.Margin = new Thickness(0, 18, 0, 0); close.Click += (_, _) => ((Window)body.Parent!).Close(); body.Children.Add(close);
        var dialog = new Window { Title = "Informacje — VAR Mixer", Content = body, Width = 410, SizeToContent = SizeToContent.Height, ResizeMode = ResizeMode.NoResize, WindowStartupLocation = WindowStartupLocation.CenterOwner, Owner = this, Background = Brush("#191D23"), Foreground = Brush("#EEF1F5") };
        dialog.ShowDialog();
    }

    private void AddChannel(ChannelSettings? saved = null)
    {
        ChannelStrip? strip = null;
        var id = saved?.Id is { Length: > 0 } ? saved.Id : Guid.NewGuid().ToString("N");
        strip = new ChannelStrip(id, _channelViews.Count + 1, _audio, _router, _captureEndpoints, _renderEndpoints, saved, SaveSettings, () => { strip!.StopCapture(); _channels.Children.Remove(strip); _channelViews.Remove(strip); _router.RemoveChannel(id); SaveSettings(); });
        _channelViews.Add(strip); _channels.Children.Add(strip);
        SaveSettings();
    }

    private void RefreshDevices()
    {
        try
        {
            _captureEndpoints = _audio.GetEndpoints(DataFlow.Capture).ToList();
            _renderEndpoints = _audio.GetEndpoints(DataFlow.Render).ToList();
        }
        catch (Exception ex)
        {
            System.Diagnostics.Trace.WriteLine(ex);
            _captureEndpoints = [];
            _renderEndpoints = [];
        }
        _recordSource.Items.Clear();
        _recordSource.Items.Add("Wybierz wejście lub loopback…");
        foreach (var endpoint in _captureEndpoints) _recordSource.Items.Add(endpoint);
        foreach (var endpoint in _renderEndpoints) _recordSource.Items.Add(new AudioEndpoint(endpoint.Id, $"Loopback: {endpoint.Name}", DataFlow.Render));
        _recordSource.SelectedIndex = 0;
        _deviceSignature = string.Join("|", _captureEndpoints.Select(x => "C:" + x.Id).Concat(_renderEndpoints.Select(x => "R:" + x.Id)));
        foreach (var item in _outputControls)
        {
            var currentId = (item.Device.SelectedItem as AudioEndpoint)?.Id;
            var fallbackId = (item.Fallback.SelectedItem as AudioEndpoint)?.Id;
            item.Device.Items.Clear();
            foreach (var endpoint in _renderEndpoints) item.Device.Items.Add(endpoint);
            item.Device.Items.Add("Nieprzypisane");
            object restored = "Nieprzypisane";
            if (currentId is not null)
                restored = item.Device.Items.OfType<AudioEndpoint>().FirstOrDefault(x => x.Id == currentId) ?? restored;
            item.Device.SelectedItem = restored;
            item.Fallback.Items.Clear();
            foreach (var endpoint in _renderEndpoints) item.Fallback.Items.Add(endpoint);
            item.Fallback.Items.Add("Brak urządzenia zapasowego");
            object fallbackRestored = "Brak urządzenia zapasowego";
            if (fallbackId is not null) fallbackRestored = item.Fallback.Items.OfType<AudioEndpoint>().FirstOrDefault(x => x.Id == fallbackId) ?? fallbackRestored;
            item.Fallback.SelectedItem = fallbackRestored;
        }
        foreach (var channel in _channelViews)
            channel.RefreshEndpoints(_captureEndpoints, _renderEndpoints);
    }

    private async void RefreshDevicesIfChanged()
    {
        if (_deviceScanInProgress || _exiting) return;
        _deviceScanInProgress = true;
        try
        {
            var snapshot = await Task.Run(() =>
            {
                using var service = new AudioService();
                return (Capture: service.GetEndpoints(DataFlow.Capture).ToList(), Render: service.GetEndpoints(DataFlow.Render).ToList());
            });
            if (_exiting) return;
            var capture = snapshot.Capture;
            var render = snapshot.Render;
            var signature = string.Join("|", capture.Select(x => "C:" + x.Id).Concat(render.Select(x => "R:" + x.Id)));
            if (!string.Equals(signature, _deviceSignature, StringComparison.Ordinal))
            {
                RefreshDevices();
                DiagnosticLog.Add("Wykryto zmianę urządzeń audio — listy odświeżone");
                _engineStatus.Text = "●  Wykryto zmianę urządzeń audio — listy odświeżone";
                _engineStatus.Foreground = Brush("#F2CF58");
            }
        }
        catch (Exception ex) { System.Diagnostics.Trace.WriteLine(ex); }
        finally { _deviceScanInProgress = false; }
    }

    private void HandleOutputFault(string bus, string error)
    {
        Dispatcher.BeginInvoke(new Action(() =>
        {
            if (_exiting) return;
            DiagnosticLog.Add($"Błąd wyjścia {bus}: {error}");
            _engineStatus.Text = $"●  Błąd wyjścia {bus} — próba przełączenia";
            _engineStatus.Foreground = Brush("#F66D69");
            RefreshDevices();
            var control = _outputControls.FirstOrDefault(x => x.Bus == bus);
            var fallbackId = control.Fallback.SelectedItem as AudioEndpoint;
            var fallback = fallbackId ?? _renderEndpoints.FirstOrDefault();
            if (fallback is not null && control.Device is not null)
            {
                control.Device.SelectedItem = control.Device.Items.OfType<AudioEndpoint>().FirstOrDefault(x => x.Id == fallback.Id);
                if (control.Device.SelectedItem is AudioEndpoint endpoint && _router.TrySetOutputDevice(bus, endpoint, out _))
                {
                    _engineStatus.Text = $"●  Przywrócono wyjście {bus}: {endpoint.Name}";
                    _engineStatus.Foreground = Brush("#F2CF58");
                }
            }
            MessageBox.Show($"Wyjście {bus} zgłosiło błąd:\n{error}\n\nVAR Mixer sprawdzi dostępne urządzenie zapasowe.", "Diagnostyka audio", MessageBoxButton.OK, MessageBoxImage.Warning);
        }), DispatcherPriority.Background);
    }

    private void ShowDiagnosticsDialog()
    {
        var body = new StackPanel { Margin = new Thickness(16) };
        body.Children.Add(new TextBlock { Text = "Stan silnika audio", FontSize = 16, FontWeight = FontWeights.Bold, Margin = new Thickness(0, 0, 0, 12) });
        var latency = _router.BufferSize * 1000d / _router.SampleRate;
        string asioDrivers; try { var drivers = AsioOut.GetDriverNames(); asioDrivers = drivers.Length == 0 ? "brak wykrytych sterowników ASIO" : string.Join(", ", drivers); } catch (Exception ex) { asioDrivers = "błąd odczytu ASIO: " + ex.Message; }
        var ksDevices = KernelStreamingAudio.GetDevices();
        var ksProbe = KernelStreamingProbe.IsAvailable(out var ksDetail);
        var ksAvailable = ksDevices.Count > 0;
        if (!ksAvailable && ksProbe) ksDetail = "Interfejs systemowy odpowiada, ale PortAudio nie wykrył urządzenia WDM-KS.";
        body.Children.Add(new TextBlock { Text = $"Tryb: {(_router.WasapiExclusive ? "WASAPI Exclusive (WDM)" : "WASAPI Shared (WDM)")} + ASIO per wyjście\nFormat wewnętrzny: {_router.SampleRate / 1000d:0.#} kHz / 32-bit float\nBufor: {_router.BufferSize} próbek (~{latency:0.#} ms)\nObciążenie VAR Mixer: {_cpuUsage:0.0}%\nWejścia przechwycone: {_captureEndpoints.Count}\nWyjścia wykryte: {_renderEndpoints.Count}\nSterowniki ASIO: {asioDrivers}\nUrządzenia WDM-KS: {ksDevices.Count}\nKernel Streaming: {(ksAvailable ? "wykryty (sonda ksuser.dll)" : "niedostępny")}\nSzczegóły KS: {ksDetail}", TextWrapping = TextWrapping.Wrap });
        body.Children.Add(new TextBlock { Text = "Stan urządzeń jest odświeżany przyciskiem „↻ Urządzenia”. Po błędzie wyjścia program próbuje wskazać pierwsze dostępne urządzenie renderujące.", Foreground = Brush("#9BA5B4"), TextWrapping = TextWrapping.Wrap, Margin = new Thickness(0, 12, 0, 0) });
        body.Children.Add(new TextBox { Text = string.Join(Environment.NewLine, DiagnosticLog.Snapshot()), IsReadOnly = true, AcceptsReturn = true, TextWrapping = TextWrapping.Wrap, Height = 130, Margin = new Thickness(0, 12, 0, 0), Background = Brush("#101216"), Foreground = Brush("#D7E1EC"), BorderBrush = Brush("#303743") });
        var latencyResult = new TextBlock { Text = "Cykl A1: nie wykonano", Foreground = Brush("#9EF8C1"), TextWrapping = TextWrapping.Wrap, Margin = new Thickness(0, 8, 0, 0) }; body.Children.Add(latencyResult);
        var latencyButton = Button("Zmierz cykl i stabilność A1"); latencyButton.Margin = new Thickness(0, 6, 0, 0); latencyButton.Click += async (_, _) => await MeasureOutputCycle(latencyResult); body.Children.Add(latencyButton);
        body.Children.Add(new TextBlock { Text = "Pomiar korzysta z już otwartego A1, nie odtwarza sygnału i działa również w trybie Exclusive. Pokazuje rytm dostarczania bloków przez silnik, a nie pełne opóźnienie akustyczne urządzenia.", Foreground = Brush("#9BA5B4"), TextWrapping = TextWrapping.Wrap, Margin = new Thickness(0, 5, 0, 0) });

        var longTestStatus = new TextBlock { Foreground = Brush("#9EF8C1"), TextWrapping = TextWrapping.Wrap, Margin = new Thickness(0, 14, 0, 0) };
        void RefreshLongTestStatus() => longTestStatus.Text = _longAudioTestWriter is null
            ? (_longAudioTestPath is null ? "Długi test: zatrzymany" : "Długi test zakończony. Plik: " + _longAudioTestPath)
            : $"Długi test trwa od {(DateTime.UtcNow - _longAudioTestStartedUtc):hh\\:mm\\:ss}. Co 5 s zapisywane są kolejki, braki próbek i przerwy wyjść.\n{_longAudioTestPath}";
        RefreshLongTestStatus(); body.Children.Add(longTestStatus);
        var longTestButton = Button(_longAudioTestWriter is null ? "Rozpocznij długi test (CSV)" : "Zatrzymaj długi test"); longTestButton.Margin = new Thickness(0, 6, 0, 0);
        longTestButton.Click += (_, _) =>
        {
            if (_longAudioTestWriter is null) StartLongAudioTest(); else StopLongAudioTest();
            longTestButton.Content = _longAudioTestWriter is null ? "Rozpocznij długi test (CSV)" : "Zatrzymaj długi test";
            RefreshLongTestStatus();
        };
        body.Children.Add(longTestButton);
        body.Children.Add(new TextBlock { Text = "Sposób użycia: uruchom test, oglądaj film lub graj przez 30–60 minut, potem wróć tutaj i zatrzymaj test. Plik CSV pokaże, czy kolejka lub przerwy narastały z czasem.", Foreground = Brush("#9BA5B4"), TextWrapping = TextWrapping.Wrap, Margin = new Thickness(0, 5, 0, 0) });
        var openLog = Button("Otwórz folder diagnostyki"); openLog.Margin = new Thickness(0, 6, 0, 0); openLog.Click += (_, _) => OpenLongAudioTestFolder(); body.Children.Add(openLog);
        var clear = Button("Kasuj znaczniki CLIP"); clear.Margin = new Thickness(0, 12, 0, 0); clear.Click += (_, _) => { foreach (var bus in new[] { "A1", "A2", "A3", "A4", "A5", "B1", "B2", "B3" }) _router.ClearOutputClip(bus); }; body.Children.Add(clear);
        var dialog = new Window { Title = "Diagnostyka audio — VAR Mixer", Content = new ScrollViewer { Content = body, VerticalScrollBarVisibility = ScrollBarVisibility.Auto }, Width = 540, Height = Math.Min(760, SystemParameters.WorkArea.Height - 80), ResizeMode = ResizeMode.CanResize, WindowStartupLocation = WindowStartupLocation.CenterOwner, Owner = this, Background = Brush("#191D23"), Foreground = Brush("#EEF1F5") };
        var close = Button("Zamknij"); close.HorizontalAlignment = HorizontalAlignment.Right; close.Margin = new Thickness(0, 16, 0, 0); close.Click += (_, _) => dialog.Close(); body.Children.Add(close);
        dialog.ShowDialog();
    }

    private async Task MeasureOutputCycle(TextBlock result)
    {
        if (!_outputViews.TryGetValue("A1", out var view) || view.Device.SelectedItem is not AudioEndpoint)
        { result.Text = "Cykl A1: wybierz urządzenie A1."; return; }
        result.Text = "Pomiar cyklu A1 trwa…";
        try
        {
            var measurement = await _router.MeasureOutputCycleAsync("A1");
            result.Text = measurement is null
                ? "A1 nie dostarczył bloków w ciągu 3 sekund. Sprawdź urządzenie i stan silnika."
                : $"Cykl A1 — mediana: {measurement.Value.MedianPeriodMilliseconds:0.0} ms, P95: {measurement.Value.P95PeriodMilliseconds:0.0} ms, maksimum: {measurement.Value.MaximumPeriodMilliseconds:0.0} ms ({measurement.Value.Samples} próbek).";
            DiagnosticLog.Add(result.Text);
        }
        catch (Exception ex) { result.Text = "Pomiar cyklu nieudany: " + ex.Message; DiagnosticLog.Add(result.Text); }
    }

    private void StartLongAudioTest()
    {
        if (_longAudioTestWriter is not null) return;
        try
        {
            var folder = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.MyDocuments), "VAR Mixer", "Diagnostyka");
            Directory.CreateDirectory(folder);
            _longAudioTestPath = Path.Combine(folder, $"VAR-Mixer-test-{DateTime.Now:yyyyMMdd-HHmmss}.csv");
            _longAudioTestWriter = new StreamWriter(_longAudioTestPath, false, new UTF8Encoding(true)) { AutoFlush = true };
            _longAudioTestWriter.WriteLine("czas;sekundy;typ;kanal_lub_bus;trasa;aktualna_kolejka_ms;maks_kolejka_ms;braki_bufora;odrzucone_ramki;korekta_zegara_usuniete_ramki;korekta_zegara_dodane_ramki;maks_przerwa_wejscia_ms;sredni_okres_wejscia_ms;zapisy_lub_callbacki;maks_przerwa_wyjscia_ms;cpu_proc;tryb;bufor_probki");
            _longAudioTestStartedUtc = DateTime.UtcNow;
            _router.ResetRuntimeDiagnostics();
            WriteLongAudioTestSample();
            _longAudioTestTimer.Start();
            DiagnosticLog.Add("Rozpoczęto długi test audio: " + _longAudioTestPath);
        }
        catch (Exception ex) { StopLongAudioTest(); MessageBox.Show("Nie można rozpocząć testu:\n" + ex.Message, "Diagnostyka audio", MessageBoxButton.OK, MessageBoxImage.Error); }
    }

    private void WriteLongAudioTestSample()
    {
        var writer = _longAudioTestWriter;
        if (writer is null) return;
        try
        {
            var elapsed = (DateTime.UtcNow - _longAudioTestStartedUtc).TotalSeconds;
            var timestamp = DateTime.Now.ToString("yyyy-MM-dd HH:mm:ss.fff", CultureInfo.InvariantCulture);
            var mode = _router.WasapiExclusive ? "Exclusive" : "Shared";
            foreach (var item in _router.GetQueueDiagnostics())
            {
                writer.WriteLine(string.Join(";", timestamp, F(elapsed), "kolejka", Csv(DescribeDiagnosticChannel(item.ChannelId)), item.Bus, F(item.CurrentQueueMilliseconds), F(item.MaximumQueueMilliseconds), item.Underflows, item.DroppedFrames, item.ClockFramesRemoved, item.ClockFramesInserted, F(item.MaximumCaptureGapMilliseconds), F(item.AverageCapturePeriodMilliseconds), item.Writes, "", F(_cpuUsage), mode, _router.BufferSize));
            }
            foreach (var item in _router.GetOutputDiagnostics())
            {
                writer.WriteLine(string.Join(";", timestamp, F(elapsed), "wyjscie", item.Bus, "", "", "", "", "", "", "", "", "", item.Callbacks, F(item.MaximumCallbackGapMilliseconds), F(_cpuUsage), mode, _router.BufferSize));
            }
        }
        catch (Exception ex) { DiagnosticLog.Add("Błąd zapisu długiego testu: " + ex.Message); StopLongAudioTest(); }
    }

    private void StopLongAudioTest()
    {
        _longAudioTestTimer.Stop();
        var writer = _longAudioTestWriter;
        _longAudioTestWriter = null;
        if (writer is null) return;
        try { WriteLongAudioTestSample(); writer.Flush(); writer.Dispose(); } catch { writer.Dispose(); }
        DiagnosticLog.Add("Zakończono długi test audio: " + _longAudioTestPath);
    }
    private void OpenLongAudioTestFolder()
    {
        var folder = _longAudioTestPath is null ? Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.MyDocuments), "VAR Mixer", "Diagnostyka") : Path.GetDirectoryName(_longAudioTestPath)!;
        Directory.CreateDirectory(folder);
        try { System.Diagnostics.Process.Start(new System.Diagnostics.ProcessStartInfo(folder) { UseShellExecute = true }); } catch (Exception ex) { MessageBox.Show(ex.Message, "Diagnostyka audio"); }
    }
    private string DescribeDiagnosticChannel(string id)
    {
        var hardware = _channelViews.FirstOrDefault(channel => channel.Id == id);
        if (hardware is not null) return hardware.ToSettings().Name;
        var key = id.StartsWith("virtual-", StringComparison.OrdinalIgnoreCase) ? id[8..] : id;
        return _virtualCards.TryGetValue(key, out var card) ? card.InputName : id;
    }
    private static string F(double value) => value.ToString("0.###", CultureInfo.InvariantCulture);
    private static string Csv(string value) => value.Contains(';') || value.Contains('"') ? "\"" + value.Replace("\"", "\"\"") + "\"" : value;

    private async Task MeasureMicrophoneRoundTrip(ComboBox source, TextBlock result)
    {
        if (source.SelectedItem is not AudioEndpoint input || !_outputViews.TryGetValue("A1", out var view) || view.Device.SelectedItem is not AudioEndpoint output)
        { result.Text = "Pełne opóźnienie: wybierz mikrofon oraz urządzenie A1."; return; }
        if (output.Id.StartsWith("asio:", StringComparison.OrdinalIgnoreCase) || output.Id.StartsWith("ks:", StringComparison.OrdinalIgnoreCase))
        { result.Text = "Pełny pomiar wymaga wyjścia WASAPI; dla ASIO/WDM-KS dostępny jest pomiar bufora."; return; }
        result.Text = "Pełny pomiar trwa… usłyszysz krótki sygnał testowy.";
        try
        {
            using var enumerator = new MMDeviceEnumerator();
            using var device = enumerator.GetDevice(output.Id);
            var detected = new TaskCompletionSource<double>(TaskCreationOptions.RunContinuationsAsynchronously);
            var clock = new System.Diagnostics.Stopwatch();
            var baseline = 0f;
            var armed = false;
            using var capture = _audio.StartCapture(input, (left, right) =>
            {
                var level = Math.Max(left, right);
                if (!Volatile.Read(ref armed)) { Volatile.Write(ref baseline, Math.Max(Volatile.Read(ref baseline), level)); return; }
                var threshold = Math.Max(.025f, Volatile.Read(ref baseline) * 1.35f + .01f);
                if (clock.ElapsedMilliseconds > 20 && level > threshold) detected.TrySetResult(clock.Elapsed.TotalMilliseconds);
            });
            await Task.Delay(120);
            Volatile.Write(ref armed, true);
            var generator = new SignalGenerator(_router.SampleRate, 2) { Gain = .55, Frequency = 900, Type = SignalGeneratorType.Sin }.Take(TimeSpan.FromMilliseconds(90));
            using var outputPlayer = new WasapiOut(device, AudioClientShareMode.Shared, false, 50);
            outputPlayer.Init(generator); clock.Restart(); outputPlayer.Play();
            var completed = await Task.WhenAny(detected.Task, Task.Delay(1800)); outputPlayer.Stop();
            result.Text = completed == detected.Task ? $"Pełne opóźnienie toru: {detected.Task.Result:0.0} ms" : "Nie wykryto sygnału w mikrofonie. Sprawdź odsłuch i poziom wejścia.";
        }
        catch (Exception ex) { result.Text = "Pomiar pełnego toru nieudany: " + ex.Message; }
    }

    private void HandleMixerHotkeys(object sender, KeyEventArgs e)
    {
        if ((Keyboard.Modifiers & ModifierKeys.Control) == 0 || (Keyboard.Modifiers & ModifierKeys.Shift) == 0) return;
        if (e.Key == Key.M)
        {
            var shouldMute = _channelViews.Any(x => !x.IsMuted);
            foreach (var channel in _channelViews) channel.SetMuted(shouldMute);
            e.Handled = true;
        }
        else if (e.Key == Key.R) { ToggleRecording(); e.Handled = true; }
        else if (e.Key == Key.D) { ShowDiagnosticsDialog(); e.Handled = true; }
    }

    private void RegisterGlobalHotkeys()
    {
        _hotkeySource = HwndSource.FromHwnd(new WindowInteropHelper(this).Handle);
        _hotkeySource?.AddHook(GlobalHotkeyHook);
        if (_hotkeySource is null) return;
        RegisterHotKey(_hotkeySource.Handle, HotkeyMute, ModControl | ModShift, VkM);
        RegisterHotKey(_hotkeySource.Handle, HotkeyRecord, ModControl | ModShift, VkR);
        RegisterHotKey(_hotkeySource.Handle, HotkeyDiagnostics, ModControl | ModShift, VkD);
    }
    private IntPtr GlobalHotkeyHook(IntPtr hwnd, int msg, IntPtr wParam, IntPtr lParam, ref bool handled)
    {
        if (msg == 0x0312)
        {
            var id = wParam.ToInt32();
            if (id == HotkeyMute) { var mute = _channelViews.Any(x => !x.IsMuted); foreach (var channel in _channelViews) channel.SetMuted(mute); }
            else if (id == HotkeyRecord) ToggleRecording();
            else if (id == HotkeyDiagnostics) ShowDiagnosticsDialog();
            handled = true;
        }
        return IntPtr.Zero;
    }

    private void ShowMicrophoneTestDialog()
    {
        var body = new StackPanel { Margin = new Thickness(16) };
        body.Children.Add(new TextBlock { Text = "Test mikrofonu", FontSize = 16, FontWeight = FontWeights.Bold });
        body.Children.Add(new TextBlock { Text = "Mów normalnie przez kilka sekund. Zielony poziom jest bezpieczny, żółty oznacza wysoki sygnał, a czerwony — clipping.", Foreground = Brush("#9BA5B4"), TextWrapping = TextWrapping.Wrap, Margin = new Thickness(0, 8, 0, 10) });
        var source = Select(); source.Items.Clear(); foreach (var endpoint in _captureEndpoints) source.Items.Add(endpoint); if (source.Items.Count > 0) source.SelectedIndex = 0; body.Children.Add(source);
        var meter = new ProgressBar { Minimum = 0, Maximum = 1, Height = 18, Margin = new Thickness(0, 12, 0, 0), Foreground = Brush("#48E890") }; body.Children.Add(meter);
        var level = new TextBlock { Text = "Poziom: −∞ dBFS", Margin = new Thickness(0, 5, 0, 0) }; body.Children.Add(level);
        var channels = new TextBlock { Text = "L: −∞ dBFS   R: −∞ dBFS", Foreground = Brush("#9BA5B4") }; body.Children.Add(channels);
        var noise = new TextBlock { Text = "Szum tła: brak pomiaru", Foreground = Brush("#9BA5B4") }; body.Children.Add(noise);
        var inputLatency = new TextBlock { Text = "Opóźnienie wejścia: brak pomiaru", Foreground = Brush("#9BA5B4") }; body.Children.Add(inputLatency);
        var quality = new TextBlock { Text = "Ocena jakości: brak pomiaru", Foreground = Brush("#9EF8C1"), Margin = new Thickness(0, 4, 0, 0) }; body.Children.Add(quality);
        var result = new TextBlock { Text = "Gotowy do testu", Foreground = Brush("#9EF8C1"), Margin = new Thickness(0, 6, 0, 0) }; body.Children.Add(result);
        var roundTrip = new TextBlock { Text = "Pełne opóźnienie toru: nie wykonano", Foreground = Brush("#9BA5B4"), Margin = new Thickness(0, 6, 0, 0), TextWrapping = TextWrapping.Wrap }; body.Children.Add(roundTrip);
        var start = Button("Rozpocznij test"); start.Margin = new Thickness(0, 12, 0, 0); body.Children.Add(start);
        AudioCaptureSession? session = null; float peak = 0, leftPeak = 0, rightPeak = 0, noisePeak = 0; string? recordingPath = null; var captureClock = new System.Diagnostics.Stopwatch(); double firstCallbackMs = -1; var timer = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(50) };
        start.Click += (_, _) =>
        {
            if (session is not null) { session.StopRecording(); session.Dispose(); session = null; timer.Stop(); start.Content = "Rozpocznij test"; result.Text = peak > .98f ? "Wykryto clipping — zmniejsz poziom wejścia." : $"Test zakończony. Próbka: {recordingPath}"; result.Foreground = peak > .98f ? Brush("#F66D69") : Brush("#9EF8C1"); return; }
            if (source.SelectedItem is not AudioEndpoint endpoint) { result.Text = "Wybierz urządzenie wejściowe."; return; }
            try { peak = leftPeak = rightPeak = noisePeak = 0; firstCallbackMs = -1; recordingPath = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.MyMusic), "VAR-Mixer", $"MicTest_{DateTime.Now:yyyy-MM-dd_HH-mm-ss}.wav"); captureClock.Restart(); session = _audio.StartCapture(endpoint, (left, right) => { if (firstCallbackMs < 0) firstCallbackMs = captureClock.Elapsed.TotalMilliseconds; peak = Math.Max(peak, Math.Max(left, right)); leftPeak = Math.Max(leftPeak, left); rightPeak = Math.Max(rightPeak, right); var n = Math.Max(left, right); if (n < .08f) noisePeak = Math.Max(noisePeak, n); }); session.StartRecording(recordingPath); timer.Start(); start.Content = "Zatrzymaj test"; result.Text = "Test trwa… nagrywany jest plik próbny."; }
            catch (Exception ex) { result.Text = "Nie można otworzyć mikrofonu: " + ex.Message; result.Foreground = Brush("#F66D69"); }
        };
        var playback = Button("Odtwórz ostatnią próbkę"); playback.Margin = new Thickness(0, 6, 0, 0); playback.Click += (_, _) =>
        {
            try
            {
                if (string.IsNullOrWhiteSpace(recordingPath) || !File.Exists(recordingPath)) { result.Text = "Najpierw wykonaj test mikrofonu."; return; }
                System.Diagnostics.Process.Start(new System.Diagnostics.ProcessStartInfo(recordingPath) { UseShellExecute = true });
            }
            catch (Exception ex) { result.Text = "Nie można odtworzyć próbki: " + ex.Message; }
        };
        body.Children.Add(playback);
        var roundTripButton = Button("Zmierz pełne opóźnienie toru"); roundTripButton.Margin = new Thickness(0, 6, 0, 0); roundTripButton.Click += async (_, _) => await MeasureMicrophoneRoundTrip(source, roundTrip); body.Children.Add(roundTripButton);
        timer.Tick += (_, _) => { var value = Math.Clamp(peak, 0, 1); meter.Value = value; level.Text = value <= .001 ? "Poziom: −∞ dBFS" : $"Poziom: {20 * Math.Log10(value):0.0} dBFS"; channels.Text = $"L: {(leftPeak <= .001 ? "−∞" : (20 * Math.Log10(leftPeak)).ToString("0.0"))} dBFS   R: {(rightPeak <= .001 ? "−∞" : (20 * Math.Log10(rightPeak)).ToString("0.0"))} dBFS"; noise.Text = noisePeak <= .001 ? "Szum tła: bardzo niski" : $"Szum tła: {20 * Math.Log10(noisePeak):0.0} dBFS"; inputLatency.Text = firstCallbackMs < 0 ? "Opóźnienie wejścia: oczekiwanie na próbki…" : $"Opóźnienie wejścia: ~{firstCallbackMs:0.0} ms (pierwszy bufor)"; var snr = noisePeak > .0001f && peak > .0001f ? 20 * Math.Log10(peak / noisePeak) : 60; var balance = Math.Abs(leftPeak - rightPeak) / Math.Max(.001f, Math.Max(leftPeak, rightPeak)); var score = 100 - (value >= .98 ? 35 : 0) - Math.Clamp((35 - snr) * 1.2, 0, 35) - Math.Clamp(balance * 20, 0, 15) - (firstCallbackMs > 100 ? 10 : 0); quality.Text = $"Ocena jakości: {Math.Clamp(score, 0, 100):0}/100 (SNR {snr:0} dB)"; meter.Foreground = value >= .98 ? Brush("#F66D69") : value >= .7 ? Brush("#F2CF58") : Brush("#48E890"); peak *= .92f; };
        var close = Button("Zamknij"); close.HorizontalAlignment = HorizontalAlignment.Right; close.Margin = new Thickness(0, 14, 0, 0); close.Click += (_, _) => ((Window)body.Parent!).Close(); body.Children.Add(close);
        var dialog = new Window { Title = "Test mikrofonu — VAR Mixer", Content = body, Width = 460, SizeToContent = SizeToContent.Height, ResizeMode = ResizeMode.NoResize, WindowStartupLocation = WindowStartupLocation.CenterOwner, Owner = this, Background = Brush("#191D23"), Foreground = Brush("#EEF1F5") };
        dialog.Closed += (_, _) => { timer.Stop(); session?.Dispose(); };
        dialog.ShowDialog();
    }

    private void ShowAudioSettingsDialog()
    {
        var body = new StackPanel { Margin = new Thickness(16) };
        body.Children.Add(new TextBlock { Text = "Ustawienia silnika audio", FontSize = 16, FontWeight = FontWeights.Bold });
        body.Children.Add(new TextBlock { Text = "Mniejszy bufor daje mniejsze opóźnienie, ale może zwiększyć ryzyko trzasków.", Foreground = Brush("#9BA5B4"), TextWrapping = TextWrapping.Wrap, Margin = new Thickness(0, 8, 0, 4) });
        var backend = Select("WDM/WASAPI Shared", "WDM/WASAPI Exclusive"); backend.SelectedIndex = _router.WasapiExclusive ? 1 : 0; body.Children.Add(backend);
        var rate = Select("48 kHz (zalecane)", "44,1 kHz");
        rate.SelectedIndex = _router.SampleRate == 44100 ? 1 : 0;
        body.Children.Add(rate);
        var selector = Select("128 próbek", "256 próbek (zalecane)", "512 próbek", "1024 próbki");
        selector.SelectedIndex = _router.BufferSize switch { 128 => 0, 512 => 2, 1024 => 3, _ => 1 };
        body.Children.Add(selector);
        var latency = new TextBlock { Foreground = Brush("#9EF8C1"), Margin = new Thickness(0, 8, 0, 0) };
        void UpdateLatency() { var samples = new[] { 128, 256, 512, 1024 }[selector.SelectedIndex]; var sampleRate = rate.SelectedIndex == 1 ? 44100 : 48000; var exclusive = backend.SelectedIndex == 1; latency.Text = $"Blok silnika: {samples * 1000d / sampleRate:0.#} ms\nDocelowy bufor WASAPI: {AudioRouter.WasapiLatencyMilliseconds(samples, sampleRate, exclusive)} ms" + (exclusive ? $" (wyjście fizyczne)\nWirtualne kable: {AudioRouter.WasapiLatencyMilliseconds(samples, sampleRate, true, false)} ms, tryb zgodności" : ""); }
        backend.SelectionChanged += (_, _) => UpdateLatency();
        rate.SelectionChanged += (_, _) => UpdateLatency();
        selector.SelectionChanged += (_, _) => UpdateLatency(); UpdateLatency(); body.Children.Add(latency);
        var buttons = new StackPanel { Orientation = Orientation.Horizontal, HorizontalAlignment = HorizontalAlignment.Right, Margin = new Thickness(0, 16, 0, 0) };
        var apply = Button("Zastosuj"); var cancel = Button("Anuluj"); cancel.Margin = new Thickness(8, 0, 0, 0);
        apply.Click += (_, _) => { var samples = new[] { 128, 256, 512, 1024 }[selector.SelectedIndex]; var sampleRate = rate.SelectedIndex == 1 ? 44100 : 48000; _router.SetBufferSize(samples); _router.SetWasapiExclusive(backend.SelectedIndex == 1); _settings.BufferSize = samples; _settings.SampleRate = sampleRate; _settings.WasapiExclusive = backend.SelectedIndex == 1; _engineStatus.Text = $"●  Silnik: {_router.SampleRate / 1000d:0.#} kHz / {samples} próbek"; _engineStatus.Foreground = Brush("#48E890"); SaveSettings(); ((Window)body.Parent!).Close(); MessageBox.Show("Tryb wyjścia zostanie zastosowany po ponownym uruchomieniu VAR Mixer.", "Ustawienia audio", MessageBoxButton.OK, MessageBoxImage.Information); };
        cancel.Click += (_, _) => ((Window)body.Parent!).Close(); buttons.Children.Add(apply); buttons.Children.Add(cancel); body.Children.Add(buttons);
        new Window { Title = "Ustawienia audio — VAR Mixer", Content = body, Width = 430, SizeToContent = SizeToContent.Height, ResizeMode = ResizeMode.NoResize, WindowStartupLocation = WindowStartupLocation.CenterOwner, Owner = this, Background = Brush("#191D23"), Foreground = Brush("#EEF1F5") }.ShowDialog();
    }

    private void AddOutput(string bus, string name)
    {
        var saved = _settings.Buses.FirstOrDefault(x => x.Bus == bus);
        var panel = new OutputStrip(bus, saved?.Name ?? name, saved?.Gain ?? 0);
        panel.Delay.Value = Math.Clamp(saved?.DelayMs ?? 0, 0, 1000);
        var nameBox = panel.NameBox;
        var device = panel.Device;
        _router.SetOutputGain(bus, (float)panel.Fader.Value);
        _router.SetOutputDelay(bus, (int)panel.Delay.Value);
        foreach (var endpoint in _renderEndpoints) device.Items.Add(endpoint);
        device.Items.Add("Nieprzypisane");
        foreach (var endpoint in _renderEndpoints) panel.Fallback.Items.Add(endpoint);
        panel.Fallback.Items.Add("Brak urządzenia zapasowego");
        device.SelectionChanged += (_, _) =>
        {
            if (!_router.TrySetOutputDevice(bus, device.SelectedItem as AudioEndpoint, out var error))
                MessageBox.Show($"Nie można otworzyć wyjścia {bus}. Poprzednia konfiguracja pozostaje aktywna.\n\n{error}", "PulseRoute");
            SaveSettings();
        };
        nameBox.LostFocus += (_, _) => SaveSettings();
        _outputControls.Add((bus, nameBox, device, panel.Fallback));
        if (saved?.DeviceId is not null)
            device.SelectedItem = device.Items.OfType<AudioEndpoint>().FirstOrDefault(x => x.Id == saved.DeviceId);
        if (saved?.FallbackDeviceId is not null) panel.Fallback.SelectedItem = panel.Fallback.Items.OfType<AudioEndpoint>().FirstOrDefault(x => x.Id == saved.FallbackDeviceId);
        else panel.Fallback.SelectedIndex = panel.Fallback.Items.Count - 1;
        panel.Fader.ValueChanged += (_, _) => { _router.SetOutputGain(bus, (float)panel.Fader.Value); SaveSettings(); };
        panel.Delay.ValueChanged += (_, _) => { _router.SetOutputDelay(bus, (int)panel.Delay.Value); SaveSettings(); };
        _outputViews[bus] = panel;
        Grid.SetColumn(panel, 0);
        Grid.SetRow(panel, int.Parse(bus[1..]) - 1 + (bus.StartsWith("B") ? 5 : 0));
        panel.Margin = new Thickness(0, 0, 6, 6);
        _outputs.Children.Add(panel);
    }

    private UIElement RecorderCard()
    {
        var p = new StackPanel();
        var header = new DockPanel(); _recorderClock.FontSize = 18; _recorderClock.Margin = new Thickness(0, 0, 0, 4); DockPanel.SetDock(_recorderClock, Dock.Right); header.Children.Add(_recorderClock); header.Children.Add(GraphiteIcons.Label("record", "Rejestrator", "#FFAD35", 22)); p.Children.Add(header);
        var sourceRow = new DockPanel(); _record.Width = 85; _record.Margin = new Thickness(6, 0, 0, 0); _record.Height = 30; DockPanel.SetDock(_record, Dock.Right); sourceRow.Children.Add(_record); var sourceLabel = new TextBlock { Text = "Źródło:", Width = 74, VerticalAlignment = VerticalAlignment.Center }; DockPanel.SetDock(sourceLabel, Dock.Left); sourceRow.Children.Add(sourceLabel); MidnightControls.LightCombo(_recordSource); sourceRow.Children.Add(_recordSource); p.Children.Add(sourceRow);
        var buses = new WrapPanel { Margin = new Thickness(0, 9, 0, 0) };
        buses.Children.Add(new TextBlock { Text = "Magistrale:", Width = 74, VerticalAlignment = VerticalAlignment.Center });
        foreach (var bus in new[] { "A1", "A2", "A3", "A4", "A5", "B1", "B2", "B3" })
        {
            var b = Button(bus); b.Width = 40; b.Height = 26; b.Margin = new Thickness(0, 0, 4, 5);
            _recordButtons[bus] = b;
            b.Click += (_, _) => { if (!_recordBuses.Add(bus)) _recordBuses.Remove(bus); SetButtonActive(b, _recordBuses.Contains(bus)); };
            buses.Children.Add(b);
        }
        p.Children.Add(buses);
        _record.Click += (_, _) => ToggleRecording(); p.Children.Add(_recorderState); return new Border { Background = Brush("#191D23"), BorderBrush = Brush("#303743"), BorderThickness = new Thickness(1), CornerRadius = new CornerRadius(8), Padding = new Thickness(10), Margin = new Thickness(0,0,0,8), Child = p };
    }
    private UIElement VirtualInputsCard()
    {
        var p = new StackPanel();
        p.Children.Add(new TextBlock { Text = "Wejścia lokalne oraz zdalne kanały Audio over Network.", TextWrapping = TextWrapping.Wrap, Foreground = Brush("#9BA5B4"), Margin = new Thickness(0, 0, 0, 7) });
        var tabs = MixerLayout.CreateVirtualTabs(_virtualInputs, _remoteVirtualInputs); p.Children.Add(tabs);
        return Card("Wirtualne wejścia", p);
    }
    private async void RefreshVirtualInputs(bool showProgress)
    {
        if (_scanning || _exiting) return;
        _scanning = true;
        if (showProgress)
        {
            if (!_virtualInputs.Children.Contains(_virtualStatus)) _virtualInputs.Children.Insert(0, _virtualStatus);
            _virtualStatus.Text = "Skanowanie wirtualnych wejść…";
        }
        try
        {
            var snapshot = await Task.Run(() =>
            {
                using var service = new AudioService();
                return (Inputs: service.GetVirtualInputEndpoints(), Sessions: service.GetVirtualInputSessions());
            });
            if (_exiting) return;
            await Dispatcher.InvokeAsync(() => ApplyVirtualSnapshot(snapshot));
        }
        catch (Exception ex)
        {
            System.Diagnostics.Trace.WriteLine(ex);
            if (showProgress)
            {
                _virtualStatus.Text = "Nie udało się sprawdzić wirtualnych wejść.\n\nSprawdź instalację VB-CABLE/Voicemeeter i kliknij „↻ Urządzenia”.";
                if (!_virtualInputs.Children.Contains(_virtualStatus)) _virtualInputs.Children.Insert(0, _virtualStatus);
            }
        }
        finally { _scanning = false; }
    }

    private void ApplyVirtualSnapshot((IReadOnlyList<AudioEndpoint> Inputs, IReadOnlyList<VirtualInputSession> Sessions) snapshot)
    {
        var sessions = snapshot.Sessions.GroupBy(x => x.InputName).ToDictionary(x => x.Key, x => x.Select(y => y.Application).Distinct().ToArray());
        var present = snapshot.Inputs.Select(x => x.Id).ToHashSet();
        foreach (var id in _virtualEndpoints.Keys.Where(x => !present.Contains(x)).ToArray())
        {
            _virtualEndpoints.Remove(id); _systemVolumes.Remove(id);
        }
        if (snapshot.Inputs.Count == 0 && _aonVirtualInputs.Count == 0)
        {
            foreach (var card in _virtualCards.Values) _virtualInputs.Children.Remove(card);
            _virtualCards.Clear();
            if (!_virtualInputs.Children.Contains(_virtualStatus)) _virtualInputs.Children.Insert(0, _virtualStatus);
            SetNoVirtualInputsMessage();
            return;
        }
        _virtualInputs.Children.Remove(_virtualStatus);
        foreach (var id in _virtualCards.Keys.Where(x => !_aonVirtualInputs.Contains(x) && !present.Contains(x)).ToArray())
        {
            var card = _virtualCards[id];
            if (card.IsMouseCaptureWithin) continue;
            _virtualInputs.Children.Remove(card); _virtualCards.Remove(id);
        }
        foreach (var input in snapshot.Inputs)
        {
            _virtualEndpoints[input.Id] = input;
            if (!_virtualCards.TryGetValue(input.Id, out var card))
            {
                card = new VirtualInputCard(input.Name, _virtualGains.GetValueOrDefault(input.Id));
                card.SetMuted(_virtualMuted.GetValueOrDefault(input.Id)); card.MuteChanged += muted => SetVirtualMute(input.Id, muted);
                card.GainChanged += gain => { _virtualGains[input.Id] = gain; _router.SetGain("virtual-" + input.Id, gain); SaveSettings(); };
                    card.PositionChanged += (x, _) => _router.SetPan("virtual-" + input.Id, x * 2f - 1f);
                foreach (var pair in card.RouteButtons)
                {
                    var bus = pair.Key; var button = pair.Value;
                    SetButtonActive(button, _virtualRoutes.TryGetValue(input.Id, out var active) && active.Contains(bus));
                    button.Click += (_, _) => ToggleVirtualRoute(input, bus, button);
                }
                _virtualCards[input.Id] = card; _virtualInputs.Children.Add(card);
            }
            card.SetApplications(sessions.GetValueOrDefault(input.Name) ?? Array.Empty<string>());
        }
    }

    private void AddAonVirtualInput(string id, string name)
    {
        if (_aonVirtualInputs.Contains(id)) return;
        _aonVirtualInputs.Add(id);
        var card = new VirtualInputCard(name, _virtualGains.GetValueOrDefault(id));
        card.SetMuted(_virtualMuted.GetValueOrDefault(id)); card.MuteChanged += muted => SetVirtualMute(id, muted); _router.SetMuted(id, _virtualMuted.GetValueOrDefault(id));
        card.SetApplications(new[] { "Audio over Network" });
        card.GainChanged += gain => { _virtualGains[id] = gain; _router.SetGain(id, gain); SaveSettings(); };
        card.PositionChanged += (x, _) => _router.SetPan(id, x * 2f - 1f);
        foreach (var pair in card.RouteButtons)
        {
            var bus = pair.Key; var button = pair.Value;
            SetButtonActive(button, _virtualRoutes.TryGetValue(id, out var active) && active.Contains(bus));
            button.Click += (_, _) =>
            {
                if (!_virtualRoutes.TryGetValue(id, out var routes)) _virtualRoutes[id] = routes = [];
                var enabled = !routes.Contains(bus); if (enabled) routes.Add(bus); else routes.Remove(bus);
                _router.SetRoute(id, bus, enabled); SetButtonActive(button, enabled); SaveSettings();
            };
        }
        _virtualCards[id] = card; _virtualInputs.Children.Remove(_virtualStatus); _remoteVirtualInputs.Children.Add(card);
    }

    private void RemoveAonVirtualInput(string id)
    {
        if (!_aonVirtualInputs.Remove(id)) return;
        if (_virtualCards.Remove(id, out var card)) { _virtualInputs.Children.Remove(card); _remoteVirtualInputs.Children.Remove(card); }
        _virtualRoutes.Remove(id); _virtualGains.Remove(id); _systemVolumes.Remove(id);
    }

    private async void PollSystemVolumes()
    {
        if (_volumePolling || _exiting || _virtualEndpoints.Count == 0) return;
        _volumePolling = true;
        try
        {
            var configuredMasterId = _outputViews.TryGetValue("A1", out var masterView)
                ? (masterView.Device.SelectedItem as AudioEndpoint)?.Id
                : null;
            var masterScalar = await Task.Run(() => ReadWindowsMasterVolume(configuredMasterId));
            if (masterScalar is float masterValue && masterView is not null)
            {
                if (_lastWindowsVolume is null || Math.Abs(_lastWindowsVolume.Value - masterValue) >= .005f)
                {
                    _lastWindowsVolume = masterValue;
                    var db = masterValue <= .0001f ? -60 : (float)(20 * Math.Log10(masterValue));
                    masterView.Fader.Value = Math.Clamp(db, -60, 12);
                    _router.SetOutputGain("A1", db);
                }
            }
            var endpoints = _virtualEndpoints.Values.ToArray();
            var levels = await Task.Run(() =>
            {
                using var service = new AudioService();
                return endpoints.Select(endpoint => (endpoint.Id, Scalar: service.GetEndpointVolumeScalar(endpoint))).ToArray();
            });
            if (_exiting) return;
            foreach (var item in levels)
            {
                if (item.Scalar is not float scalar) continue;
                scalar = Math.Clamp(scalar, 0, 1);
                if (!_systemVolumes.TryGetValue(item.Id, out var previous))
                {
                    _systemVolumes[item.Id] = scalar;
                    continue;
                }
                if (Math.Abs(previous - scalar) < 0.005f) continue;
                _systemVolumes[item.Id] = scalar;
                var decibels = scalar <= 0.0001f ? -60f : (float)(20 * Math.Log10(scalar));
                if (_virtualCards.TryGetValue(item.Id, out var card)) card.SetSystemGain(decibels);
                _virtualGains[item.Id] = decibels;
                _router.SetGain("virtual-" + item.Id, decibels);
                SaveSettings();
            }
        }
        catch (Exception ex) { System.Diagnostics.Trace.WriteLine(ex); }
        finally { _volumePolling = false; }
    }

    private static float? ReadWindowsMasterVolume(string? configuredId)
    {
        try
        {
            if (string.IsNullOrWhiteSpace(configuredId)) return null;
            using var enumerator = new MMDeviceEnumerator();
            using var defaultDevice = enumerator.GetDefaultAudioEndpoint(DataFlow.Render, Role.Multimedia);
            if (configuredId != defaultDevice.ID) return null;
            var scalar = Math.Clamp(defaultDevice.AudioEndpointVolume.MasterVolumeLevelScalar, 0, 1);
            return scalar;
        }
        catch { return null; }
    }

    private void SetNoVirtualInputsMessage()
    {
        _virtualStatus.Text = "";
        _virtualStatus.Inlines.Clear();
        _virtualStatus.Inlines.Add(new Run("Brak wykrytych wirtualnych wejść.\n\nZainstaluj VB-CABLE (Virtual Audio Device) "));
        var link = new Hyperlink(new Run("https://vb-audio.com/Cable/"))
        {
            NavigateUri = new Uri("https://vb-audio.com/Cable/")
        };
        link.RequestNavigate += (_, e) =>
        {
            try { System.Diagnostics.Process.Start(new System.Diagnostics.ProcessStartInfo(e.Uri.AbsoluteUri) { UseShellExecute = true }); }
            catch (Exception ex) { System.Diagnostics.Trace.WriteLine(ex); }
            e.Handled = true;
        };
        _virtualStatus.Inlines.Add(link);
        _virtualStatus.Inlines.Add(new Run(" a następnie kliknij „↻ Urządzenia”."));
    }
    private void ToggleVirtualRoute(AudioEndpoint input, string bus, Button button)
    {
        if (!_virtualRoutes.TryGetValue(input.Id, out var routes)) _virtualRoutes[input.Id] = routes = [];
        var enabled = !routes.Contains(bus);
        if (enabled)
        {
            try
            {
                if (!_virtualCaptures.TryGetValue(input.Id, out var capture))
                {
                    var id = "virtual-" + input.Id;
                    capture = _audio.StartCapture(input, (_, _) => { }, (data, count, _) => _router.Submit(id, data, count));
                    _virtualCaptures[input.Id] = capture;
                    _router.ConfigureChannel(id, capture.WaveFormat);
                    _router.SetGain(id, _virtualGains.GetValueOrDefault(input.Id));
                    _router.SetMuted(id, _virtualMuted.GetValueOrDefault(input.Id));
                }
                routes.Add(bus); _router.SetRoute("virtual-" + input.Id, bus, true);
            }
            catch (Exception ex) { MessageBox.Show($"Nie można przekierować {input.Name}:\n{ex.Message}", "PulseRoute"); return; }
        }
        else
        {
            routes.Remove(bus); _router.SetRoute("virtual-" + input.Id, bus, false);
            if (routes.Count == 0 && _virtualCaptures.Remove(input.Id, out var capture)) { capture.Dispose(); _router.RemoveChannel("virtual-" + input.Id); }
        }
        SetButtonActive(button, enabled);
        SaveSettings();
    }
    private void RestoreVirtualRoutes()
    {
        IReadOnlyList<AudioEndpoint> inputs;
        try { inputs = _audio.GetVirtualInputEndpoints(); }
        catch (Exception ex) { System.Diagnostics.Trace.WriteLine(ex); return; }
        foreach (var input in inputs)
        {
            if (!_virtualRoutes.TryGetValue(input.Id, out var routes) || routes.Count == 0) continue;
            try
            {
                var id = "virtual-" + input.Id;
                var capture = _audio.StartCapture(input, (_, _) => { }, (data, count, _) => _router.Submit(id, data, count));
                _virtualCaptures[input.Id] = capture; _router.ConfigureChannel(id, capture.WaveFormat);
                _router.SetGain(id, _virtualGains.GetValueOrDefault(input.Id));
                _router.SetMuted(id, _virtualMuted.GetValueOrDefault(input.Id));
                foreach (var route in routes) _router.SetRoute(id, route, true);
            }
            catch { /* Device might be unavailable during startup; user can enable it later. */ }
        }
    }

    private UIElement QuickActions()
    {
        var p = new StackPanel(); var mute = Button("Wycisz wszystko"); mute.Click += (_, _) => _channelViews.ForEach(x => x.SetMuted(true)); p.Children.Add(mute);
        var routing = Button("Otwórz macierz routingu"); routing.Margin = new Thickness(0, 8, 0, 0); routing.Click += (_, _) => MessageBox.Show("Macierz routingu zostanie podłączona do silnika audio w kolejnym kroku.", "PulseRoute"); p.Children.Add(routing);
        return Card("Szybkie akcje", p);
    }

    private void ToggleRecording(bool interactive = true)
    {
        if (!_recording)
        {
            try
            {
                var folder = Environment.GetEnvironmentVariable("VAR_MIXER_RECORD_DIR") ?? Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.MyMusic), "PulseRoute");
                Directory.CreateDirectory(folder);
                var path = Path.Combine(folder, $"PulseRoute_{DateTime.Now:yyyy-MM-dd_HH-mm-ss}.wav");
                if (_recordBuses.Count > 0)
                {
                    if (!_router.StartBusRecording(path, _recordBuses, out var error))
                    {
                        if (!interactive) throw new InvalidOperationException(error ?? "Nie można rozpocząć nagrywania busów."); MessageBox.Show(error ?? "Nie można rozpocząć nagrywania busów.", "PulseRoute"); return;
                    }
                    _recorderState.Text = $"Nagrywanie busów: {string.Join(", ", _recordBuses)}\n{path}";
                }
                else
                {
                    if (_recordSource.SelectedItem is not AudioEndpoint endpoint)
                    {
                        if (!interactive) throw new InvalidOperationException("Wybierz co najmniej jeden bus rekordera."); MessageBox.Show("Wybierz bus A/B albo źródło nagrania z listy.", "PulseRoute"); return;
                    }
                    _recorderSession = _audio.StartCapture(endpoint, (_, _) => { });
                    _recorderSession.StartRecording(path);
                    _recorderState.Text = $"Nagrywanie WAV: {path}";
                }
            }
            catch (Exception ex) { if (!interactive) throw; MessageBox.Show($"Nie można rozpocząć nagrywania:\n{ex.Message}", "PulseRoute"); return; }
        }
        else { _router.StopBusRecording(); _recorderSession?.Dispose(); _recorderSession = null; }
        _recording = !_recording;
        if (_recording) { _recordingStartedUtc = DateTime.UtcNow; _recorderClock.Text = "00:00:00"; }
        _record.Content = _recording ? "■ STOP" : "● REC";
        _record.Background = _recording ? Brush("#8C3543") : Brush("#502B30");
        _record.Foreground = _recording ? Brush("#FF8092") : Foreground;
        if (!_recording) _recorderState.Text = "Nagranie zostało zapisane.";
    }

    private void CreateTray()
    {
        var trayIcon = System.Drawing.Icon.ExtractAssociatedIcon(Environment.ProcessPath ?? "");
        _tray = new Forms.NotifyIcon { Text = "VAR Mixer — VirtualAudioRoute Mixer", Icon = trayIcon ?? System.Drawing.SystemIcons.Application, Visible = true };
        var menu = new Forms.ContextMenuStrip();
        menu.Items.Add("Otwórz mikser", null, (_, _) => ShowWindow());
        menu.Items.Add("Wycisz wszystko", null, (_, _) => Dispatcher.Invoke(() => _channelViews.ForEach(c => c.SetMuted(true))));
        menu.Items.Add("Restart silnika audio", null, (_, _) => { });
        menu.Items.Add("Zakończ", null, async (_, _) => await ExitApplication());
        _tray.ContextMenuStrip = menu; _tray.DoubleClick += (_, _) => ShowWindow();
    }
    private void SaveSettings()
    {
        if (_initializing || _exiting) return;
        _saveTimer.Stop(); _saveTimer.Start();
    }
    private async Task ExitApplication()
    {
        if (_exiting) return;
        _exiting = true; IsEnabled = false;
        _saveTimer.Stop(); _sessionTimer.Stop(); _meterTimer.Stop(); _volumeTimer.Stop(); StopLongAudioTest();
        StopPhoneRemote();
        await _settingsStore.SaveAsync(CreateSnapshot());
        foreach (var strip in _channelViews) strip.StopCapture();
        foreach (var capture in _virtualCaptures.Values) capture.Dispose();
        _recorderSession?.Dispose(); _router.Dispose(); _audio.Dispose();
        if (_tray is not null) { _tray.Visible = false; _tray.Dispose(); }
        _controlServer?.Dispose(); _controlServer = null;
        if (_hotkeySource is not null)
        {
            UnregisterHotKey(_hotkeySource.Handle, HotkeyMute); UnregisterHotKey(_hotkeySource.Handle, HotkeyRecord); UnregisterHotKey(_hotkeySource.Handle, HotkeyDiagnostics);
            _hotkeySource.RemoveHook(GlobalHotkeyHook); _hotkeySource = null;
        }
        _shutdownCompleted = true; Application.Current.Shutdown();
    }
    private AppSettings CreateSnapshot()
    {
        var snapshot = new AppSettings { Theme = _theme.Clone(), Autostart = _settings.Autostart, StartInTray = _settings.StartInTray, InterfaceScalePercent = _settings.InterfaceScalePercent, BufferSize = _router.BufferSize, SampleRate = _settings.SampleRate, AutoDucker = _settings.AutoDucker, AutoDuckerAmount = _settings.AutoDuckerAmount, WasapiExclusive = _router.WasapiExclusive, VirtualMuted = new(_virtualMuted) };
        foreach (var channel in _channelViews) snapshot.Channels.Add(channel.ToSettings());
        foreach (var output in _outputControls)
            snapshot.Buses.Add(new BusSettings { Bus = output.Bus, Name = output.Name.Text, DeviceId = (output.Device.SelectedItem as AudioEndpoint)?.Id, FallbackDeviceId = (_outputViews[output.Bus].Fallback.SelectedItem as AudioEndpoint)?.Id, Gain = (float)_outputViews[output.Bus].Fader.Value, DelayMs = (int)_outputViews[output.Bus].Delay.Value });
        foreach (var item in _virtualRoutes) snapshot.VirtualRoutes[item.Key] = item.Value.ToList();
        foreach (var item in _virtualGains) snapshot.VirtualGains[item.Key] = item.Value;
        return snapshot;
    }
    private void ShowWindow() { Dispatcher.Invoke(() => { Show(); WindowState = WindowState.Normal; Activate(); }); }
    private static Border Card(string title, UIElement child) => new() { Background = Brush("#191D23"), BorderBrush = Brush("#303743"), BorderThickness = new Thickness(1), CornerRadius = new CornerRadius(9), Padding = new Thickness(14), Margin = new Thickness(0, 0, 0, 14), Child = new StackPanel { Children = { new TextBlock { Text = title, FontWeight = FontWeights.SemiBold, Margin = new Thickness(0, 0, 0, 10) }, child } } };
    internal static Button Button(string caption) => new() { Content = caption, HorizontalContentAlignment = HorizontalAlignment.Center, VerticalContentAlignment = VerticalAlignment.Center, Padding = new Thickness(10, 6, 10, 6), Background = Brush("#252B34"), Foreground = Brush("#EEF1F5"), BorderBrush = Brush("#3A4350"), Template = RoundedButtonTemplate() };
    private static ControlTemplate RoundedButtonTemplate()
    {
        var border = new FrameworkElementFactory(typeof(Border));
        border.SetValue(Border.CornerRadiusProperty, new CornerRadius(6));
        border.SetBinding(Border.BackgroundProperty, new Binding("Background") { RelativeSource = new RelativeSource(RelativeSourceMode.TemplatedParent) });
        border.SetBinding(Border.BorderBrushProperty, new Binding("BorderBrush") { RelativeSource = new RelativeSource(RelativeSourceMode.TemplatedParent) });
        border.SetBinding(Border.BorderThicknessProperty, new Binding("BorderThickness") { RelativeSource = new RelativeSource(RelativeSourceMode.TemplatedParent) });
        var presenter = new FrameworkElementFactory(typeof(ContentPresenter));
        presenter.SetBinding(ContentPresenter.ContentProperty, new Binding("Content") { RelativeSource = new RelativeSource(RelativeSourceMode.TemplatedParent) });
        presenter.SetBinding(ContentPresenter.ContentTemplateProperty, new Binding("ContentTemplate") { RelativeSource = new RelativeSource(RelativeSourceMode.TemplatedParent) });
        presenter.SetValue(ContentPresenter.MarginProperty, new Thickness(6, 3, 6, 3));
        presenter.SetBinding(ContentPresenter.HorizontalAlignmentProperty, new Binding("HorizontalContentAlignment") { RelativeSource = new RelativeSource(RelativeSourceMode.TemplatedParent) });
        presenter.SetValue(ContentPresenter.VerticalAlignmentProperty, VerticalAlignment.Center);
        border.AppendChild(presenter); return new ControlTemplate(typeof(Button)) { VisualTree = border };
    }
    internal static void SetButtonActive(Button button, bool active)
    {
        var activeColor = (Color)ColorConverter.ConvertFromString(CurrentTheme.ActiveButton);
        var darkColor = (Color)ColorConverter.ConvertFromString(CurrentTheme.ActiveButtonDark);
        button.Background = active ? new LinearGradientBrush(activeColor, darkColor, 90) : Brush("#252B34");
        button.Foreground = active ? Brush(CurrentTheme.ActiveText) : Brush("#EEF1F5");
        button.BorderBrush = active ? Brush(CurrentTheme.MeterColor) : Brush("#3A4350");
        button.BorderThickness = new Thickness(1);
        // Do not move active buttons upward: the top border/glow must remain visible.
        button.RenderTransform = Transform.Identity;
        button.Effect = active ? new DropShadowEffect { Color = (Color)ColorConverter.ConvertFromString(CurrentTheme.MeterColor), BlurRadius = 5, ShadowDepth = 0, Opacity = .45 } : null;
    }
    internal static ComboBox Select(params string[] values)
    {
        var itemStyle = new Style(typeof(ComboBoxItem));
        itemStyle.Setters.Add(new Setter(ComboBoxItem.ForegroundProperty, Brush(CurrentTheme.ComboListText)));
        itemStyle.Setters.Add(new Setter(ComboBoxItem.BackgroundProperty, Brush(CurrentTheme.ComboListBackground)));
        var c = new ComboBox { Margin = new Thickness(0, 8, 0, 0), Background = Brush(CurrentTheme.ComboBackground), Foreground = Brush(CurrentTheme.ComboText), ItemContainerStyle = itemStyle };
        MidnightControls.ConfigureCombo(c);
        foreach (var x in values) c.Items.Add(x); c.SelectedIndex = 0; return c;
    }
    internal static SolidColorBrush Brush(string hex)
    {
        var mapped = hex.ToUpperInvariant() switch
        {
            "#101216" => CurrentTheme.WindowBackground, "#15191F" => CurrentTheme.HeaderBackground, "#191D23" => CurrentTheme.PanelBackground,
            "#252B34" => CurrentTheme.ButtonBackground, "#3A4350" => CurrentTheme.ButtonBorder, "#303743" => CurrentTheme.PanelBorder,
            "#EEF1F5" => CurrentTheme.TextColor, "#9BA5B4" => CurrentTheme.SecondaryText, "#39D8FF" => CurrentTheme.AccentColor,
            "#48E890" => CurrentTheme.MeterColor, "#8DFFB8" => CurrentTheme.ActiveText, "#F7F7F7" => CurrentTheme.ComboBackground,
            "#1E2D39" or "#202A34" or "#263440" => CurrentTheme.PanelBackground,
            "#425D70" or "#3E6175" or "#6687A4" => CurrentTheme.PanelBorder,
            "#FF6F52" or "#7FE8FF" or "#83E7FF" => CurrentTheme.AccentColor,
            _ => hex
        };
        return new SolidColorBrush((Color)ColorConverter.ConvertFromString(mapped));
    }
}

public sealed class ChannelStrip : Border
{
    private readonly ChannelConsole _console;
    private readonly Button _mute = MainWindow.Button("M");
    private readonly AudioService _audio;
    private readonly AudioRouter _router;
    private readonly string _id;
    private readonly HashSet<string> _routes = [];
    private readonly TextBox _nameBox;
    private readonly ComboBox _source;
    private readonly Action _changed;
    private float _gain = -12;
    private float _compressor, _gate, _denoiser, _reverb, _fx, _delay, _pan;
    private float _eqBass, _eqMid, _eqTreble;
    private float _eqBassFrequency = 120, _eqMidFrequency = 1000, _eqTrebleFrequency = 8000, _eqQ = .8f;
    private bool _mono;
    private float _stereoWidth = 100;
    private bool _swapChannels;
    private bool _notch50, _notch60;
    private bool _echoCancellation;
    private bool _voiceFxEnabled;
    private string _voiceFxPreset = "Naturalny";
    private float _voiceFxDepth, _voiceFxMix = 60;
    private float _voiceFxRate = 100, _voiceFxTone = 50;
    private float _voiceFxPitch, _voiceFxFormant;
    private string? _vst3Path;
    private CheckBox? _voiceToggle;
    private Button? _stereoButton;
    private Button? _monoButton;
    private ComboBox? _voicePresetBox;
    private bool _muted;
    private bool _solo;
    private AudioCaptureSession? _session;
    private float _meterLeft, _meterRight;
    private string? _sourceId;
    private int _sourceFlow;
    public bool IsLive => _session is not null;
    public bool IsMuted => _muted;
    public string Id => _id;
    public void SetRemoteGain(float gain) => _console.Fader.Value = Math.Clamp(gain, -60, 12);
    public void SetRemoteRoute(string bus, bool enabled) => _console.SetRoute(bus, enabled);

    public ChannelStrip(string id, int number, AudioService audio, AudioRouter router, IEnumerable<AudioEndpoint> captureEndpoints, IEnumerable<AudioEndpoint> renderEndpoints, ChannelSettings? saved, Action changed, Action remove)
    {
        _id = id; _audio = audio; _router = router; _changed = changed;
        _gain = saved?.Gain ?? -12;
        _muted = saved?.Muted ?? false;
        _voiceFxEnabled = saved?.VoiceFxEnabled ?? false;
        _voiceFxPreset = saved?.VoiceFxPreset is { Length: > 0 } preset ? preset : "Naturalny";
        _voiceFxDepth = saved?.VoiceFxDepth ?? 0;
        _voiceFxMix = saved?.VoiceFxMix ?? 60;
        _voiceFxRate = saved?.VoiceFxRate ?? 100;
        _voiceFxTone = saved?.VoiceFxTone ?? 50;
        _voiceFxPitch = saved?.VoiceFxPitch ?? 0;
        _voiceFxFormant = saved?.VoiceFxFormant ?? 0;
        _eqBass = saved?.EqBass ?? 0; _eqMid = saved?.EqMid ?? 0; _eqTreble = saved?.EqTreble ?? 0;
        _eqBassFrequency = saved?.EqBassFrequency ?? 120; _eqMidFrequency = saved?.EqMidFrequency ?? 1000; _eqTrebleFrequency = saved?.EqTrebleFrequency ?? 8000; _eqQ = saved?.EqQ ?? .8f;
        _mono = saved?.Mono ?? false;
        _stereoWidth = saved?.StereoWidth ?? 100;
        _swapChannels = saved?.SwapChannels ?? false;
        _notch50 = saved?.Notch50Hz ?? false; _notch60 = saved?.Notch60Hz ?? false;
        _echoCancellation = saved?.EchoCancellation ?? false;
        _vst3Path = saved?.Vst3Path;
        if (saved is not null) foreach (var route in saved.Routes) _routes.Add(route);
        Width = 154; VerticalAlignment = VerticalAlignment.Top; Background = MainWindow.Brush("#191D23"); BorderBrush = MainWindow.Brush("#303743"); BorderThickness = new Thickness(1); CornerRadius = new CornerRadius(9); Margin = new Thickness(2); Padding = new Thickness(5);
        if (number == 1) BorderBrush = MainWindow.Brush("#FFAD35");
        PreviewMouseDown += (_, _) =>
        {
            if (Parent is Panel parent)
                foreach (var strip in parent.Children.OfType<ChannelStrip>()) strip.BorderBrush = MainWindow.Brush("#303743");
            BorderBrush = MainWindow.Brush("#FFAD35");
        };
        var p = new StackPanel { HorizontalAlignment = HorizontalAlignment.Stretch };
        var channelHeading = new DockPanel { Margin = new Thickness(3, 0, 3, 6) };
        var channelMenu = MainWindow.Button("•••"); channelMenu.Width = 26; channelMenu.Height = 19; channelMenu.Background = Brushes.Transparent; channelMenu.BorderBrush = Brushes.Transparent;
        channelMenu.Click += (_, _) => { var menu = new ContextMenu(); var rename = new MenuItem { Header = "Zmień nazwę" }; rename.Click += (_, _) => { _nameBox!.Focus(); _nameBox.SelectAll(); }; var delete = new MenuItem { Header = "Usuń kanał" }; delete.Click += (_, _) => remove(); menu.Items.Add(rename); menu.Items.Add(delete); menu.PlacementTarget = channelMenu; menu.IsOpen = true; };
        DockPanel.SetDock(channelMenu, Dock.Right); channelHeading.Children.Add(channelMenu);
        channelHeading.Children.Add(new TextBlock { Text = $"KANAŁ {number}", FontSize = 11, FontWeight = FontWeights.Bold, VerticalAlignment = VerticalAlignment.Center }); p.Children.Add(channelHeading);
        var nameField = new DockPanel { Background = MainWindow.Brush("#D0D0D0"), Margin = new Thickness(0, 0, 0, 4) };
        var pencil = GraphiteIcons.Create("edit", "#30343A", 13); pencil.Margin = new Thickness(4); DockPanel.SetDock(pencil, Dock.Right); nameField.Children.Add(pencil);
        _nameBox = new TextBox { Text = saved?.Name ?? $"KANAŁ {number}", FontSize = 11, FontWeight = FontWeights.SemiBold, TextAlignment = TextAlignment.Left, Background = Brushes.Transparent, Foreground = MainWindow.Brush("#111318"), BorderThickness = new Thickness(0), Padding = new Thickness(5, 3, 0, 3) }; _nameBox.LostFocus += (_, _) => _changed(); nameField.Children.Add(_nameBox); p.Children.Add(nameField);
        _source = MainWindow.Select("Wybierz źródło…"); _source.Margin = new Thickness(0, 0, 0, 5); _source.FontSize = 10;
        foreach (var endpoint in captureEndpoints) _source.Items.Add(endpoint);
        foreach (var endpoint in renderEndpoints) _source.Items.Add(new AudioEndpoint(endpoint.Id, $"Loopback: {endpoint.Name}", DataFlow.Render));
        _source.SelectionChanged += (_, _) => { var selected = _source.SelectedItem as AudioEndpoint; if (selected is not null) { _sourceId = selected.Id; _sourceFlow = (int)selected.Flow; SetSourceAvailability(true); } SelectSource(selected); _changed(); };
        p.Children.Add(_source);
        p.Children.Add(EffectsPanel());
        var controls = new WrapPanel { HorizontalAlignment = HorizontalAlignment.Center, Margin = new Thickness(0, 10, 0, 0) };
        _mute.Width = 34; _mute.ToolTip = "M — wycisz / przywróć dźwięk kanału"; _mute.Click += (_, _) => SetMuted(!_muted); controls.Children.Add(_mute); SetMuted(_muted);
        var solo = MainWindow.Button("Solo"); solo.Width = 42; solo.ToolTip = "Solo — odsłuch tylko zaznaczonych kanałów"; solo.Click += (_, _) => { _solo = !_solo; _router.SetSolo(_id, _solo); MainWindow.SetButtonActive(solo, _solo); _changed(); }; controls.Children.Add(solo);
        var close = MainWindow.Button("×"); close.Width = 34; close.ToolTip = "Usuń ten kanał"; close.Click += (_, _) => remove(); controls.Children.Add(close); p.Children.Add(controls);
        var mono = _monoButton = MainWindow.Button("Mono"); mono.Width = 48; mono.ToolTip = "Mono — zsumuj kanał lewy i prawy"; MainWindow.SetButtonActive(mono, _mono); mono.Click += (_, _) => ToggleStereoMode(); controls.Children.Insert(2, mono);
        var swap = MainWindow.Button("L/R"); swap.Width = 40; swap.ToolTip = "L/R — odwróć kanał lewy i prawy"; MainWindow.SetButtonActive(swap, _swapChannels); swap.Click += (_, _) => { _swapChannels = !_swapChannels; _router.SetSwapChannels(_id, _swapChannels); MainWindow.SetButtonActive(swap, _swapChannels); _changed(); }; controls.Children.Insert(3, swap);
        p.Children.Remove(controls);
        _console = new ChannelConsole(_gain, _routes) { Margin = new Thickness(0, 6, 0, 0) };
        _console.GainChanged += value => { _gain = value; _router.SetGain(_id, value); _changed(); };
        _console.RouteChanged += (route, enabled) =>
        {
            if (enabled) _routes.Add(route); else _routes.Remove(route);
            _router.SetRoute(_id, route, enabled); _changed();
        };
        var layout = new Grid { MinHeight = 370 };
        layout.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        layout.RowDefinitions.Add(new RowDefinition { Height = new GridLength(1, GridUnitType.Star), MinHeight = 206 });
        layout.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        layout.Children.Add(p);
        Grid.SetRow(_console, 1); layout.Children.Add(_console);
        Grid.SetRow(controls, 2); layout.Children.Add(controls);
        Child = layout;
        _sourceId = saved?.SourceId; _sourceFlow = saved?.SourceFlow ?? 0;
        if (_sourceId is not null)
            _source.SelectedItem = _source.Items.OfType<AudioEndpoint>().FirstOrDefault(x => x.Id == _sourceId && (int)x.Flow == (saved?.SourceFlow ?? 0));
        SetSourceAvailability(_source.SelectedItem is AudioEndpoint);
    }
    private void SetSourceAvailability(bool available)
    {
        var missing = !available && !string.IsNullOrWhiteSpace(_sourceId);
        _nameBox.Foreground = missing ? MainWindow.Brush("#A92531") : MainWindow.Brush("#111318");
        _nameBox.ToolTip = missing ? "Źródło audio jest odłączone lub niedostępne." : "Nazwa kanału";
    }
    public void RefreshEndpoints(IEnumerable<AudioEndpoint> captureEndpoints, IEnumerable<AudioEndpoint> renderEndpoints)
    {
        var preferred = _sourceId ?? (_source.SelectedItem as AudioEndpoint)?.Id;
        _source.Items.Clear();
        foreach (var endpoint in captureEndpoints) _source.Items.Add(endpoint);
        foreach (var endpoint in renderEndpoints) _source.Items.Add(new AudioEndpoint(endpoint.Id, $"Loopback: {endpoint.Name}", DataFlow.Render));
        var restored = preferred is null ? null : _source.Items.OfType<AudioEndpoint>().FirstOrDefault(x => x.Id == preferred);
        if (restored is not null)
        {
            _source.SelectedItem = restored;
            SetSourceAvailability(true);
            return;
        }
        _sourceId = preferred;
        SetSourceAvailability(false);
        StopCapture();
        _source.SelectedIndex = -1;
        _meterLeft = _meterRight = 0;
    }
    private void SelectSource(AudioEndpoint? endpoint)
    {
        StopCapture();
        if (endpoint is null) return;
        _sourceId = endpoint.Id; _sourceFlow = (int)endpoint.Flow;
        SetSourceAvailability(true);
        try
        {
            _session = _audio.StartCapture(endpoint, (left, right) => { Volatile.Write(ref _meterLeft, left); Volatile.Write(ref _meterRight, right); }, (data, count, format) => _router.Submit(_id, data, count));
            _router.ConfigureChannel(_id, _session.WaveFormat);
            _router.SetGain(_id, _gain);
            _router.SetMuted(_id, _muted);
            _router.SetSolo(_id, _solo);
            UpdateDsp();
            foreach (var route in _routes) _router.SetRoute(_id, route, true);
        }
        catch (Exception ex)
        {
            SetSourceAvailability(false);
            MessageBox.Show($"Nie można otworzyć źródła audio:\n{ex.Message}", "PulseRoute");
        }
    }
    private UIElement EffectsPanel()
    {
        var p = new StackPanel { Margin = new Thickness(0, 10, 0, 0) };
        var intellipan = new SpatialPadControl("VOICE", "Color", "Lo", "Hi", 108, 66)
        {
            HorizontalAlignment = HorizontalAlignment.Center,
            ToolTip = "Intellipan — przeciągnij kropkę: poziomo panorama, pionowo FX/jasność"
        };
        intellipan.PositionChanged += (x, y) => { _pan = x * 2f - 1f; _fx = (1f - y) * 100f; UpdateDsp(); };
        p.Children.Add(intellipan);
        var dynamics = new WrapPanel { HorizontalAlignment = HorizontalAlignment.Center, Margin = new Thickness(0, 0, 0, 3) };
        dynamics.Children.Add(Dial("Comp.", 0, 100, 10, value => { _compressor = value; UpdateDsp(); }, "%"));
        dynamics.Children.Add(Dial("Gate", 0, 100, 10, value => { _gate = value; UpdateDsp(); }, "%"));
        dynamics.Children.Add(Dial("Denoiser", 0, 100, 10, value => { _denoiser = value; UpdateDsp(); }, "%"));
        p.Children.Add(dynamics);
        var effects = new WrapPanel { HorizontalAlignment = HorizontalAlignment.Center };
        effects.Children.Add(Dial("Reverb", 0, 100, 10, value => { _reverb = value; UpdateDsp(); }, "%"));
        effects.Children.Add(Dial("FX", 0, 100, 10, value => { _fx = value; UpdateDsp(); }, "%"));
        effects.Children.Add(Dial("Delay", 0, 100, 10, value => { _delay = value; UpdateDsp(); }, "%"));
        p.Children.Add(effects);
        var eq = new WrapPanel { HorizontalAlignment = HorizontalAlignment.Center, Margin = new Thickness(0, 2, 0, 0), ToolTip = "EQ 3-pasmowy: regulacja basu, środka i sopranu" };
        eq.Children.Add(Dial("Bass", -12, 12, 1, value => { _eqBass = value; UpdateDsp(); }, " dB"));
        eq.Children.Add(Dial("Mid", -12, 12, 1, value => { _eqMid = value; UpdateDsp(); }, " dB"));
        eq.Children.Add(Dial("Treble", -12, 12, 1, value => { _eqTreble = value; UpdateDsp(); }, " dB"));
        p.Children.Add(eq);
        var eqAdvanced = MainWindow.Button("EQ zaawansowany…"); eqAdvanced.FontSize = 9; eqAdvanced.Height = 22; eqAdvanced.Margin = new Thickness(0, 2, 0, 0); eqAdvanced.Click += (_, _) => ShowEqDialog(); p.Children.Add(eqAdvanced);
        var width = new StackPanel { Orientation = Orientation.Horizontal, HorizontalAlignment = HorizontalAlignment.Center, Margin = new Thickness(0, 4, 0, 4) };
        var stereo = _stereoButton = MainWindow.Button("Stereo"); stereo.Height = 22; stereo.Width = 78; stereo.ToolTip = "Kliknij, aby przełączyć Mono / Stereo. Prawy przycisk: szerokość stereo.";
        MainWindow.SetButtonActive(stereo, !_mono);
        stereo.Click += (_, _) => ToggleStereoMode();
        var stereoSlider = new Slider { Minimum = 0, Maximum = 200, Value = _stereoWidth, Width = 145, TickFrequency = 10, IsMoveToPointEnabled = true };
        stereoSlider.ValueChanged += (_, _) => { _stereoWidth = (float)stereoSlider.Value; UpdateDsp(); _changed(); };
        var stereoMenu = new ContextMenu(); stereoMenu.Items.Add(new MenuItem { Header = stereoSlider, StaysOpenOnClick = true }); stereo.ContextMenu = stereoMenu;
        width.Children.Add(stereo);
        p.Children.Add(width);
        var notch = new WrapPanel { HorizontalAlignment = HorizontalAlignment.Center, Margin = new Thickness(0, 2, 0, 0) };
        var n50 = MainWindow.Button("50 Hz"); n50.Width = 48; n50.ToolTip = "Notch 50 Hz — usuń przydźwięk sieciowy"; MainWindow.SetButtonActive(n50, _notch50); n50.Click += (_, _) => { _notch50 = !_notch50; _router.SetNotches(_id, _notch50, _notch60); MainWindow.SetButtonActive(n50, _notch50); _changed(); };
        var n60 = MainWindow.Button("60 Hz"); n60.Width = 48; n60.ToolTip = "Notch 60 Hz — usuń przydźwięk sieciowy"; MainWindow.SetButtonActive(n60, _notch60); n60.Click += (_, _) => { _notch60 = !_notch60; _router.SetNotches(_id, _notch50, _notch60); MainWindow.SetButtonActive(n60, _notch60); _changed(); };
        var aec = MainWindow.Button("AEC"); aec.Width = 44; aec.ToolTip = "AEC — aktywna redukcja echa z wyjść VAR Mixer"; MainWindow.SetButtonActive(aec, _echoCancellation); aec.Click += (_, _) => { _echoCancellation = !_echoCancellation; _router.SetEchoCancellation(_id, _echoCancellation); MainWindow.SetButtonActive(aec, _echoCancellation); _changed(); };
        notch.Children.Add(n50); notch.Children.Add(n60); notch.Children.Add(aec); p.Children.Add(notch);
        p.Children.Add(VoiceFxPanel());
        return p;
    }
    private UIElement VoiceFxPanel()
    {
        var panel = new Border { BorderBrush = MainWindow.Brush("#303743"), BorderThickness = new Thickness(1), CornerRadius = new CornerRadius(5), Padding = new Thickness(4), Margin = new Thickness(0, 5, 0, 0), ToolTip = "Modulator głosu działa na tym kanale przed wysłaniem do A1–B3" };
        var stack = new StackPanel();
        var title = new TextBlock { Text = "VOICE FX", FontSize = 8, Foreground = MainWindow.Brush("#39D8FF"), FontWeight = FontWeights.Bold };
        var row = new Grid { Width = 140 };
        row.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(48) });
        row.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(92) });
        _voiceToggle = new CheckBox { Content = "Włącz", IsChecked = _voiceFxEnabled, FontSize = 9, Foreground = MainWindow.Brush("#EEF1F5"), VerticalAlignment = VerticalAlignment.Center, ToolTip = "Włącz modulowanie głosu" };
        _voiceToggle.Checked += (_, _) => { _voiceFxEnabled = true; UpdateDsp(); _changed(); };
        _voiceToggle.Unchecked += (_, _) => { _voiceFxEnabled = false; UpdateDsp(); _changed(); };
        _voicePresetBox = MainWindow.Select("Naturalny", "Robot", "Radio", "Demon", "Alien"); _voicePresetBox.Width = 90; _voicePresetBox.Margin = new Thickness(0); _voicePresetBox.SelectedItem = _voiceFxPreset; _voicePresetBox.SelectionChanged += (_, _) => { _voiceFxPreset = _voicePresetBox.SelectedItem?.ToString() ?? "Naturalny"; UpdateDsp(); _changed(); };
        Grid.SetColumn(_voiceToggle, 0); Grid.SetColumn(_voicePresetBox, 1); row.Children.Add(_voiceToggle); row.Children.Add(_voicePresetBox); stack.Children.Add(title); stack.Children.Add(row);
        var edit = MainWindow.Button("Edytuj…"); edit.Height = 22; edit.FontSize = 9; edit.Margin = new Thickness(0, 3, 0, 0); edit.Click += (_, _) => ShowVoiceFxDialog();
        stack.Children.Add(edit); panel.Child = stack; return panel;
    }
    private void ShowEqDialog()
    {
        var body = new StackPanel { Margin = new Thickness(16) };
        body.Children.Add(new TextBlock { Text = "EQ parametryczny", FontWeight = FontWeights.Bold, Foreground = MainWindow.Brush("#39D8FF") });
        body.Children.Add(new TextBlock { Text = "Ustaw częstotliwość środkową pasm oraz dobroć Q.", Foreground = MainWindow.Brush("#9BA5B4"), Margin = new Thickness(0, 6, 0, 8) });
        DialogSlider(body, "Bass — częstotliwość (Hz)", 20, 500, _eqBassFrequency, v => { _eqBassFrequency = v; UpdateDsp(); });
        DialogSlider(body, "Mid — częstotliwość (Hz)", 100, 8000, _eqMidFrequency, v => { _eqMidFrequency = v; UpdateDsp(); });
        DialogSlider(body, "Treble — częstotliwość (Hz)", 1000, 18000, _eqTrebleFrequency, v => { _eqTrebleFrequency = v; UpdateDsp(); });
        DialogSlider(body, "Q — szerokość pasma", .2, 5, _eqQ, v => { _eqQ = v; UpdateDsp(); });
        var close = MainWindow.Button("Zamknij"); close.HorizontalAlignment = HorizontalAlignment.Right; close.Margin = new Thickness(0, 14, 0, 0); Window? dialog = null; close.Click += (_, _) => dialog?.Close(); body.Children.Add(close);
        dialog = new Window { Title = "EQ parametryczny — VAR Mixer", Content = body, Width = 420, SizeToContent = SizeToContent.Height, ResizeMode = ResizeMode.NoResize, WindowStartupLocation = WindowStartupLocation.CenterOwner, Owner = Window.GetWindow(this), Background = MainWindow.Brush("#191D23"), Foreground = MainWindow.Brush("#EEF1F5") };
        dialog.ShowDialog(); _changed();
    }
    private void ShowVoiceFxDialog()
    {
        var body = new StackPanel { Margin = new Thickness(16) };
        body.Children.Add(new TextBlock { Text = "VOICE FX — ustawienia zaawansowane", FontWeight = FontWeights.Bold, Foreground = MainWindow.Brush("#39D8FF"), Margin = new Thickness(0, 0, 0, 12) });
        var info = new TextBlock { Text = "Ustawienia działają tylko na bieżącym kanale i są zapisywane razem z konfiguracją.", TextWrapping = TextWrapping.Wrap, Foreground = MainWindow.Brush("#9BA5B4"), Margin = new Thickness(0, 0, 0, 10) }; body.Children.Add(info);
        var depth = DialogSlider(body, "Głębia modulacji", -100, 100, _voiceFxDepth, value => { _voiceFxDepth = value; UpdateDsp(); });
        var mix = DialogSlider(body, "Miks oryginał / efekt", 0, 100, _voiceFxMix, value => { _voiceFxMix = value; UpdateDsp(); });
        var rate = DialogSlider(body, "Szybkość modulacji", 20, 300, _voiceFxRate, value => { _voiceFxRate = value; UpdateDsp(); });
        var tone = DialogSlider(body, "Barwa / intensywność", 0, 100, _voiceFxTone, value => { _voiceFxTone = value; UpdateDsp(); });
        var pitch = DialogSlider(body, "Pitch (półtony)", -12, 12, _voiceFxPitch, value => { _voiceFxPitch = value; UpdateDsp(); });
        var formant = DialogSlider(body, "Formant / charakter głosu", -12, 12, _voiceFxFormant, value => { _voiceFxFormant = value; UpdateDsp(); });
        var vstLabel = new TextBlock { Text = _vst3Path is null ? "Brak wtyczki VST3" : Path.GetFileName(_vst3Path), Foreground = MainWindow.Brush("#9EF8C1"), TextTrimming = TextTrimming.CharacterEllipsis, Margin = new Thickness(0, 12, 0, 4) };
        body.Children.Add(vstLabel);
        var vstRow = new StackPanel { Orientation = Orientation.Horizontal };
        var vstChoose = MainWindow.Button("Wybierz .vst3"); vstChoose.Click += (_, _) => { var file = new OpenFileDialog { Filter = "Wtyczki VST3 (*.vst3)|*.vst3", CheckFileExists = true }; if (file.ShowDialog(Window.GetWindow(this)) == true) { _vst3Path = file.FileName; vstLabel.Text = Path.GetFileName(_vst3Path); UpdateDsp(); } };
        var vstClear = MainWindow.Button("Usuń"); vstClear.Margin = new Thickness(8, 0, 0, 0); vstClear.Click += (_, _) => { _vst3Path = null; vstLabel.Text = "Brak wtyczki VST3"; UpdateDsp(); };
        vstRow.Children.Add(vstChoose); vstRow.Children.Add(vstClear); body.Children.Add(vstRow);
        Window? dialog = null;
        var close = MainWindow.Button("Zamknij"); close.HorizontalAlignment = HorizontalAlignment.Right; close.Margin = new Thickness(0, 14, 0, 0); close.Click += (_, _) => dialog?.Close(); body.Children.Add(close);
        dialog = new Window { Title = "VOICE FX — VAR Mixer", Content = body, Width = 390, SizeToContent = SizeToContent.Height, ResizeMode = ResizeMode.NoResize, WindowStartupLocation = WindowStartupLocation.CenterOwner, Owner = Window.GetWindow(this), Background = MainWindow.Brush("#191D23"), Foreground = MainWindow.Brush("#EEF1F5") };
        dialog.ShowDialog(); _changed();
    }
    private static Slider DialogSlider(Panel parent, string label, double min, double max, double value, Action<float> changed)
    {
        parent.Children.Add(new TextBlock { Text = label, Foreground = MainWindow.Brush("#D7E1EC"), Margin = new Thickness(0, 5, 0, 0) });
        var slider = new Slider { Minimum = min, Maximum = max, Value = value, Height = 24, ToolTip = label };
        slider.ValueChanged += (_, _) => changed((float)slider.Value); parent.Children.Add(slider); return slider;
    }
    private void ToggleStereoMode()
    {
        _mono = !_mono; _router.SetMono(_id, _mono);
        if (_stereoButton is not null) MainWindow.SetButtonActive(_stereoButton, !_mono);
        if (_monoButton is not null) MainWindow.SetButtonActive(_monoButton, _mono);
        _changed();
    }
    private void UpdateDsp() { _router.SetDsp(_id, _compressor, _gate, _denoiser, _reverb, _fx, _delay, _pan, _voiceFxEnabled, _voiceFxPreset, _voiceFxDepth, _voiceFxMix, _voiceFxRate, _voiceFxTone, _voiceFxPitch, _voiceFxFormant, _vst3Path); _router.SetEqAdvanced(_id, _eqBass, _eqMid, _eqTreble, _eqBassFrequency, _eqMidFrequency, _eqTrebleFrequency, _eqQ); _router.SetMono(_id, _mono); _router.SetStereoWidth(_id, _stereoWidth); _router.SetSwapChannels(_id, _swapChannels); _router.SetNotches(_id, _notch50, _notch60); _router.SetEchoCancellation(_id, _echoCancellation); }
    private static UIElement Dial(string label, float min, float max, float step, Action<float> changed, string suffix)
    {
        var item = new StackPanel { Width = 39, ToolTip = "Przeciągnij kropkę w górę lub w dół" };
        item.Children.Add(new TextBlock { Text = label.ToUpperInvariant(), FontSize = 8, Foreground = MainWindow.Brush("#EEF1F5"), TextAlignment = TextAlignment.Center });
        item.Children.Add(new KnobControl(min, max, changed)); return item;
    }
    public void SetMeter(int left, int right) => _console.SetLevels(left / 100f, right / 100f);
    public void RefreshMeter() => _console.SetLevels(Volatile.Read(ref _meterLeft), Volatile.Read(ref _meterRight));
    public void StopCapture()
    {
        try { _session?.Dispose(); }
        catch (Exception ex) { DiagnosticLog.Add($"Zamknięcie przechwytywania {_id}: {ex.Message}"); }
        finally { _session = null; _meterLeft = _meterRight = 0; }
    }
    public void SetMuted(bool muted = true)
    {
        _muted = muted; _router.SetMuted(_id, muted);
        _mute.Background = muted ? MainWindow.Brush("#542532") : MainWindow.Brush("#252B34");
        _mute.Foreground = muted ? MainWindow.Brush("#FFB5C1") : MainWindow.Brush("#EEF1F5");
        _mute.BorderBrush = muted ? MainWindow.Brush("#D96578") : MainWindow.Brush("#3A4350");
        _mute.ToolTip = muted ? "M — przywróć dźwięk kanału" : "M — wycisz kanał";
        _changed();
    }
    public ChannelSettings ToSettings() => new() { Id = _id, Name = _nameBox.Text, SourceId = _sourceId, SourceFlow = _sourceFlow, Gain = _gain, Muted = _muted, Routes = _routes.ToList(), VoiceFxEnabled = _voiceFxEnabled, VoiceFxPreset = _voiceFxPreset, VoiceFxDepth = _voiceFxDepth, VoiceFxMix = _voiceFxMix, VoiceFxRate = _voiceFxRate, VoiceFxTone = _voiceFxTone, VoiceFxPitch = _voiceFxPitch, VoiceFxFormant = _voiceFxFormant, EqBass = _eqBass, EqMid = _eqMid, EqTreble = _eqTreble, EqBassFrequency = _eqBassFrequency, EqMidFrequency = _eqMidFrequency, EqTrebleFrequency = _eqTrebleFrequency, EqQ = _eqQ, Mono = _mono, StereoWidth = _stereoWidth, SwapChannels = _swapChannels, Notch50Hz = _notch50, Notch60Hz = _notch60, EchoCancellation = _echoCancellation, Vst3Path = _vst3Path };
}

/// <summary>Compact rotary control: drag vertically to change its value.</summary>
public sealed class KnobControl : Grid
{
    private readonly float _min, _max;
    private readonly Action<float> _changed;
    private readonly Ellipse _dot = new() { Width = 5, Height = 5, Fill = MainWindow.Brush("#8DFFB8"), Effect = new DropShadowEffect { Color = Color.FromRgb(73, 233, 135), BlurRadius = 5, ShadowDepth = 0, Opacity = .9 } };
    private readonly TextBlock _value = new() { Foreground = MainWindow.Brush("#D7E1EC"), FontSize = 9, HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Center };
    private readonly System.Windows.Shapes.Path _arc = new() { Stroke = MainWindow.Brush("#35F2D9"), StrokeThickness = 1.8, StrokeStartLineCap = PenLineCap.Round, StrokeEndLineCap = PenLineCap.Round, IsHitTestVisible = false };
    private float _current, _dragStartValue;
    private Point _dragStart;

    public KnobControl(float min, float max, Action<float> changed)
    {
        _min = min; _max = max; _current = min; _changed = changed;
        Width = 29; Height = 29; Margin = new Thickness(5, 1, 5, 0); Cursor = Cursors.SizeNS;
        Children.Add(new Ellipse { Fill = new LinearGradientBrush(Color.FromRgb(47, 53, 58), Color.FromRgb(15, 20, 23), 90), Stroke = MainWindow.Brush("#56B5B5"), StrokeThickness = 1.6 });
        Children.Add(_arc); Children.Add(_value); Children.Add(_dot);
        MouseLeftButtonDown += StartDrag; MouseMove += Drag; MouseLeftButtonUp += StopDrag;
        SetValue(_current, false);
    }

    private void StartDrag(object sender, MouseButtonEventArgs e)
    {
        _dragStart = e.GetPosition(this); _dragStartValue = _current; CaptureMouse(); e.Handled = true;
    }
    private void Drag(object sender, MouseEventArgs e)
    {
        if (!IsMouseCaptured) return;
        var delta = _dragStart.Y - e.GetPosition(this).Y;
        SetValue(_dragStartValue + (float)(delta / 70f * (_max - _min)), true);
    }
    private void StopDrag(object sender, MouseButtonEventArgs e) { if (IsMouseCaptured) ReleaseMouseCapture(); }
    private void SetValue(float value, bool notify)
    {
        _current = Math.Clamp(value, _min, _max);
        _value.Text = $"{_current:0}";
        var ratio = _max == _min ? 0 : (_current - _min) / (_max - _min);
        var startAngle = 135d * Math.PI / 180d;
        var endAngle = (135d + Math.Max(.05, ratio) * 270d) * Math.PI / 180d;
        Point Ring(double a) => new(14.5 + Math.Cos(a) * 13, 14.5 + Math.Sin(a) * 13);
        var figure = new PathFigure { StartPoint = Ring(startAngle) };
        figure.Segments.Add(new ArcSegment(Ring(endAngle), new Size(13, 13), 0, ratio > 2d / 3d, SweepDirection.Clockwise, true));
        _arc.Data = new PathGeometry(new[] { figure });
        var angle = (-135 + ratio * 270) * Math.PI / 180d;
        Canvas.SetLeft(_dot, 12 + Math.Cos(angle) * 9 - 2.5);
        Canvas.SetTop(_dot, 12 + Math.Sin(angle) * 9 - 2.5);
        // Canvas positions are also honored by this grid's arrange pass through margins.
        _dot.Margin = new Thickness(12 + Math.Cos(angle) * 9 - 2.5, 12 + Math.Sin(angle) * 9 - 2.5, 0, 0);
        _dot.HorizontalAlignment = HorizontalAlignment.Left; _dot.VerticalAlignment = VerticalAlignment.Top;
        if (notify) _changed(_current);
    }
}
