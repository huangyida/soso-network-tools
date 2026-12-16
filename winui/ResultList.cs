using System.Collections.ObjectModel;
using System.Collections.Specialized;
using System.Globalization;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Markup;

namespace LanternNetwork.WinUI;

internal sealed class ResultList
{
    private readonly ObservableCollection<string[]> _rows = [];
    internal UIElement View { get; }

    internal ResultList(string[] headers, int[] widths)
    {
        var header = new Grid { MinHeight = 38, Padding = new Thickness(0, 4, 0, 4) };
        for (var i = 0; i < widths.Length; i++)
        {
            header.ColumnDefinitions.Add(new ColumnDefinition
            {
                Width = i == widths.Length - 1 ? new GridLength(1, GridUnitType.Star) : new GridLength(widths[i])
            });
            var label = new TextBlock { Text = headers[i], FontFamily = MainWindow.BodyFont,
                VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(12, 0, 8, 0),
                Style = MainWindow.ThemeStyle("SecondaryTextStyle"),
                FontSize = 13, FontWeight = Microsoft.UI.Text.FontWeights.SemiBold };
            Microsoft.UI.Xaml.Automation.AutomationProperties.SetHeadingLevel(label,
                Microsoft.UI.Xaml.Automation.Peers.AutomationHeadingLevel.Level3);
            Grid.SetColumn(label, i);
            header.Children.Add(label);
        }
        var columns = string.Concat(widths.Select((width, index) => index == widths.Length - 1
            ? "<ColumnDefinition Width='*'/>"
            : $"<ColumnDefinition Width='{width.ToString(CultureInfo.InvariantCulture)}'/>"));
        var cells = string.Concat(widths.Select((_, index) => $$"""
            <TextBlock Grid.Column='{{index}}' Text='{Binding [{{index}}]}' FontFamily='ms-appx:///Assets/Alibaba-PuHuiTi-Regular.ttf#阿里巴巴普惠体' Margin='12,8,8,8' TextWrapping='Wrap' VerticalAlignment='Center'/>
            """));
        var template = (DataTemplate)XamlReader.Load($$"""
            <DataTemplate xmlns='http://schemas.microsoft.com/winfx/2006/xaml/presentation'>
              <Border BorderThickness='0,0,0,1' BorderBrush='{ThemeResource DividerStrokeColorDefaultBrush}' MinHeight='40'>
                <Grid><Grid.ColumnDefinitions>{{columns}}</Grid.ColumnDefinitions>{{cells}}</Grid>
              </Border>
            </DataTemplate>
            """);
        var itemStyle = (Style)XamlReader.Load("""
            <Style xmlns='http://schemas.microsoft.com/winfx/2006/xaml/presentation' TargetType='ListViewItem'>
                <Setter Property='Padding' Value='0'/>
                <Setter Property='HorizontalContentAlignment' Value='Stretch'/>
            </Style>
            """);
        var itemsPanel = (ItemsPanelTemplate)XamlReader.Load("""
            <ItemsPanelTemplate xmlns='http://schemas.microsoft.com/winfx/2006/xaml/presentation'>
                <ItemsStackPanel ItemsUpdatingScrollMode='KeepScrollOffset'/>
            </ItemsPanelTemplate>
            """);
        var list = new ListView { ItemsSource = _rows, ItemTemplate = template, ItemContainerStyle = itemStyle,
            ItemsPanel = itemsPanel, SelectionMode = ListViewSelectionMode.None,
            MaxHeight = 400, MinHeight = 110, IsTabStop = false };
        ScrollViewer.SetHorizontalScrollMode(list, ScrollMode.Disabled);
        ScrollViewer.SetHorizontalScrollBarVisibility(list, ScrollBarVisibility.Disabled);
        var minimumWidth = widths.Sum() + 16;
        var panel = new StackPanel { Width = minimumWidth };
        panel.Children.Add(new Border { Style = MainWindow.ThemeStyle("ResultsHeaderStyle"), Child = header });
        panel.Children.Add(list);
        var scroll = new ScrollViewer
        {
            Content = panel, HorizontalContentAlignment = HorizontalAlignment.Left,
            HorizontalScrollBarVisibility = ScrollBarVisibility.Auto, HorizontalScrollMode = ScrollMode.Enabled,
            VerticalScrollBarVisibility = ScrollBarVisibility.Disabled, VerticalScrollMode = ScrollMode.Disabled
        };
        scroll.SizeChanged += (_, args) => panel.Width = Math.Max(minimumWidth, args.NewSize.Width);
        View = new Border { Style = MainWindow.ThemeStyle("ResultsFrameStyle"), Child = scroll };
    }

    internal void Set(IEnumerable<string[]> rows)
    {
        _rows.Clear();
        foreach (var row in rows) _rows.Add(row);
    }

    internal void Bind<T>(ObservableCollection<T> source, Func<T, string[]> project)
    {
        source.CollectionChanged += (_, args) =>
        {
            switch (args.Action)
            {
                case NotifyCollectionChangedAction.Add: _rows.Add(project(source[args.NewStartingIndex])); break;
                case NotifyCollectionChangedAction.Replace: _rows[args.NewStartingIndex] = project(source[args.NewStartingIndex]); break;
                default: Set(source.Select(project)); break;
            }
        };
        Set(source.Select(project));
    }
}
