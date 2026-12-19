using System;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;

namespace PulseRoute;

public sealed class OutputStrip : Border
{
    public TextBox NameBox { get; }
    public ComboBox Device { get; }
    public ComboBox Fallback { get; }
    public Slider Fader { get; }
    public Slider Delay { get; }
    public HorizontalStereoMeter Meter { get; } = new();
    private readonly TextBlock _level = new() { FontSize = 10, Foreground = MainWindow.Brush("#88ABC3"), Width = 72, TextAlignment = TextAlignment.Right };

    public OutputStrip(string bus, string name, float gain)
    {
        MinHeight = 87; Margin = new Thickness(0, 0, 0, 5); Padding = new Thickness(9, 5, 9, 5);
        Background = MainWindow.Brush("#191D23"); BorderBrush = MainWindow.Brush("#303743"); BorderThickness = new Thickness(1); CornerRadius = new CornerRadius(6);
        var body = new StackPanel();
        var header = new DockPanel();
        var badge = new Border { Background = MainWindow.Brush("#173D4A"), CornerRadius = new CornerRadius(5), Padding = new Thickness(6, 2, 6, 2), Margin = new Thickness(0, 0, 6, 0), Child = new TextBlock { Text = bus, Foreground = MainWindow.Brush("#83E7FF"), FontWeight = FontWeights.SemiBold } };
        DockPanel.SetDock(badge, Dock.Left); header.Children.Add(badge);
        DockPanel.SetDock(_level, Dock.Right); header.Children.Add(_level);
        NameBox = new TextBox { Text = name, FontSize = 11, FontWeight = FontWeights.SemiBold, Background = Brushes.Transparent, BorderThickness = new Thickness(0), Foreground = MainWindow.Brush("#EEF1F5") };
        header.Children.Add(NameBox); body.Children.Add(header);
        var details = new Grid { Margin = new Thickness(0, 3, 0, 0) };
        details.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(55, GridUnitType.Star) });
        details.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(45, GridUnitType.Star) });
        details.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(64) });
        var devices = new StackPanel { Margin = new Thickness(0, 0, 9, 0) };
        var levels = new StackPanel(); Grid.SetColumn(levels, 1);
        details.Children.Add(devices); details.Children.Add(levels); body.Children.Add(details);
        Device = MainWindow.Select("Wybierz urządzenie…"); Device.Margin = new Thickness(0, 2, 0, 0); Device.Height = 22;
        Device.ToolTip = "Urządzenie wyjściowe " + bus; MidnightControls.LightCombo(Device); devices.Children.Add(DeviceRow("Urządzenie:", Device));
        Fallback = MainWindow.Select("Zapasowe wyjście…"); Fallback.Margin = new Thickness(0, 1, 0, 0); Fallback.Height = 22; Fallback.ToolTip = "Urządzenie zapasowe dla " + bus; MidnightControls.LightCombo(Fallback); devices.Children.Add(DeviceRow("Zapasowe:", Fallback));
        var volume = new DockPanel { Margin = new Thickness(0, 1, 0, 0), Height = 21 };
        var readout = new TextBlock { Width = 48, TextAlignment = TextAlignment.Right, FontSize = 11, Foreground = MainWindow.Brush("#40E0D0"), VerticalAlignment = VerticalAlignment.Center };
        DockPanel.SetDock(readout, Dock.Right); volume.Children.Add(readout);
        Fader = new Slider { Minimum = -60, Maximum = 12, Value = Math.Clamp(gain, -60, 12), IsMoveToPointEnabled = true, SmallChange = 1, LargeChange = 3 };
        MidnightControls.ConfigureSlider(Fader);
        System.Windows.Automation.AutomationProperties.SetName(Fader, "Głośność wyjścia " + bus);
        void UpdateGain() => readout.Text = $"{Fader.Value:0.#} dB";
        Fader.ValueChanged += (_, _) => UpdateGain(); UpdateGain();
        volume.Children.Add(Fader); levels.Children.Add(volume); levels.Children.Add(Meter); Child = body;
        var delayRow = new StackPanel { Margin = new Thickness(5, 0, 0, 0), VerticalAlignment = VerticalAlignment.Center }; Grid.SetColumn(delayRow, 2);
        var delayLabel = new TextBlock { Text = "Opóźnienie", FontSize = 9, Foreground = MainWindow.Brush("#EEF1F5"), HorizontalAlignment = HorizontalAlignment.Center };
        Delay = new Slider { Minimum = 0, Maximum = 1000, Value = 0, IsMoveToPointEnabled = true, SmallChange = 1, LargeChange = 10 };
        MidnightControls.ConfigureSlider(Delay);
        var delayValue = new TextBox { Text = "0", TextAlignment = TextAlignment.Center, Background = MainWindow.Brush("#111318"), Foreground = MainWindow.Brush("#EEF1F5"), BorderBrush = MainWindow.Brush("#40454D"), Margin = new Thickness(0, 3, 0, 0), ToolTip = "Opóźnienie w milisekundach (0–1000)" };
        Delay.ValueChanged += (_, _) => delayValue.Text = $"{Delay.Value:0}";
        void ApplyDelay() { if (int.TryParse(delayValue.Text, out var value)) Delay.Value = Math.Clamp(value, 0, 1000); delayValue.Text = $"{Delay.Value:0}"; }
        delayValue.LostKeyboardFocus += (_, _) => ApplyDelay();
        delayValue.KeyDown += (_, e) => { if (e.Key == System.Windows.Input.Key.Enter) ApplyDelay(); };
        delayRow.Children.Add(delayLabel); delayRow.Children.Add(delayValue); delayRow.Children.Add(Delay); Delay.Height = 12; details.Children.Add(delayRow);
        SetLevels(0, 0);
    }

    private static DockPanel DeviceRow(string label, ComboBox combo)
    {
        var row = new DockPanel(); var text = new TextBlock { Text = label, Width = 72, FontSize = 10, VerticalAlignment = VerticalAlignment.Center };
        DockPanel.SetDock(text, Dock.Left); row.Children.Add(text); row.Children.Add(combo); return row;
    }

    public void SetLevels(float left, float right, bool clip = false, float peakLeft = 0, float peakRight = 0)
    {
        Meter.SetLevels(left, right, clip, peakLeft, peakRight);
        var peak = Math.Max(left, right);
        var text = peak <= 0.001f ? "−∞ dBFS" : $"{20 * Math.Log10(peak):0} dBFS";
        if (_level.Text != text) _level.Text = text;
        _level.Foreground = clip ? MainWindow.Brush("#F66D69") : MainWindow.Brush("#88ABC3");
    }
}

