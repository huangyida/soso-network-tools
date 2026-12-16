using System.Collections.ObjectModel;
using System.Net;
using System.Text.Json;
using LanternNetwork.Wpf;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;

namespace LanternNetwork.WinUI;

internal sealed partial class MainWindow
{
    private sealed record AddressRow(string Address, int PrefixLength, string Gateway, string DnsServers, bool IsManual = true)
    {
        public override string ToString() => $"{Address}/{PrefixLength}" + (IsManual ? "" : "  ·  自动分配") +
            (Gateway.Length > 0 ? $"  ·  网关 {Gateway}" : "");
    }

    private readonly ObservableCollection<NetworkProfile> _savedProfiles = [];
    private readonly ObservableCollection<AddressRow> _currentAddresses = [];
    private ListView? _activityList;
    private readonly NetworkActivityLog _activityLog = new();
    private ComboBox? _profileAdapterBox;
    private ComboBox? _profileSelectBox;
    private ListView? _addressList;
    private Button? _applyProfileButton;
    private Button? _removeCurrentAddressButton;

    private UIElement NetworkProfiles()
    {
        _profileAdapterBox = new ComboBox { Header = Text("目标网络适配器"), FontFamily = BodyFont };
        _profileSelectBox = new ComboBox { Header = Text("已保存方案"), FontFamily = BodyFont, DisplayMemberPath = "Name" };
        var status = Text("选择适配器以读取当前网络配置。", muted: true);
        var name = Input("方案名称", "", "例如：实验设备 A");
        var dhcp = new RadioButton { Content = "自动获取（DHCP）", IsChecked = true, FontFamily = BodyFont, GroupName = "ProfileMode" };
        var fixedIp = new RadioButton { Content = "使用固定 IPv4", FontFamily = BodyFont, GroupName = "ProfileMode" };
        var address = Input("主 IPv4 地址", "", "192.168.10.20");
        var prefix = Input("前缀长度", "24", "24");
        var gateway = Input("默认网关", "", "192.168.10.1");
        var dns = Input("DNS 服务器", "", "192.168.10.1, 1.1.1.1");
        var extraAddress = Input("附加 IPv4 地址", "", "192.168.20.20");
        var extraPrefix = Input("前缀长度", "24", "24");
        var extras = new ObservableCollection<AddressRow>();
        var extraList = new ListView { MaxHeight = 140, MinHeight = 40,
            SelectionMode = ListViewSelectionMode.Single, FontFamily = BodyFont };
        extraList.ItemsSource = extras.Select(row => row.ToString()).ToList();
        var addExtra = Button("添加附加地址");
        addExtra.Click += (_, _) =>
        {
            try
            {
                var ip = Target(extraAddress);
                var bits = Number(extraPrefix, 1, 32);
                if (!ScanRange.TryIpv4(ip, out _)) throw new ArgumentException("请输入有效 IPv4 地址。");
                if (extras.Any(item => item.Address == ip)) throw new ArgumentException("这个地址已在列表中。");
                extras.Add(new AddressRow(ip, bits, "", ""));
                extraList.ItemsSource = extras.Select(row => row.ToString()).ToList();
                extraAddress.Text = "";
            }
            catch (Exception error) { status.Text = error.Message; }
        };
        var removeExtra = Button("移除选中地址");
        removeExtra.Click += (_, _) =>
        {
            if (extraList.SelectedIndex >= 0 && extraList.SelectedIndex < extras.Count) extras.RemoveAt(extraList.SelectedIndex);
            extraList.ItemsSource = extras.Select(row => row.ToString()).ToList();
        };
        var staticOptions = Form(Fields(address, prefix), Fields(gateway, dns),
            Text("固定方案可包含多个同时生效的 IPv4 地址。", muted: true),
            Fields(extraAddress, extraPrefix), Actions(addExtra, removeExtra), extraList);
        staticOptions.Visibility = Visibility.Collapsed;
        fixedIp.Checked += (_, _) => staticOptions.Visibility = Visibility.Visible;
        dhcp.Checked += (_, _) => staticOptions.Visibility = Visibility.Collapsed;

        _addressList = new ListView { MaxHeight = 190, MinHeight = 44,
            SelectionMode = ListViewSelectionMode.Single, FontFamily = BodyFont };
        var refresh = Button("读取当前配置");
        refresh.Click += async (_, _) => await ReadCurrentProfile(_profileAdapterBox, status);
        var currentAddress = Input("要添加到网卡的 IPv4", "", "192.168.20.20");
        var currentPrefix = Input("前缀长度", "24", "24");
        var addCurrentAddress = Button("添加到当前网卡");
        addCurrentAddress.Click += async (_, _) =>
        {
            try
            {
                var selected = (_profileAdapterBox.SelectedItem as ComboBoxItem)?.Tag?.ToString();
                var adapter = _allAdapters.FirstOrDefault(item => item.Id == selected) ?? throw new InvalidOperationException("请先选择网卡。");
                var ip = Target(currentAddress);
                var bits = Number(currentPrefix, 1, 32);
                if (_currentAddresses.Any(item => item.Address == ip)) throw new ArgumentException("该地址已配置在此网卡上。");
                var state = await _networkConfiguration.ReadCurrentAsync(adapter.Name, adapter.Id);
                await SavePreviousState(state);
                await _networkConfiguration.AddAddressAsync(adapter.Name, new StaticNetworkProfile(ip, bits, "", ""));
                await ReadCurrentProfile(_profileAdapterBox, status);
                status.Text = $"已向 {adapter.Name} 添加 {ip}/{bits}。";
                await LogActivity(status.Text);
            }
            catch (Exception error)
            {
                status.Text = $"添加失败：{ExplainNetworkError(error.Message)}";
                await LogActivity($"向网卡添加 IPv4 地址失败。{status.Text}", "error");
            }
        };
        _removeCurrentAddressButton = Button("移除选中地址");
        _removeCurrentAddressButton.Click += async (_, _) =>
        {
            _removeCurrentAddressButton.IsEnabled = false;
            addCurrentAddress.IsEnabled = false;
            var target = "选中的 IPv4 地址";
            try
            {
                if (_addressList?.SelectedIndex is not int selectedIndex || selectedIndex < 0 || selectedIndex >= _currentAddresses.Count)
                    throw new InvalidOperationException("请先在当前地址列表中选中一项。");
                var addressRow = _currentAddresses[selectedIndex];
                var selected = (_profileAdapterBox.SelectedItem as ComboBoxItem)?.Tag?.ToString();
                var adapter = _allAdapters.FirstOrDefault(item => item.Id == selected) ?? throw new InvalidOperationException("请先选择网卡。");
                target = $"网卡“{adapter.Name}”上的 {addressRow.Address}";
                var state = await _networkConfiguration.ReadCurrentAsync(adapter.Name, adapter.Id);
                if (state.Addresses.Any(item => item.Address == addressRow.Address)) await SavePreviousState(state);
                await _networkConfiguration.RemoveAddressAsync(adapter.Id, addressRow.Address);
                await RefreshAdapters(_scanStatus);
                await ReadCurrentProfile(_profileAdapterBox, status);
                status.Text = $"已从 {adapter.Name} 移除 {addressRow.Address}。";
                await LogActivity(status.Text);
            }
            catch (Exception error)
            {
                await ReadCurrentProfile(_profileAdapterBox, status);
                status.Text = $"移除失败：{ExplainNetworkError(error.Message)}";
                await LogActivity($"未能移除{target}。{ExplainNetworkError(error.Message)}", "error");
            }
            finally
            {
                _removeCurrentAddressButton.IsEnabled = true;
                addCurrentAddress.IsEnabled = true;
            }
        };
        _applyProfileButton = Button("应用选中方案", true);
        _applyProfileButton.IsEnabled = false;
        _profileSelectBox.SelectionChanged += (_, _) => _applyProfileButton.IsEnabled = _profileSelectBox.SelectedItem is NetworkProfile;
        _applyProfileButton.Click += async (_, _) => await ApplySelectedProfile(_profileAdapterBox, _profileSelectBox, status);
        var save = Button("保存方案");
        save.Click += async (_, _) =>
        {
            try
            {
                var selectedTag = (_profileAdapterBox.SelectedItem as ComboBoxItem)?.Tag?.ToString();
                var adapter = _allAdapters.FirstOrDefault(item => item.Id == selectedTag) ?? throw new InvalidOperationException("请先选择网络适配器。");
                var profileName = name.Text.Trim();
                if (profileName.Length == 0) throw new ArgumentException("请填写方案名称。");
                var useStatic = fixedIp.IsChecked == true;
                var ip = useStatic ? Target(address) : "";
                var bits = useStatic ? Number(prefix, 1, 32) : 0;
                var route = useStatic ? gateway.Text.Trim() : "";
                var resolver = useStatic ? dns.Text.Trim() : "";
                var additional = useStatic ? extras.Select(item => new StaticNetworkProfile(item.Address, item.PrefixLength, "", "")).ToList() : [];
                var profile = new NetworkProfile(profileName, adapter.Id, adapter.Name, useStatic ? "Static" : "DHCP",
                    ip, bits, route, resolver, additional);
                if (useStatic && (!ScanRange.TryIpv4(ip, out _) || (route.Length > 0 && !ScanRange.TryIpv4(route, out _))))
                    throw new ArgumentException("请检查主 IPv4 和网关地址格式。");
                if (useStatic)
                    foreach (var server in resolver.Split([',', ';', ' '], StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries))
                        if (!ScanRange.TryIpv4(server, out _)) throw new ArgumentException($"DNS 地址格式无效：{server}");
                var collision = _savedProfiles.FirstOrDefault(existing => existing.InterfaceId == adapter.Id && existing.Name.Equals(profileName, StringComparison.OrdinalIgnoreCase));
                if (collision is not null) _savedProfiles.Remove(collision);
                _savedProfiles.Add(profile);
                _profileSelectBox.ItemsSource = null;
                _profileSelectBox.ItemsSource = _savedProfiles.Where(item => item.InterfaceId == adapter.Id).ToList();
                _profileSelectBox.SelectedItem = profile;
                await _networkConfiguration.SaveAsync(_savedProfiles.ToList());
                status.Text = $"方案“{profileName}”已保存到当前用户配置。";
                await LogActivity($"已为网卡 {adapter.Name} 保存方案“{profileName}”（{(useStatic ? "固定 IPv4" : "DHCP")}）。");
            }
            catch (Exception error)
            {
                status.Text = error.Message;
                await LogActivity($"保存网络方案失败。{error.Message}", "error");
            }
        };
        var delete = Button("删除方案");
        delete.Click += async (_, _) =>
        {
            if (_profileSelectBox.SelectedItem is not NetworkProfile selected) return;
            try
            {
                await _networkConfiguration.SaveAsync(_savedProfiles.Where(item => item != selected).ToList());
                _savedProfiles.Remove(selected);
                _profileSelectBox.ItemsSource = _savedProfiles.Where(item => item.InterfaceId == selected.InterfaceId).ToList();
                status.Text = $"方案“{selected.Name}”已删除。";
                await LogActivity(status.Text);
            }
            catch (Exception error)
            {
                status.Text = $"无法删除方案“{selected.Name}”。{error.Message}";
                await LogActivity(status.Text, "error");
            }
        };

        _profileAdapterBox.SelectionChanged += async (_, _) =>
        {
            _currentAddresses.Clear();
            _addressList.ItemsSource = null;
            if (_profileAdapterBox.SelectedItem is not ComboBoxItem item || item.Tag?.ToString() is not string id) return;
            var adapter = _allAdapters.FirstOrDefault(candidate => candidate.Id == id);
            if (adapter is null) return;
            _profileSelectBox.ItemsSource = _savedProfiles.Where(profile => profile.InterfaceId == adapter.Id).ToList();
            _profileSelectBox.SelectedIndex = -1;
            await ReadCurrentProfile(_profileAdapterBox, status);
        };

        _ = LoadSavedProfiles();
        var modeChoices = Form(dhcp, fixedIp);
        _activityList = new ListView { MaxHeight = 260, MinHeight = 70, FontFamily = BodyFont,
            SelectionMode = ListViewSelectionMode.None };
        _ = LoadActivityLog();
        var refreshActivity = Button("刷新日志");
        refreshActivity.Click += async (_, _) => await LoadActivityLog();
        var restore = AttachRestore(Button("恢复上次配置"), status);
        return Page("网络方案", "按适配器保存并切换 DHCP/固定 IP；固定方案可同时配置多个 IPv4 地址。",
            Card("适配器与当前状态", "配置修改仅作用于选中的网卡。", _profileAdapterBox, _addressList, Fields(currentAddress, currentPrefix), Actions(refresh, addCurrentAddress, _removeCurrentAddressButton), status),
            Card("保存和切换方案", "切换前会保存当前配置，可随时恢复。", _profileSelectBox, Actions(_applyProfileButton, save, delete)),
            Card("方案内容", "DHCP 适合自动联网；固定 IPv4 适合设备调试。", name, modeChoices, staticOptions),
            Card("恢复上次配置", "保存切换前读取到的 DHCP 或静态地址状态。", Actions(restore)),
            Card("操作日志", "以易读文字记录方案切换、IP 增删和操作结果。日志保存在本机用户配置目录。", Actions(refreshActivity), _activityList));
    }

