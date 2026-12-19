using System;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;

namespace PulseRoute;

/// <summary>Scales the complete mixer in device-independent units, including its interactive controls.</summary>
public sealed class MixerScaleHost : Grid
{
    public const double DesignWidth = 1824;
    public const double DesignHeight = 1200;
    private readonly FrameworkElement _mixer;
    private readonly ScrollViewer _scroll;
    private int _percent;
    public double EffectiveScale { get; private set; } = 1;

    public MixerScaleHost(FrameworkElement mixer, int percent)
    {
        _mixer = mixer;
        _mixer.Width = DesignWidth;
        _mixer.Height = DesignHeight;
        _mixer.HorizontalAlignment = HorizontalAlignment.Center;
        _mixer.VerticalAlignment = VerticalAlignment.Center;
        _scroll = new ScrollViewer { Content = _mixer, CanContentScroll = false };
        Children.Add(_scroll);
        SizeChanged += (_, _) => UpdateScale();
        Loaded += (_, _) => UpdateScale();
        SetScale(percent);
    }

    public static int Normalize(int percent) => percent is 75 or 85 or 100 or 125 or 150 ? percent : 0;

    public static double Fit(double width, double height) =>
        Math.Min(1, Math.Min(width / DesignWidth, height / DesignHeight));

    public void SetScale(int percent)
    {
        _percent = Normalize(percent);
        _scroll.HorizontalScrollBarVisibility = _percent == 0 ? ScrollBarVisibility.Disabled : ScrollBarVisibility.Auto;
        _scroll.VerticalScrollBarVisibility = _percent == 0 ? ScrollBarVisibility.Disabled : ScrollBarVisibility.Auto;
        _scroll.ScrollToHome();
        UpdateScale();
    }

    private void UpdateScale()
    {
        double scale = _percent == 0 ? Fit(ActualWidth, ActualHeight) : _percent / 100d;
        if (scale <= 0 || !double.IsFinite(scale)) return;
        if (Math.Abs(scale - EffectiveScale) < .00001 && _mixer.LayoutTransform is ScaleTransform) return;
        EffectiveScale = scale;
        _mixer.LayoutTransform = new ScaleTransform(scale, scale);
    }
}
