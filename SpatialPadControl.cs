using System;
using System.Windows;
using System.Windows.Input;
using System.Windows.Media;

namespace PulseRoute;

/// <summary>Compact two-dimensional pad used for Intellipan and virtual-input placement.</summary>
public sealed class SpatialPadControl : FrameworkElement
{
    private readonly string _topLeft, _topRight, _bottomLeft, _bottomRight;
    private Point _position = new(.5, .5);
    private bool _dragging;
    public event Action<float, float>? PositionChanged;

    public SpatialPadControl(string topLeft, string topRight, string bottomLeft, string bottomRight, double width, double height)
    {
        _topLeft = topLeft; _topRight = topRight; _bottomLeft = bottomLeft; _bottomRight = bottomRight;
        Width = width; Height = height; Cursor = Cursors.Cross; Focusable = true;
        ToolTip = "Przeciągnij kropkę, aby zmienić pozycję";
        MouseLeftButtonDown += (_, e) => { _dragging = true; CaptureMouse(); UpdatePosition(e.GetPosition(this), true); e.Handled = true; };
        MouseMove += (_, e) => { if (_dragging) UpdatePosition(e.GetPosition(this), true); };
        MouseLeftButtonUp += (_, _) => { _dragging = false; ReleaseMouseCapture(); };
    }
    private void UpdatePosition(Point point, bool notify)
    {
        _position = new Point(Math.Clamp(point.X / Math.Max(1, ActualWidth), 0, 1), Math.Clamp(point.Y / Math.Max(1, ActualHeight), 0, 1));
        InvalidateVisual(); if (notify) PositionChanged?.Invoke((float)_position.X, (float)_position.Y);
    }
    protected override void OnRender(DrawingContext dc)
    {
        base.OnRender(dc);
        var rect = new Rect(1, 1, Math.Max(1, ActualWidth - 2), Math.Max(1, ActualHeight - 2));
        dc.DrawRoundedRectangle(MainWindow.Brush("#10202A"), new Pen(MainWindow.Brush("#6687A4"), 1.5), rect, 5, 5);
        var pen = new Pen(MainWindow.Brush("#2D4A5B"), 1); dc.DrawLine(pen, new Point(rect.Left, rect.Top + rect.Height / 2), new Point(rect.Right, rect.Top + rect.Height / 2)); dc.DrawLine(pen, new Point(rect.Left + rect.Width / 2, rect.Top), new Point(rect.Left + rect.Width / 2, rect.Bottom));
        var label = MainWindow.Brush("#A8B9C7"); var typeface = new Typeface("Segoe UI");
        DrawText(dc, _topLeft, 4, 3, typeface, label); DrawText(dc, _topRight, rect.Right - 4, 3, typeface, label, true);
        DrawText(dc, _bottomLeft, 4, rect.Bottom - 15, typeface, label); DrawText(dc, _bottomRight, rect.Right - 4, rect.Bottom - 15, typeface, label, true);
        var dot = new Point(rect.Left + _position.X * rect.Width, rect.Top + _position.Y * rect.Height);
        dc.DrawEllipse(MainWindow.Brush("#FFAD35"), new Pen(Brushes.White, 1), dot, 5, 5);
    }
    private static void DrawText(DrawingContext dc, string text, double x, double y, Typeface typeface, Brush brush, bool right = false)
    {
        var formatted = new FormattedText(text, System.Globalization.CultureInfo.CurrentCulture, FlowDirection.LeftToRight, typeface, 8, brush, 1);
        dc.DrawText(formatted, new Point(right ? x - formatted.Width : x, y));
    }
}