    private async Task LogActivity(string message, string level = "info")
    {
        try
        {
            await _activityLog.AddAsync(message, level);
            await LoadActivityLog();
        }
        catch (Exception error)
        {
            if (_activityList is not null) _activityList.Header = Text($"{message} 日志未能保存到本机。{error.Message}");
        }
    }

    private async Task LoadActivityLog()
    {
        try
        {
            var entries = await _activityLog.ReadLatestAsync(100);
            if (_activityList is null) return;
            _activityList.Header = null;
            _activityList.ItemsSource = entries.Count == 0 ? new[] { Text("暂无操作记录。", muted: true) }
                : entries.Select(entry => Text($"{entry.Time.ToLocalTime():yyyy-MM-dd HH:mm:ss}  {entry.Message}")).ToArray();
        }
        catch (Exception error)
        {
            if (_activityList is not null) _activityList.Header = Text($"日志读取失败。{error.Message}");
        }
    }

    private static string ExplainNetworkError(string message) => message.Contains("Element not found", StringComparison.OrdinalIgnoreCase)
        ? "Windows 找不到对应的配置条目。请重新读取网卡配置后再试。"
        : message.Contains("access is denied", StringComparison.OrdinalIgnoreCase) || message.Contains("拒绝访问", StringComparison.OrdinalIgnoreCase)
            ? "Windows 拒绝了网卡修改请求。请确认程序已通过管理员权限启动。"
            : message;