public sealed class HorizontalStereoMeter : FrameworkElement
{
    private float _left, _right;
    private bool _clip;
    private float _peakLeft, _peakRight;
    private static readonly Brush Off = Frozen("#4C535D"), Green = Frozen("#35F2D9"), Yellow = Frozen("#F2CF58"), Red = Frozen("#F66D69");
    public HorizontalStereoMeter() { Height = 12; Margin = new Thickness(0, 1, 0, 0); ToolTip = "Poziom L / R po suwaku: −60 do 0 dBFS"; }
    private static Brush Frozen(string hex) { var brush = MainWindow.Brush(hex); brush.Freeze(); return brush; }
    public void SetLevels(float left, float right, bool clip = false, float peakLeft = 0, float peakRight = 0)
    {
        if (_left == left && _right == right && _clip == clip && _peakLeft == peakLeft && _peakRight == peakRight) return;
        _left = left; _right = right; _clip = clip; _peakLeft = peakLeft; _peakRight = peakRight; InvalidateVisual();
    }
    protected override void OnRender(DrawingContext dc)
    {
        base.OnRender(dc);
        const int segments = 20;
        double Ratio(float amplitude) => amplitude <= 0 ? 0 : Math.Clamp((20 * Math.Log10(amplitude) + 60) / 60, 0, 1);
        for (var row = 0; row < 2; row++)
        {
            var ratio = Ratio(row == 0 ? _left : _right);
            for (var i = 0; i < segments; i++)
            {
                var color = (i + 1d) / segments > ratio ? Off : i >= 19 ? Red : i >= 17 ? Yellow : Green;
                dc.DrawRectangle(color, null, new Rect(i * ActualWidth / segments, row * 6, Math.Max(0, ActualWidth / segments - 2), 5));
            }
        }
        if (_clip) dc.DrawRectangle(Red, null, new Rect(0, 0, ActualWidth, 2));
        void DrawPeak(float peak, double y)
        {
            var ratio = peak <= 0 ? 0 : Math.Clamp((20 * Math.Log10(peak) + 60) / 60, 0, 1);
            var x = ratio * ActualWidth;
            if (x > 0) dc.DrawRectangle(Brushes.White, null, new Rect(Math.Max(0, x - 1), y, 2, 5));
        }
        DrawPeak(_peakLeft, 0); DrawPeak(_peakRight, 6);
    }
}
