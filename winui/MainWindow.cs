using System.Collections.ObjectModel;
using System.Text.Json;
using LanternNetwork.Wpf;
using Microsoft.UI.Windowing;
using Microsoft.UI.Xaml.Media.Imaging;
using System.IO;
using System.Runtime.InteropServices;
using Microsoft.UI.Text;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Media;
using Windows.Graphics;

namespace LanternNetwork.WinUI;

internal sealed partial class MainWindow : Window
{
    private sealed record Adapter(string Id, string Name, string Ip, int Prefix, string Gateway)
    {
        public override string ToString() => $"{Name}   ·   {Ip}/{Prefix}";
    }

    internal static FontFamily BodyFont => (FontFamily)Application.Current.Resources["AppBodyFont"];
    private static FontFamily DisplayFont => (FontFamily)Application.Current.Resources["AppDisplayFont"];
    internal static Style ThemeStyle(string name) => (Style)Application.Current.Resources[name];

    [DllImport("user32.dll")]
    private static extern uint GetDpiForWindow(nint window);
    private List<Adapter> _adapters = [];
    private List<NetworkAdapterInfo> _allAdapters = [];
    private Adapter? SelectedAdapter => _adapter.SelectedIndex is var index && index >= 0 && index < _adapters.Count ? _adapters[index] : null;
    private readonly ComboBox _adapter = new() { HorizontalAlignment = HorizontalAlignment.Stretch, MinHeight = 36 };
    private readonly CheckBox _crossSubnet = new() { Content = "跨子网扫描", IsChecked = false };
    private readonly TextBox _cidr = Input("目标 IPv4 网段（CIDR）", "", "例如 192.168.10.0/24");
    private readonly NetworkConfiguration _networkConfiguration = new();
    private Shell? _shell;
    private readonly ObservableCollection<NetworkDiscovery.Device> _devices = [];
    private readonly Dictionary<string, int> _deviceIndexes = [];
    private readonly TextBlock _scanStatus = Text("尚未开始扫描", muted: true);
    private CancellationTokenSource? _scanCancellation;
    private string? _dhcpIp;
    private bool _closed;

