using System;
using System.Collections.Generic;
using System.Globalization;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Markup;
using System.Windows.Media;

namespace PulseRoute;

/// <summary>Shared geometry for metering, gain and routing. Audio is owned by the caller.</summary>
public sealed class ChannelConsole : Grid
{
    public event Action<float>? GainChanged;
    public event Action<string, bool>? RouteChanged;
    private readonly StereoMeter _meter = new();
    private readonly TextBlock _readout;
    public Slider Fader { get; }
    private readonly HashSet<string> _selected;
    private readonly Dictionary<string, Button> _buttons = [];
    public void SetRoute(string bus, bool enabled)
    {
        if (!_buttons.TryGetValue(bus, out var button)) throw new ArgumentException("Nieznany bus.");
        bool changed = enabled ? _selected.Add(bus) : _selected.Remove(bus);
        MainWindow.SetButtonActive(button, enabled); if (changed) RouteChanged?.Invoke(bus, enabled);
    }

    public ChannelConsole(float gain, IEnumerable<string> routes)
    {
        UseLayoutRounding = true;
        SnapsToDevicePixels = true;
        MinHeight = 206;
        ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(42) });
        ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(44) });
        RowDefinitions.Add(new RowDefinition { Height = new GridLength(20) });
        RowDefinitions.Add(new RowDefinition { Height = new GridLength(1, GridUnitType.Star) });

        AddAt(Label("L    R", "#9AAFBF"), 0, 0);
        _readout = Label(FormatGain(gain), "#40E0D0");
        AddAt(_readout, 1, 0);
        AddAt(Label("WYŚLIJ", "#9AAFBF"), 2, 0);
        _meter.Margin = new Thickness(0, 0, 4, 0);
        AddAt(_meter, 0, 1);

        Fader = new Slider
        {
            Minimum = -60, Maximum = 12, Value = gain, Orientation = Orientation.Vertical,
            SmallChange = 1, LargeChange = 3, IsMoveToPointEnabled = true,
            Margin = new Thickness(4, 0, 6, 0), Focusable = true,
            Template = (ControlTemplate)XamlReader.Parse(FaderTemplate)
        };
        System.Windows.Automation.AutomationProperties.SetName(Fader, "Głośność kanału w dB");
        Fader.ValueChanged += (_, _) =>
        {
            _readout.Text = FormatGain((float)Fader.Value);
            GainChanged?.Invoke((float)Fader.Value);
        };
        AddAt(Fader, 1, 1);

        var selected = _selected = new HashSet<string>(routes);
        var sends = new Grid();
        var buses = new[] { "A1", "A2", "A3", "A4", "A5", "B1", "B2", "B3" };
        for (var i = 0; i < buses.Length; i++)
        {
            sends.RowDefinitions.Add(new RowDefinition { Height = new GridLength(1, GridUnitType.Star), MinHeight = 23 });
            var bus = buses[i];
            var button = MainWindow.Button(bus);
            _buttons[bus] = button;
            button.Width = 38;
            button.Height = 21;
            button.VerticalAlignment = VerticalAlignment.Center;
            button.FontSize = 11;
            button.Padding = new Thickness(2, 1, 2, 1);
            button.Margin = new Thickness(2, 1, 2, 1);
            button.ToolTip = "Wyślij kanał do " + bus;
            MainWindow.SetButtonActive(button, selected.Contains(bus));
            button.Click += (_, _) =>
            {
                SetRoute(bus, !selected.Contains(bus));
            };
            Grid.SetRow(button, i); sends.Children.Add(button);
        }
        AddAt(sends, 2, 1);
    }

    public void SetLevels(float left, float right) => _meter.SetLevels(left, right);
    private void AddAt(UIElement element, int column, int row)
    {
        Grid.SetColumn(element, column); Grid.SetRow(element, row); Children.Add(element);
    }
    private static TextBlock Label(string text, string color) => new()
    {
        Text = text, Foreground = MainWindow.Brush(color), FontSize = 10,
        HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Center
    };
    private static string FormatGain(float value) => value.ToString("0.#", CultureInfo.CurrentCulture) + " dB";

    private const string FaderTemplate = """
    <ControlTemplate xmlns="http://schemas.microsoft.com/winfx/2006/xaml/presentation"
                     xmlns:x="http://schemas.microsoft.com/winfx/2006/xaml" TargetType="Slider">
      <Grid Background="Transparent" SnapsToDevicePixels="True">
        <Border Width="8" CornerRadius="4" Background="#0E1922" BorderBrush="#476071" BorderThickness="1" Margin="0,5"/>
        <Track x:Name="PART_Track" Orientation="Vertical" IsDirectionReversed="{TemplateBinding IsDirectionReversed}"
               Minimum="{TemplateBinding Minimum}" Maximum="{TemplateBinding Maximum}" Value="{TemplateBinding Value}">
          <Track.DecreaseRepeatButton>
            <RepeatButton Command="Slider.DecreaseLarge" Focusable="False">
              <RepeatButton.Template><ControlTemplate TargetType="RepeatButton"><Border Background="Transparent"/></ControlTemplate></RepeatButton.Template>
            </RepeatButton>
          </Track.DecreaseRepeatButton>
          <Track.Thumb>
            <Thumb Height="20" Width="24" Cursor="Hand">
              <Thumb.Template>
                <ControlTemplate TargetType="Thumb">
                  <Border CornerRadius="5" BorderBrush="#A0EBC2" BorderThickness="1">
                    <Border.Background><LinearGradientBrush StartPoint="0,0" EndPoint="0,1"><GradientStop Color="#DEEEE5" Offset="0"/><GradientStop Color="#83B59C" Offset="0.48"/><GradientStop Color="#4C7866" Offset="1"/></LinearGradientBrush></Border.Background>
                    <StackPanel VerticalAlignment="Center" Margin="5,0">
                      <Border Height="1" Background="#395B4C" Margin="0,1"/>
                      <Border Height="1" Background="#395B4C" Margin="0,1"/>
                      <Border Height="1" Background="#395B4C" Margin="0,1"/>
                    </StackPanel>
                  </Border>
                </ControlTemplate>
              </Thumb.Template>
            </Thumb>
          </Track.Thumb>
          <Track.IncreaseRepeatButton>
            <RepeatButton Command="Slider.IncreaseLarge" Focusable="False">
              <RepeatButton.Template><ControlTemplate TargetType="RepeatButton"><Border Background="Transparent"/></ControlTemplate></RepeatButton.Template>
            </RepeatButton>
          </Track.IncreaseRepeatButton>
        </Track>
      </Grid>
    </ControlTemplate>
    """;
}

