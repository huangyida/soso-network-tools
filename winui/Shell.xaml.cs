using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;

namespace LanternNetwork.WinUI;

public sealed partial class Shell : UserControl
{
    private IReadOnlyList<UIElement>? _pages;

    public Shell() => InitializeComponent();

    internal void SetPages(IReadOnlyList<UIElement> pages)
    {
        _pages = pages;
        PageHost.Content = pages[0];
    }

    internal void SetBrand(UIElement brand)
    {
        BrandHost.Children.Clear();
        BrandHost.Children.Add(brand);
        BrandHost.Visibility = Visibility.Visible;
        Navigation.PaneTitle = null;
    }

    private void OnSelectionChanged(NavigationView sender, NavigationViewSelectionChangedEventArgs args)
    {
        if (_pages is not null && args.SelectedItem is NavigationViewItem item &&
            int.TryParse(item.Tag?.ToString(), out var index)) PageHost.Content = _pages[index];
    }
}