    public MainWindow()
    {
        Title = "Soso’ Network Tools";
        var dpi = GetDpiForWindow(WinRT.Interop.WindowNative.GetWindowHandle(this));
        var scale = (dpi == 0 ? 96 : dpi) / 96d;
        var workArea = DisplayArea.GetFromWindowId(AppWindow.Id, DisplayAreaFallback.Primary).WorkArea;
        AppWindow.Resize(new SizeInt32(Math.Min((int)(1220 * scale), workArea.Width),
            Math.Min((int)(820 * scale), workArea.Height)));
        SystemBackdrop = new MicaBackdrop();
        var shell = new Shell();
        _shell = shell;
        shell.SetPages([Overview(), Connectivity(), Ports(), Trace(), Dhcp(), NetworkProfiles()]);
        Content = shell;
        var appWindow = AppWindow;
        appWindow.SetIcon(Path.Combine(AppContext.BaseDirectory, "Assets", "SosoNetwork.ico"));
        shell.Loaded += (_, _) =>
        {
            var title = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 7,
                VerticalAlignment = VerticalAlignment.Center };
            title.Children.Add(new Image
            {
                Source = new BitmapImage(new Uri("ms-appx:///Assets/SosoNetwork-Logo.png")),
                Width = 22, Height = 22, Stretch = Stretch.Uniform
            });
            title.Children.Add(new TextBlock
            {
                Text = "Soso’ Network Tools", FontFamily = BodyFont, FontSize = 12,
                FontWeight = FontWeights.SemiBold, VerticalAlignment = VerticalAlignment.Center,
                MaxWidth = 130, TextTrimming = TextTrimming.CharacterEllipsis
            });
            shell.SetBrand(title);
        };
        Closed += (_, _) => { _closed = true; _scanCancellation?.Cancel(); };
        DispatcherQueue.TryEnqueue(async () => await RefreshAdapters(_scanStatus));
    }

    private static TextBlock Text(string text, double size = 14, bool bold = false, bool muted = false)
    {
        var block = new TextBlock { Text = text, FontFamily = size >= 28 ? DisplayFont : BodyFont,
            FontSize = size, LineHeight = Math.Ceiling(size * 1.4), TextWrapping = TextWrapping.Wrap };
        if (bold) block.FontWeight = FontWeights.SemiBold;
        if (muted) block.Style = ThemeStyle("SecondaryTextStyle");
        return block;
    }

    private static TextBox Input(string label, string value, string placeholder = "") => new()
    {
        Header = Text(label), Text = value, PlaceholderText = placeholder, FontFamily = BodyFont
    };

    private static Button Button(string label, bool primary = false)
    {
        var button = new Button { Content = label, FontFamily = BodyFont };
        if (primary) button.Style = ThemeStyle("AccentButtonStyle");
        return button;
    }

    private static StackPanel Form(params UIElement[] controls)
    {
        var panel = new StackPanel { Spacing = 12 };
        foreach (var control in controls) panel.Children.Add(control);
        return panel;
    }

    private static Grid Fields(params FrameworkElement[] controls) => AdaptiveGrid(208, 2, controls);

    private static Grid AdaptiveGrid(double minColumnWidth, int maxColumns, FrameworkElement[] controls, bool autoColumns = false)
    {
        var grid = new Grid { ColumnSpacing = 8, RowSpacing = 8 };
        foreach (var control in controls) grid.Children.Add(control);
        void Arrange(int columns)
        {
            if (columns == grid.ColumnDefinitions.Count) return;
            grid.ColumnDefinitions.Clear();
            grid.RowDefinitions.Clear();
            for (var i = 0; i < columns; i++)
                grid.ColumnDefinitions.Add(new ColumnDefinition { Width = autoColumns ? GridLength.Auto : new GridLength(1, GridUnitType.Star) });
            for (var i = 0; i < controls.Length; i++)
            {
                if (i % columns == 0) grid.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
                Grid.SetColumn(controls[i], i % columns);
                Grid.SetRow(controls[i], i / columns);
            }
        }
        Arrange(1);
        grid.SizeChanged += (_, args) => Arrange(Math.Clamp(
            (int)((args.NewSize.Width + grid.ColumnSpacing) / (minColumnWidth + grid.ColumnSpacing)), 1, maxColumns));
        return grid;
    }

    private static Border Card(string title, string description, params UIElement[] controls)
    {
        var panel = Form(Text(title, 17, true), Text(description, muted: true));
        foreach (var control in controls) panel.Children.Add(control);
        return new Border { Style = ThemeStyle("SectionCardStyle"), Child = panel };
    }

    private static ScrollViewer Page(string title, string description, params UIElement[] controls)
    {
        var panel = new StackPanel { Spacing = 16, Padding = new Thickness(24), MaxWidth = 1120 };
        panel.Children.Add(Form(Text(title, 32), Text(description, muted: true)));
        foreach (var control in controls) panel.Children.Add(control);
        var viewer = new ScrollViewer { Content = panel, VerticalScrollBarVisibility = ScrollBarVisibility.Auto,
            HorizontalScrollBarVisibility = ScrollBarVisibility.Disabled, HorizontalScrollMode = ScrollMode.Disabled };
        viewer.SizeChanged += (_, args) => panel.Padding = new Thickness(args.NewSize.Width < 540 ? 12 : 24);
        return viewer;
    }

    private static Grid Actions(params Button[] buttons)
    {
        var grid = AdaptiveGrid(112, buttons.Length, buttons, autoColumns: true);
        foreach (var button in buttons) button.HorizontalAlignment = HorizontalAlignment.Left;
        return grid;
    }

    private UIElement Overview()
    {
        _adapter.Header = Text("网络接口");
        Microsoft.UI.Xaml.Automation.AutomationProperties.SetName(_adapter, "网络接口");
        _adapter.FontFamily = BodyFont;
        _crossSubnet.FontFamily = BodyFont;
        _cidr.Visibility = Visibility.Collapsed;
        _cidr.Width = double.NaN;
        _cidr.HorizontalAlignment = HorizontalAlignment.Stretch;
        var routeHint = Text("使用 Windows 现有路由访问目标网段，跨网段探测需要路由和 ICMP 放行。", muted: true);
        routeHint.Visibility = Visibility.Collapsed;
        void SetCrossVisibility() => routeHint.Visibility = _cidr.Visibility =
            _crossSubnet.IsChecked == true ? Visibility.Visible : Visibility.Collapsed;
        _crossSubnet.Checked += (_, _) => SetCrossVisibility();
        _crossSubnet.Unchecked += (_, _) => SetCrossVisibility();
        var scan = Button("开始扫描", true);
        var stop = Button("停止");
        var refresh = Button("刷新接口");
        stop.IsEnabled = false;
        scan.Click += async (_, _) => await ScanNetwork(scan, stop, refresh);
        stop.Click += (_, _) => { stop.IsEnabled = false; _scanCancellation?.Cancel(); };
        refresh.Click += async (_, _) => await RefreshAdapters(_scanStatus);
        var list = new ResultList(["IPv4 地址", "设备类型（推测）", "开放端口依据", "延迟"], [175, 225, 320, 95]);
        list.Bind(_devices, device => [device.Address, device.Type, device.Evidence, $"{device.Latency} ms"]);
        return Page("网络概览", "查看本机网络接口和在线设备。",
            Card("IP 扫描", "默认扫描所选接口所在的 IPv4 子网。", _adapter, _crossSubnet, _cidr, routeHint,
                Actions(scan, stop, refresh), _scanStatus),
            Card("在线设备", "发现的设备会实时显示，类型依据常见开放端口推测。", list.View));
    }

    private async Task RefreshAdapters(TextBlock status)
    {
        try
        {
            var allAdapters = await Task.Run(NetworkConfiguration.GetAdapters);
            _allAdapters = allAdapters;
            var selected = SelectedAdapter;
            var adapters = allAdapters.Where(item => ScanRange.TryIpv4(item.Ip, out _))
                .Select(item => new Adapter(item.Id, item.Name, item.Ip, item.Prefix, item.Gateway)).ToList();
            var preferred = adapters.FirstOrDefault(a => a.Id == selected?.Id && a.Ip == selected.Ip)
                ?? adapters.FirstOrDefault(a => a.Gateway.Length > 0) ?? adapters.FirstOrDefault();
            _adapter.Items.Clear();
            _adapters = adapters;
            foreach (var adapter in adapters) _adapter.Items.Add(new ComboBoxItem { Content = adapter.ToString(), Tag = adapter.Id, FontFamily = BodyFont });
            if (_profileAdapterBox is not null)
            {
                var previousProfileId = (_profileAdapterBox.SelectedItem as ComboBoxItem)?.Tag?.ToString();
                _profileAdapterBox.Items.Clear();
                foreach (var adapter in allAdapters) _profileAdapterBox.Items.Add(new ComboBoxItem
                {
                    Content = adapter.Ip == "无 IPv4 地址" ? $"{adapter.Name}   ·   无 IPv4 地址" : $"{adapter.Name}   ·   {adapter.Ip}/{adapter.Prefix}",
                    Tag = adapter.Id, FontFamily = BodyFont
                });
                var profileIndex = allAdapters.FindIndex(adapter => adapter.Id == previousProfileId);
                if (profileIndex < 0 && preferred is not null)
                    profileIndex = allAdapters.FindIndex(adapter => adapter.Id == preferred.Id);
                _profileAdapterBox.SelectedIndex = allAdapters.Count == 0 ? -1 : Math.Max(0, profileIndex);
            }
            _adapter.SelectedIndex = preferred is null ? -1 : adapters.IndexOf(preferred);
            status.Text = $"已发现 {adapters.Count} 个 IPv4 接口";
        }
        catch (Exception error) { status.Text = $"读取接口失败。{error.Message}"; }
    }

    private async Task ScanNetwork(Button scan, Button stop, Button refresh)
    {
        if (_scanCancellation is not null) return;
        ScanRange range;
        try
        {
            if (_crossSubnet.IsChecked == true) range = ScanRange.Parse(_cidr.Text);
            else if (SelectedAdapter is Adapter adapter)
                range = ScanRange.Parse($"{adapter.Ip}/{adapter.Prefix}");
            else throw new InvalidOperationException("请选择一个 IPv4 网络接口。");
        }
        catch (Exception error) { _scanStatus.Text = error.Message; return; }
        using var cancellation = new CancellationTokenSource();
        _scanCancellation = cancellation;
        var discovery = new NetworkDiscovery(range);
        _devices.Clear();
        _deviceIndexes.Clear();
        scan.IsEnabled = refresh.IsEnabled = _adapter.IsEnabled = _cidr.IsEnabled = _crossSubnet.IsEnabled = false;
        stop.IsEnabled = true;
        _scanStatus.Text = $"准备探测 {range.Count:N0} 个地址…";
        void Update()
        {
            if (_closed) return;
            while (discovery.Updates.TryDequeue(out var row))
            {
                if (_deviceIndexes.TryGetValue(row.Address, out var index)) _devices[index] = row;
                else { _deviceIndexes.Add(row.Address, _devices.Count); _devices.Add(row); }
            }
            _scanStatus.Text = $"已探测 {discovery.Completed:N0} / {range.Count:N0} 个地址 · 发现 {_devices.Count:N0} 台设备";
        }
        var timer = DispatcherQueue.CreateTimer();
        timer.Interval = TimeSpan.FromMilliseconds(120);
        timer.Tick += (_, _) => Update();
        timer.Start();
        var state = "扫描完成";
        try { await discovery.RunAsync(cancellation.Token); }
        catch (OperationCanceledException) { state = "扫描已停止"; }
        catch (Exception error) { state = $"扫描失败。{error.Message}"; }
        finally
        {
            timer.Stop();
            _scanCancellation = null;
            if (!_closed)
            {
                Update();
                for (var i = 0; i < _devices.Count; i++)
                    if (_devices[i].Type == "识别中…") _devices[i] = _devices[i] with { Type = "未识别", Evidence = "端口检查未完成" };
                _scanStatus.Text = $"{state} · 探测 {discovery.Completed:N0}/{range.Count:N0} 个地址 · 发现 {_devices.Count:N0} 台设备";
                scan.IsEnabled = refresh.IsEnabled = _adapter.IsEnabled = _cidr.IsEnabled = _crossSubnet.IsEnabled = true;
                stop.IsEnabled = false;
            }
        }
    }

    private static string Value(JsonElement row, string key) => row.TryGetProperty(key, out var value) ? value.ToString() : "";
    private static void CheckError(JsonElement row)
    {
        if (row.ValueKind == JsonValueKind.Object && row.TryGetProperty("error", out var error))
            throw new InvalidOperationException(error.ToString());
    }

    private static int Number(TextBox input, int min, int max)
    {
        if (!int.TryParse(input.Text, out var number) || number < min || number > max)
            throw new ArgumentException($"{((TextBlock)input.Header).Text}须在 {min}–{max} 之间。");
        return number;
    }

    private static string Target(TextBox input)
    {
        var value = input.Text.Trim();
        return value.Length > 0 ? value : throw new ArgumentException("请输入目标 IP 或主机名。");
    }

    private static Button Command(string label, TextBlock status, Func<Task> run)
    {
        var button = Button(label, true);
        button.Click += async (_, _) =>
        {
            button.IsEnabled = false;
            status.Text = "正在处理…";
            try { await run(); }
            catch (Exception error) { status.Text = error.Message; }
            finally { button.IsEnabled = true; }
        };
        return button;
    }
}
