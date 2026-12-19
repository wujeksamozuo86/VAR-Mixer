using System.Windows;
using System.Windows.Controls;
using System.Windows.Markup;
using System.Windows.Documents;

namespace PulseRoute;

public static class MixerLayout
{
    public const double DefaultWidth = 1840;
    public const double DefaultHeight = 1240;
    public static Grid Create(UIElement channels, UIElement virtualInputs, UIElement remoteVirtualInputs, UIElement outputs, UIElement recorder, UIElement? hardwareToolbar = null)
    {
        var grid = new Grid { Margin = new Thickness(12, 10, 12, 6) };
        grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(510) });
        var left = new Grid { Margin = new Thickness(0, 0, 10, 0) };
        left.RowDefinitions.Add(new RowDefinition { Height = new GridLength(1, GridUnitType.Star) });
        left.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        var hardware = Section("Wejścia sprzętowe (mikser)", new Border
        {
            Background = MainWindow.Brush("#101216"), BorderBrush = MainWindow.Brush("#425D70"),
            BorderThickness = new Thickness(1), CornerRadius = new CornerRadius(6),
            Child = new ScrollViewer { Content = channels, HorizontalScrollBarVisibility = ScrollBarVisibility.Auto, VerticalScrollBarVisibility = ScrollBarVisibility.Auto }
        }, hardwareToolbar, "mixer");
        left.Children.Add(hardware);
        var tabs = CreateVirtualTabs(virtualInputs, remoteVirtualInputs);
        var virtuals = Section("Wejścia wirtualne", tabs, icon: "virtual");
        Grid.SetRow(virtuals, 1); left.Children.Add(virtuals); grid.Children.Add(left);
        var right = new Grid();
        right.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        right.RowDefinitions.Add(new RowDefinition { Height = new GridLength(1, GridUnitType.Star) });
        var master = Section("MASTER / WYJŚCIA (8)", new ScrollViewer
        {
            Content = outputs,
            VerticalScrollBarVisibility = ScrollBarVisibility.Auto,
            HorizontalScrollBarVisibility = ScrollBarVisibility.Disabled,
            CanContentScroll = true
        }, icon: "monitor");
        Grid.SetRow(master, 1); right.Children.Add(master);
        Grid.SetRow(recorder, 0); right.Children.Add(recorder);
        Grid.SetColumn(right, 1); grid.Children.Add(right);
        return grid;
    }

    internal static TabControl CreateVirtualTabs(UIElement local, UIElement remote)
    {
        // Own the header template so the Windows theme cannot replace selected/hover colors.
        var style = (Style)XamlReader.Parse("""
        <Style xmlns="http://schemas.microsoft.com/winfx/2006/xaml/presentation"
               xmlns:x="http://schemas.microsoft.com/winfx/2006/xaml" TargetType="TabItem">
          <Setter Property="Foreground" Value="White"/>
          <Setter Property="Background" Value="#252B34"/>
          <Setter Property="BorderBrush" Value="#465566"/>
          <Setter Property="Padding" Value="16,7"/>
          <Setter Property="MinWidth" Value="94"/>
          <Setter Property="FocusVisualStyle" Value="{x:Null}"/>
          <Setter Property="Template"><Setter.Value>
            <ControlTemplate TargetType="TabItem">
              <Border x:Name="HeaderBorder" Background="{TemplateBinding Background}"
                      BorderBrush="{TemplateBinding BorderBrush}" BorderThickness="1"
                      CornerRadius="6" Margin="0,0,4,0" Padding="{TemplateBinding Padding}">
                <ContentPresenter ContentSource="Header" RecognizesAccessKey="True"
                                  HorizontalAlignment="Center" VerticalAlignment="Center"
                                  TextElement.Foreground="{TemplateBinding Foreground}"/>
              </Border>
              <ControlTemplate.Triggers>
                <Trigger Property="IsSelected" Value="True">
                  <Setter TargetName="HeaderBorder" Property="Background" Value="#47351C"/>
                  <Setter TargetName="HeaderBorder" Property="BorderBrush" Value="#FFAD35"/>
                </Trigger>
                <Trigger Property="IsMouseOver" Value="True">
                  <Setter TargetName="HeaderBorder" Property="Background" Value="#344555"/>
                </Trigger>
                <MultiTrigger>
                  <MultiTrigger.Conditions>
                    <Condition Property="IsSelected" Value="True"/>
                    <Condition Property="IsMouseOver" Value="True"/>
                  </MultiTrigger.Conditions>
                  <Setter TargetName="HeaderBorder" Property="Background" Value="#5B421D"/>
                </MultiTrigger>
                <MultiTrigger>
                  <MultiTrigger.Conditions>
                    <Condition Property="IsKeyboardFocused" Value="True"/>
                    <Condition Property="IsSelected" Value="False"/>
                  </MultiTrigger.Conditions>
                  <Setter TargetName="HeaderBorder" Property="BorderBrush" Value="#C58A3C"/>
                </MultiTrigger>
              </ControlTemplate.Triggers>
            </ControlTemplate>
          </Setter.Value></Setter>
        </Style>
        """);
        ScrollViewer Page(UIElement content) => new()
        {
            Content = content, VerticalAlignment = VerticalAlignment.Stretch,
            VerticalScrollBarVisibility = ScrollBarVisibility.Auto,
            HorizontalScrollBarVisibility = ScrollBarVisibility.Disabled
        };
        var tabs = new TabControl
        {
            Background = MainWindow.Brush("#191D23"), BorderBrush = MainWindow.Brush("#303743"),
            ItemContainerStyle = style, Height = 250,
            Padding = new Thickness(0), UseLayoutRounding = true
        };
        tabs.Items.Add(new TabItem { Header = "Lokalne", Content = Page(local) });
        tabs.Items.Add(new TabItem { Header = "Zdalne (AON)", Content = Page(remote) });
        return tabs;
    }

    private static Border Section(string label, UIElement child, UIElement? toolbar = null, string icon = "mixer")
    {
        var panel = new DockPanel();
        var title = GraphiteIcons.Label(icon, label, "#FFAD35", 23);
        title.Margin = new Thickness(12, 6, 0, 6); TextElement.SetFontSize(title, 14); TextElement.SetFontWeight(title, FontWeights.SemiBold);
        var heading = new DockPanel { Margin = new Thickness(0, 0, 0, 4), Background = MainWindow.Brush("#191D23"), MinHeight = 38 };
        if (toolbar is not null) { DockPanel.SetDock(toolbar, Dock.Right); heading.Children.Add(toolbar); }
        heading.Children.Add(title); DockPanel.SetDock(heading, Dock.Top); panel.Children.Add(heading); panel.Children.Add(child);
        return new Border { Background = MainWindow.Brush("#101216"), BorderBrush = MainWindow.Brush("#303743"), BorderThickness = new Thickness(1), CornerRadius = new CornerRadius(10), Padding = new Thickness(5), Margin = new Thickness(0, 0, 0, 5), Child = panel };
    }
}