    private Button AttachRestore(Button button, TextBlock status)
    {
        button.Click += async (_, _) =>
        {
            try
            {
                var path = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "Soso Network Tools", "last-network-state.json");
                if (!File.Exists(path)) throw new FileNotFoundException("还没有可恢复的切换前配置。");
                var previous = await JsonSerializer.DeserializeAsync<NetworkInterfaceState>(File.OpenRead(path));
                if (previous is null) throw new InvalidDataException("恢复配置文件无法读取。");
                await RestoreNetworkState(previous);
                status.Text = $"已恢复 {previous.InterfaceName} 的先前配置。";
                await LogActivity(status.Text);
            }
            catch (Exception error)
            {
                status.Text = $"恢复失败：{ExplainNetworkError(error.Message)}";
                await LogActivity(status.Text, "error");
            }
        };
        return button;
    }

    private async Task LoadSavedProfiles()
    {
        try
        {
            var profiles = await _networkConfiguration.LoadAsync();
            _savedProfiles.Clear();
            foreach (var profile in profiles) _savedProfiles.Add(profile);
            if (_profileAdapterBox is null) return;
            _profileAdapterBox.Items.Clear();
            foreach (var adapter in _allAdapters) _profileAdapterBox.Items.Add(new ComboBoxItem
            {
                Content = adapter.Ip == "无 IPv4 地址" ? $"{adapter.Name}   ·   无 IPv4 地址" : $"{adapter.Name}   ·   {adapter.Ip}/{adapter.Prefix}",
                Tag = adapter.Id, FontFamily = BodyFont
            });
            if (_allAdapters.Count > 0)
            {
                var selected = SelectedAdapter;
                var index = selected is null ? 0 : _allAdapters.FindIndex(adapter => adapter.Id == selected.Id);
                _profileAdapterBox.SelectedIndex = Math.Max(0, index);
            }
        }
        catch (Exception error) { if (_addressList is not null) _addressList.Header = error.Message; }
    }

    private async Task ReadCurrentProfile(ComboBox? adapterBox, TextBlock status)
    {
        if (adapterBox?.SelectedItem is not ComboBoxItem selectedItem || selectedItem.Tag?.ToString() is not string selectedTag) return;
        var adapter = _allAdapters.FirstOrDefault(item => item.Id == selectedTag);
        if (adapter is null) return;
        try
        {
            var current = await _networkConfiguration.ReadCurrentAsync(adapter.Name, adapter.Id);
            if (!ReferenceEquals(adapterBox.SelectedItem, selectedItem)) return;
            _currentAddresses.Clear();
            foreach (var address in current.Addresses)
                _currentAddresses.Add(new AddressRow(address.Address, address.PrefixLength, address.Gateway, address.DnsServers, address.IsManual));
            if (_addressList is not null) _addressList.ItemsSource = _currentAddresses.Select(item => item.ToString()).ToList();
            status.Text = $"{adapter.Name} · {(current.DhcpEnabled ? "DHCP" : "固定配置")} · {current.Addresses.Count} 个 IPv4 地址";
        }
        catch (Exception error)
        {
            if (!ReferenceEquals(adapterBox.SelectedItem, selectedItem)) return;
            _currentAddresses.Clear();
            if (_addressList is not null) _addressList.ItemsSource = null;
            status.Text = $"读取配置失败：{error.Message}";
        }
    }

    private async Task ApplySelectedProfile(ComboBox? adapterBox, ComboBox? profileBox, TextBlock status)
    {
        if (adapterBox?.SelectedItem is not ComboBoxItem adapterItem || adapterItem.Tag?.ToString() is not string id || profileBox?.SelectedItem is not NetworkProfile profile) return;
        var adapter = _allAdapters.FirstOrDefault(candidate => candidate.Id == id);
        if (adapter is null) return;
        var dialog = new ContentDialog { XamlRoot = adapterBox.XamlRoot, Title = "应用网络方案？", FontFamily = BodyFont,
            Content = Text($"网卡：{adapter.Name}\n方案：{profile.Name}\n模式：{(profile.Mode == "DHCP" ? "自动获取" : $"固定 IP {profile.Address}/{profile.PrefixLength}，附加地址 {profile.AdditionalAddresses.Count} 个")}\n切换过程中此网卡连接会短暂中断。"),
            PrimaryButtonText = "应用", CloseButtonText = "取消", DefaultButton = ContentDialogButton.Close };
        if (await dialog.ShowAsync() != ContentDialogResult.Primary) return;
        try
        {
            status.Text = "正在记录当前配置…";
            var previous = await _networkConfiguration.ReadCurrentAsync(adapter.Name, adapter.Id);
            await SavePreviousState(previous);
            status.Text = "正在应用方案…网卡可能短暂断开。";
            await _networkConfiguration.ApplyAsync(profile);
            await ReadCurrentProfile(adapterBox, status);
            status.Text = $"已应用“{profile.Name}”。如果网络未恢复，可使用“恢复上次配置”。";
            await LogActivity($"已在网卡 {adapter.Name} 应用方案“{profile.Name}”，模式为{(profile.Mode == "DHCP" ? "自动获取地址" : $"固定 IPv4 {profile.Address}/{profile.PrefixLength}，附加地址 {profile.AdditionalAddresses.Count} 个")}。");
        }
        catch (Exception error)
        {
            status.Text = $"应用失败：{ExplainNetworkError(error.Message)}";
            await LogActivity($"应用网络方案“{profile.Name}”失败。{status.Text}", "error");
        }
    }

    private static async Task SavePreviousState(NetworkInterfaceState state)
    {
        var backupPath = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "Soso Network Tools", "last-network-state.json");
        Directory.CreateDirectory(Path.GetDirectoryName(backupPath)!);
        await using var stream = File.Create(backupPath);
        await JsonSerializer.SerializeAsync(stream, state, new JsonSerializerOptions { WriteIndented = true });
    }

    private async Task RestoreNetworkState(NetworkInterfaceState state)
    {
        if (state.DhcpEnabled)
        {
            await Task.Run(() =>
            {
                RunNetshCommand($"interface ipv4 set address name=\"{state.InterfaceName}\" source=dhcp");
                RunNetshCommand($"interface ipv4 set dnsservers name=\"{state.InterfaceName}\" source=dhcp");
            });
            return;
        }
        if (state.Addresses.Count == 0) throw new InvalidOperationException("上次配置没有可恢复的静态地址。");
        var profile = new NetworkProfile("恢复配置", state.InterfaceId, state.InterfaceName, "Static",
            state.Addresses[0].Address, state.Addresses[0].PrefixLength, state.Addresses[0].Gateway,
            state.Addresses[0].DnsServers, state.Addresses.Skip(1).ToList());
        await _networkConfiguration.ApplyAsync(profile);
    }

    private static void RunNetshCommand(string arguments)
    {
        using var process = new System.Diagnostics.Process { StartInfo = new System.Diagnostics.ProcessStartInfo
        {
            FileName = Path.Combine(Environment.SystemDirectory, "netsh.exe"), Arguments = arguments,
            UseShellExecute = false, CreateNoWindow = true, RedirectStandardOutput = true, RedirectStandardError = true
        } };
        process.Start();
        var output = process.StandardOutput.ReadToEnd();
        var error = process.StandardError.ReadToEnd();
        process.WaitForExit();
        if (process.ExitCode != 0) throw new InvalidOperationException((error + " " + output).Trim());
    }
}
