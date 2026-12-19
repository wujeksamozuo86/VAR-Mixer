using System;
using System.Collections.Generic;
using System.Linq;
using System.Windows;
using System.Windows.Controls;

namespace PulseRoute;

public sealed class VirtualInputCard : Border
{
    public Slider Fader { get; }
    public string InputName { get; }
    public event Action<bool>? MuteChanged;
    private readonly Button _mute = MainWindow.Button("M");
    private bool _muted;
    public void SetMuted(bool value) { _muted = value; MainWindow.SetButtonActive(_mute, value); _mute.ToolTip = value ? "Przywróć dźwięk wejścia" : "Wycisz wejście"; }
    public event Action<float>? GainChanged;
    public event Action<float, float>? PositionChanged;
    public Dictionary<string, Button> RouteButtons { get; } = [];
    private bool _systemGainUpdate;
    private readonly TextBlock _applications = new() { TextTrimming = TextTrimming.CharacterEllipsis, FontSize = 10, Foreground = MainWindow.Brush("#C7D4DF"), Margin = new Thickness(0, 3, 0, 3) };

    public VirtualInputCard(string name, float gain)
    {
        InputName = name;
        Margin = new Thickness(0, 0, 5, 5); Padding = new Thickness(7); CornerRadius = new CornerRadius(6);
        Background = MainWindow.Brush("#202A34"); BorderBrush = MainWindow.Brush("#3E6175"); BorderThickness = new Thickness(1);
        var body = new StackPanel();
        var heading = new DockPanel(); _mute.Width = 25; _mute.Height = 23; _mute.Padding = new Thickness(2); DockPanel.SetDock(_mute, Dock.Right); heading.Children.Add(_mute);
        _mute.Click += (_, _) => { SetMuted(!_muted); MuteChanged?.Invoke(_muted); };
        heading.Children.Add(new TextBlock { Text = name, ToolTip = name, Height = 30, FontSize = 10, TextWrapping = TextWrapping.Wrap, TextTrimming = TextTrimming.CharacterEllipsis, Foreground = MainWindow.Brush("#7FE8FF"), FontWeight = FontWeights.SemiBold }); body.Children.Add(heading); SetMuted(false);
        body.Children.Add(_applications);
        var position = new SpatialPadControl("Front", "R", "Rear", "L", 86, 68) { HorizontalAlignment = HorizontalAlignment.Center, Margin = new Thickness(0, 2, 0, 3) };
        position.PositionChanged += (x, y) => PositionChanged?.Invoke(x, y);
        body.Children.Add(position);
        var volume = new DockPanel();
        var readout = new TextBlock { Text = $"{gain:0.#} dB", Width = 44, FontSize = 10, TextAlignment = TextAlignment.Right, Foreground = MainWindow.Brush("#40E0D0"), VerticalAlignment = VerticalAlignment.Center };
        DockPanel.SetDock(readout, Dock.Right); volume.Children.Add(readout);
        Fader = new Slider { Minimum = -60, Maximum = 12, Value = Math.Clamp(gain, -60, 12), SmallChange = 1, LargeChange = 3, IsMoveToPointEnabled = true };
        MidnightControls.ConfigureSlider(Fader);
        System.Windows.Automation.AutomationProperties.SetName(Fader, "Głośność: " + name);
        Fader.ValueChanged += (_, _) => { readout.Text = $"{Fader.Value:0.#} dB"; if (!_systemGainUpdate) GainChanged?.Invoke((float)Fader.Value); };
        volume.Children.Add(Fader); body.Children.Add(volume);
        var routes = new System.Windows.Controls.Primitives.UniformGrid { Columns = 4, Rows = 2, Margin = new Thickness(0, 4, 0, 0) };
        foreach (var bus in new[] { "A1", "A2", "A3", "A4", "A5", "B1", "B2", "B3" })
        {
            var button = MainWindow.Button(bus); button.Height = 23; button.FontSize = 10; button.Margin = new Thickness(0, 0, 3, 3);
            RouteButtons[bus] = button; routes.Children.Add(button);
        }
        body.Children.Add(routes); Child = body; SetApplications(Array.Empty<string>());
    }
    public void SetApplications(IEnumerable<string> names)
    {
        var text = string.Join(" · ", names);
        if (text.Length == 0) text = "Brak aktywnej aplikacji";
        var display = "Aplikacja: " + text;
        if (_applications.Text != display) { _applications.Text = display; _applications.ToolTip = text; }
    }

    public void SetSystemGain(float decibels)
    {
        _systemGainUpdate = true;
        try { Fader.Value = Math.Clamp(decibels, -60, 12); }
        finally { _systemGainUpdate = false; }
    }
}
