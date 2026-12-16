using System.Diagnostics;
using System.Net;
using System.Text.Json;
using System.Net.NetworkInformation;
using System.Net.Sockets;

namespace LanternNetwork.WinUI;

internal sealed record NetworkAdapterInfo(string Id, string Name, string Ip, int Prefix, string Gateway, bool DhcpEnabled);
internal sealed record StaticNetworkProfile(string Address, int PrefixLength, string Gateway, string DnsServers, bool IsManual = true);
internal sealed record NetworkProfile(string Name, string InterfaceId, string InterfaceName, string Mode, string Address, int PrefixLength, string Gateway, string DnsServers, List<StaticNetworkProfile> AdditionalAddresses);
internal sealed record NetworkInterfaceState(string InterfaceId, string InterfaceName, bool DhcpEnabled, List<StaticNetworkProfile> Addresses);

internal sealed class NetworkConfiguration
{
    private static readonly JsonSerializerOptions JsonOptions = new() { WriteIndented = true };
    private readonly string _storagePath = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
        "Soso Network Tools", "network-profiles.json");

    internal async Task<List<NetworkProfile>> LoadAsync(CancellationToken token = default)
    {
        if (!File.Exists(_storagePath)) return [];
        await using var stream = File.OpenRead(_storagePath);
        return await JsonSerializer.DeserializeAsync<List<NetworkProfile>>(stream, JsonOptions, token) ?? [];
    }

    internal async Task SaveAsync(List<NetworkProfile> profiles, CancellationToken token = default)
    {
        var folder = Path.GetDirectoryName(_storagePath)!;
        Directory.CreateDirectory(folder);
        var temp = _storagePath + ".tmp";
        await using (var stream = File.Create(temp))
            await JsonSerializer.SerializeAsync(stream, profiles, JsonOptions, token);
        File.Move(temp, _storagePath, true);
    }

    internal static List<NetworkAdapterInfo> GetAdapters()
    {
        var result = new List<NetworkAdapterInfo>();
        foreach (var adapter in NetworkInterface.GetAllNetworkInterfaces())
        {
            if (adapter.NetworkInterfaceType is NetworkInterfaceType.Loopback or NetworkInterfaceType.Tunnel) continue;
            try
            {
                var properties = adapter.GetIPProperties();
                var unicast = properties.UnicastAddresses.FirstOrDefault(item => item.Address.AddressFamily == System.Net.Sockets.AddressFamily.InterNetwork && !item.Address.Equals(IPAddress.Loopback));
                var gateway = properties.GatewayAddresses.Select(item => item.Address).FirstOrDefault(item => item.AddressFamily == System.Net.Sockets.AddressFamily.InterNetwork)?.ToString() ?? "";
                var dhcp = properties.GetIPv4Properties()?.IsDhcpEnabled ?? false;
                result.Add(new NetworkAdapterInfo(adapter.Id, adapter.Name, unicast?.Address.ToString() ?? "无 IPv4 地址", unicast?.PrefixLength ?? 0, gateway, dhcp));
            }
            catch (NetworkInformationException) { }
            catch (InvalidOperationException) { }
        }
        return result;
    }

    internal Task<NetworkInterfaceState> ReadCurrentAsync(string interfaceName, string interfaceId, CancellationToken token = default) =>
        Task.Run(() =>
        {
            token.ThrowIfCancellationRequested();
            var adapter = NetworkInterface.GetAllNetworkInterfaces().FirstOrDefault(item => item.Id == interfaceId)
                ?? throw new InvalidOperationException("找不到该网络适配器。");
            var properties = adapter.GetIPProperties();
            var gateway = properties.GatewayAddresses.Select(item => item.Address)
                .FirstOrDefault(item => item.AddressFamily == System.Net.Sockets.AddressFamily.InterNetwork)?.ToString() ?? "";
            var dns = string.Join(", ", properties.DnsAddresses.Where(item => item.AddressFamily == System.Net.Sockets.AddressFamily.InterNetwork).Select(item => item.ToString()));
            var addresses = properties.UnicastAddresses
                .Where(item => item.Address.AddressFamily == System.Net.Sockets.AddressFamily.InterNetwork && !item.Address.Equals(IPAddress.Loopback))
                .Select(item => new StaticNetworkProfile(item.Address.ToString(), item.PrefixLength, gateway, dns,
                    item.PrefixOrigin == PrefixOrigin.Manual)).ToList();
            var dhcp = adapter.GetIPProperties().GetIPv4Properties()?.IsDhcpEnabled ?? false;
            return new NetworkInterfaceState(interfaceId, adapter.Name, dhcp, addresses);
        }, token);

    internal Task ApplyAsync(NetworkProfile profile, CancellationToken token = default) => Task.Run(() =>
    {
        token.ThrowIfCancellationRequested();
        if (profile.Mode == "DHCP")
        {
            RunNetsh($"interface ipv4 set address name={QuoteNetsh(profile.InterfaceName)} source=dhcp");
            RunNetsh($"interface ipv4 set dnsservers name={QuoteNetsh(profile.InterfaceName)} source=dhcp");
            return;
        }

        var addresses = new[] { new StaticNetworkProfile(profile.Address, profile.PrefixLength, profile.Gateway, profile.DnsServers) }
            .Concat(profile.AdditionalAddresses ?? []).ToArray();
        if (addresses.Length == 0) throw new InvalidOperationException("固定 IP 方案至少需要一个 IPv4 地址。");
        foreach (var item in addresses) ValidateAddress(item);
        var primary = addresses[0];
        var gateway = primary.Gateway.Length == 0 ? "none" : primary.Gateway;
        RunNetsh($"interface ipv4 set address name={QuoteNetsh(profile.InterfaceName)} source=static address={primary.Address} mask={PrefixToMask(primary.PrefixLength)} gateway={gateway} gwmetric=1 store=persistent");
        foreach (var item in addresses.Skip(1))
            RunNetsh($"interface ipv4 add address name={QuoteNetsh(profile.InterfaceName)} address={item.Address} mask={PrefixToMask(item.PrefixLength)} store=persistent");
        var dns = primary.DnsServers.Split([',', ';', ' '], StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);
        if (dns.Length > 0)
        {
            RunNetsh($"interface ipv4 set dnsservers name={QuoteNetsh(profile.InterfaceName)} static {dns[0]} primary validate=no");
            for (var i = 1; i < dns.Length; i++)
            {
                if (!ScanRange.TryIpv4(dns[i], out _)) throw new ArgumentException($"DNS 地址格式无效：{dns[i]}");
                RunNetsh($"interface ipv4 add dnsservers name={QuoteNetsh(profile.InterfaceName)} address={dns[i]} index={i + 1} validate=no");
            }
        }
        else RunNetsh($"interface ipv4 set dnsservers name={QuoteNetsh(profile.InterfaceName)} static none validate=no");
    }, token);

    internal Task AddAddressAsync(string interfaceName, StaticNetworkProfile address, CancellationToken token = default) => Task.Run(() =>
    {
        ValidateAddress(address);
        RunNetsh($"interface ipv4 add address name={QuoteNetsh(interfaceName)} address={address.Address} mask={PrefixToMask(address.PrefixLength)} store=persistent");
    }, token);

    internal async Task RemoveAddressAsync(string interfaceId, string address, CancellationToken token = default)
    {
        if (!ScanRange.TryIpv4(address, out _)) throw new ArgumentException("地址必须是有效 IPv4。");
        var adapter = NetworkInterface.GetAllNetworkInterfaces().FirstOrDefault(item => item.Id == interfaceId)
            ?? throw new InvalidOperationException("找不到目标网络适配器。");
        var index = adapter.GetIPProperties().GetIPv4Properties()?.Index
            ?? throw new InvalidOperationException("无法读取目标网络适配器的 IPv4 接口编号。");
        var addresses = adapter.GetIPProperties().UnicastAddresses;
        var current = addresses.FirstOrDefault(item => item.Address.ToString() == address);
        if (current is null) return;
        if (current.PrefixOrigin != PrefixOrigin.Manual)
            throw new InvalidOperationException($"{address} 是 Windows 自动分配的地址。要更换它，请切换此网卡的网络方案。");
        if (addresses.Count(item => item.Address.AddressFamily == AddressFamily.InterNetwork) < 2)
            throw new InvalidOperationException("这是该网卡唯一的 IPv4 地址。要更换它，请应用另一套网络方案。");

        string? commandError = null;
        try
        {
            await Task.Run(() =>
            {
                using var process = new Process { StartInfo = new ProcessStartInfo
                {
                    FileName = Path.Combine(Environment.SystemDirectory, "WindowsPowerShell", "v1.0", "powershell.exe"),
                    UseShellExecute = false, CreateNoWindow = true, WindowStyle = ProcessWindowStyle.Hidden,
                    RedirectStandardOutput = true, RedirectStandardError = true
                } };
                process.StartInfo.ArgumentList.Add("-NoProfile");
                process.StartInfo.ArgumentList.Add("-NonInteractive");
                process.StartInfo.ArgumentList.Add("-Command");
                process.StartInfo.ArgumentList.Add($$"""
                    $ErrorActionPreference = 'Stop'
                    $env:PSModulePath = Join-Path $PSHOME 'Modules'
                    foreach ($store in 'PersistentStore', 'ActiveStore') {
                        $entries = Get-NetIPAddress -PolicyStore $store |
                            Where-Object { $_.InterfaceIndex -eq {{index}} -and $_.IPAddress -eq '{{address}}' -and $_.AddressFamily -eq 'IPv4' }
                        foreach ($entry in $entries) {
                            if ($entry.PrefixOrigin -ne 'Manual') { exit 2 }
                            Remove-NetIPAddress -InputObject $entry -Confirm:$false
                        }
                    }
                    """);
                process.Start();
                var stdout = process.StandardOutput.ReadToEndAsync();
                var stderr = process.StandardError.ReadToEndAsync();
                if (!process.WaitForExit(30000)) { process.Kill(true); throw new TimeoutException("等待 Windows 删除 IP 地址超时。"); }
                if (process.ExitCode == 2) throw new InvalidOperationException("地址已变为自动分配，Windows 保留了该地址。");
                if (process.ExitCode != 0) throw new InvalidOperationException((stderr.GetAwaiter().GetResult() + " " + stdout.GetAwaiter().GetResult()).Trim());
            }, token);
        }
        catch (Exception error) { commandError = error.Message; }

        for (var attempt = 0; attempt < 20; attempt++)
        {
            token.ThrowIfCancellationRequested();
            await Task.Delay(250, token);
            var latest = NetworkInterface.GetAllNetworkInterfaces().FirstOrDefault(item => item.Id == interfaceId);
            if (latest is null) throw new InvalidOperationException("网卡已断开，无法确认地址移除结果。");
            if (commandError is null && !latest.GetIPProperties().UnicastAddresses.Any(item => item.Address.ToString() == address)) return;
            if (commandError is not null) break;
        }
        throw new InvalidOperationException(commandError is null
            ? $"Windows 返回了删除结果，但 {address} 仍配置在网卡上；请刷新后重试。"
            : $"Windows 未能移除 {address}：{commandError}");
    }

    private static void ValidateAddress(StaticNetworkProfile address)
    {
        if (!ScanRange.TryIpv4(address.Address, out _) || address.PrefixLength is < 1 or > 32)
            throw new ArgumentException("IP 必须是有效 IPv4，前缀长度须在 1–32 之间。");
        if (address.Gateway.Length > 0 && !ScanRange.TryIpv4(address.Gateway, out _))
            throw new ArgumentException("网关必须是有效 IPv4 地址。");
        foreach (var dns in address.DnsServers.Split([',', ';', ' '], StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries))
            if (!ScanRange.TryIpv4(dns, out _)) throw new ArgumentException($"DNS 地址格式无效：{dns}");
    }

    private static string PrefixToMask(int prefix)
    {
        var mask = prefix == 0 ? 0u : uint.MaxValue << (32 - prefix);
        return string.Join('.', Enumerable.Range(0, 4).Select(index => (mask >> (24 - index * 8)) & 255));
    }

    private static string QuoteNetsh(string value) => $"\"{value.Replace("\"", "", StringComparison.Ordinal)}\"";

    private static string RunNetsh(string arguments)
    {
        using var process = new Process { StartInfo = new ProcessStartInfo
        {
            FileName = Path.Combine(Environment.SystemDirectory, "netsh.exe"), Arguments = arguments,
            UseShellExecute = false, CreateNoWindow = true, WindowStyle = ProcessWindowStyle.Hidden,
            RedirectStandardOutput = true, RedirectStandardError = true, StandardOutputEncoding = System.Text.Encoding.UTF8
        } };
        process.Start();
        var stdout = process.StandardOutput.ReadToEnd();
        var stderr = process.StandardError.ReadToEnd();
        process.WaitForExit(30000);
        if (!process.HasExited) { process.Kill(true); throw new TimeoutException("netsh 配置操作超时。"); }
        if (process.ExitCode != 0) throw new InvalidOperationException((stderr + " " + stdout).Trim());
        return stdout;
    }
}