/// <summary>Drawn in the available rectangle: no content-driven meter heights or layout feedback.</summary>
public sealed class StereoMeter : FrameworkElement
{
    private float _left, _right;
    private FormattedText[]? _labels;
    private double _labelDpi;
    private static readonly int[] LabelValues = { 0, -12, -24, -36, -48, -60 };
    private static readonly Brush LabelBrush = MainWindow.Brush("#8DA3B3");
    private static readonly Brush Dark = MainWindow.Brush("#0B1115");
    private static readonly Brush Off = MainWindow.Brush("#364951");
    private static readonly Brush Green = MainWindow.Brush("#35F2D9");
    private static readonly Brush Yellow = MainWindow.Brush("#EBC85B");
    private static readonly Brush Red = MainWindow.Brush("#F76C79");
    public void SetLevels(float left, float right)
    {
        left = Math.Clamp(left, 0, 1); right = Math.Clamp(right, 0, 1);
        if (left == _left && right == _right) return;
        _left = left; _right = right; InvalidateVisual();
    }
    protected override void OnRender(DrawingContext dc)
    {
        base.OnRender(dc);
        double h = ActualHeight, w = ActualWidth;
        if (h < 4 || w < 24) return;
        const int segments = 32;
        double column = (w - 22) / 2, pitch = (h - 4) / segments;
        for (int channel = 0; channel < 2; channel++)
        {
            double x = channel * (column + 3);
            dc.DrawRoundedRectangle(Dark, null, new Rect(x, 0, column, h), 2, 2);
            float amplitude = channel == 0 ? _left : _right;
            double db = amplitude > 0 ? 20 * Math.Log10(amplitude) : -60;
            int lit = amplitude > .001 ? (int)Math.Ceiling(Math.Clamp((db + 60) / 60, 0, 1) * segments) : 0;
            for (int i = 0; i < segments; i++)
            {
                var color = i >= 30 ? Red : i >= 27 ? Yellow : Green;
                dc.DrawRectangle(i < lit ? color : Off, null,
                    new Rect(x + 2, h - 2 - (i + 1) * pitch, column - 4, Math.Max(1, pitch - 2)));
            }
        }
        var dpi = VisualTreeHelper.GetDpi(this).PixelsPerDip;
        if (_labels is null || dpi != _labelDpi)
        {
            _labelDpi = dpi; _labels = new FormattedText[LabelValues.Length];
            for (int i = 0; i < LabelValues.Length; i++)
                _labels[i] = new FormattedText(LabelValues[i].ToString(CultureInfo.InvariantCulture), CultureInfo.InvariantCulture,
                    FlowDirection.LeftToRight, new Typeface("Segoe UI"), 8, LabelBrush, dpi);
        }
        for (int i = 0; i < LabelValues.Length; i++)
        {
            int db = LabelValues[i]; var text = _labels[i];
            dc.DrawText(text, new Point(w - 16, Math.Clamp((-db / 60d) * (h - 4), 0, h - text.Height)));
        }
    }
}
