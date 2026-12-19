using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Shapes;

namespace PulseRoute;

internal static class GraphiteIcons
{
    public static FrameworkElement Label(string icon, string text, string color = "#EEF1F5", double size = 19)
    {
        var panel = new StackPanel { Orientation = Orientation.Horizontal, VerticalAlignment = VerticalAlignment.Center };
        panel.Children.Add(Create(icon, color, size));
        panel.Children.Add(new TextBlock { Text = text, Margin = new Thickness(9, 0, 0, 0), VerticalAlignment = VerticalAlignment.Center });
        return panel;
    }

    public static FrameworkElement Create(string icon, string color, double size = 19)
    {
        string path = icon switch
        {
            "mixer" => "M5,2 V8 M5,13 V22 M2,8 H8 V13 H2 Z M12,2 V15 M12,20 V22 M9,15 H15 V20 H9 Z M19,2 V5 M19,10 V22 M16,5 H22 V10 H16 Z",
            "routing" => "M12,7 V11 M12,11 L5,16 M12,11 L19,16 M12,2 A3,3 0 1 1 12,8 A3,3 0 1 1 12,2 M5,15 A3,3 0 1 1 5,21 A3,3 0 1 1 5,15 M19,15 A3,3 0 1 1 19,21 A3,3 0 1 1 19,15",
            "cloud" => "M6,20 C-1,20 0,10 6,10 C6,2 17,1 19,10 C25,10 25,20 19,20 Z",
            "settings" => "M10,2 H14 L15,5 L18,4 L21,7 L20,10 L23,11 V14 L20,15 L21,18 L18,21 L15,20 L14,23 H10 L9,20 L6,21 L3,18 L4,15 L1,14 V11 L4,10 L3,7 L6,4 L9,5 Z M12,8 A4,4 0 1 1 12,16 A4,4 0 1 1 12,8",
            "info" => "M12,1 A11,11 0 1 1 12,23 A11,11 0 1 1 12,1 M12,10 V18 M12,6 V7",
            "monitor" => "M2,3 H22 V17 H2 Z M12,17 V21 M6,21 H18 M5,12 H8 L10,8 L13,14 L16,10 H19",
            "virtual" => "M3,3 H21 V8 H3 Z M3,10 H21 V15 H3 Z M3,17 H21 V22 H3 Z M6,5 H7 M6,12 H7 M6,19 H7",
            "record" => "M12,1 A11,11 0 1 1 12,23 A11,11 0 1 1 12,1 M12,8 A4,4 0 1 1 12,16 A4,4 0 1 1 12,8",
            "plus" => "M12,3 V21 M3,12 H21",
            "edit" => "M4,16 L16,4 L20,8 L8,20 H4 Z M14,6 L18,10",
            _ => "M4,12 H20"
        };
        return new Viewbox { Width = size, Height = size, Child = new Path { Data = Geometry.Parse(path), Stroke = MainWindow.Brush(color), StrokeThickness = 1.65, StrokeStartLineCap = PenLineCap.Round, StrokeEndLineCap = PenLineCap.Round, StrokeLineJoin = PenLineJoin.Round, Fill = Brushes.Transparent, Width = 24, Height = 24 } };
    }
}
