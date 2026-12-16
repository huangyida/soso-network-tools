using System.Net;
using System.Text.Json;
using LanternNetwork.Wpf;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;

namespace LanternNetwork.WinUI;

internal sealed partial class MainWindow
{
    private UIElement Connectivity()
    {
        var host = Input("主机或 IP", "", "例如 192.168.1.10");
        var port = Input("TCP 端口", "443");
        var timeout = Input("超时（毫秒）", "3000");
        var status = Text("等待检测", muted: true);
        var run = Command("测试连接", status, async () =>
        {
            var target = Target(host);
            var number = Number(port, 1, 65535);
            var wait = Number(timeout, 100, 10000);
            using var document = await Task.Run(() => NativeBridge.Check(target, number, wait));
            var row = document.RootElement;
            CheckError(row);
            var message = Value(row, "status") switch
            {
                "connected" => $"连接成功，耗时 {Value(row, "latencyMs")} ms",
                "ConnectionRefused" => "连接被拒绝，请检查服务监听和防火墙规则。",
                "TimedOut" or "refused_or_timeout" => "等待超时，目标未返回 TCP 响应。",
                "HostNotFound" or "NoData" or "TryAgain" or "NameResolutionFailure" => "域名解析失败，请检查主机名和 DNS。",
                "HostUnreachable" or "NetworkUnreachable" => "目标不可达，请检查路由。",
                var other => $"连接失败（{other}）。"
            };
            status.Text = $"{target}:{number} · {message}";
        });
        var https = Button("HTTPS · 443");
        var dns = Button("DNS · 53");
        var ssh = Button("SSH · 22");
        https.Click += (_, _) => port.Text = "443";
        dns.Click += (_, _) => port.Text = "53";
        ssh.Click += (_, _) => port.Text = "22";
        return Page("端口连通性", "对指定地址发起一次 TCP 连接。",
            Card("连接参数", "支持 IPv4 地址和主机名。", Fields(host, port, timeout), Actions(run, https, dns, ssh)),
            Card("检测结果", "显示连接状态和失败原因。", status));
    }

    private UIElement Ports()
    {
        var host = Input("目标 IPv4", "");
        var first = Input("起始端口", "1");
        var last = Input("结束端口", "1024");
        var timeout = Input("单端口超时（毫秒）", "250");
        var status = Text("等待扫描", muted: true);
        var list = new ResultList(["端口", "协议", "常见用途"], [110, 110, 300]);
        var run = Command("开始扫描", status, async () =>
        {
            if (!ScanRange.TryIpv4(Target(host), out var address)) throw new ArgumentException("请输入有效的 IPv4 地址。");
            var start = Number(first, 1, 65535);
            var end = Number(last, start, 65535);
            var wait = Number(timeout, 50, 5000);
            list.Set([]);
            using var document = await Task.Run(() => NativeBridge.Scan(address.ToString(), start, end, wait));
            var root = document.RootElement;
            CheckError(root);
            var rows = root.GetProperty("open").EnumerateArray().Select(row =>
            {
                var number = row.GetInt32();
                var service = number switch { 22 => "SSH", 53 => "DNS", 80 => "HTTP", 443 => "HTTPS", 445 => "SMB", 3389 => "RDP", 8080 or 8088 or 8888 => "HTTP / 应用服务", 8443 => "HTTPS 备用端口", _ => "未知用途" };
                return new[] { number.ToString(), "TCP", service };
            }).ToArray();
            list.Set(rows);
            status.Text = $"已检查 {Value(root, "checked")} 个端口 · 开放 {rows.Length} 个";
        });
        var dev = Button("开发端口");
        var all = Button("全部端口");
        dev.Click += (_, _) => { first.Text = "8000"; last.Text = "9000"; };
        all.Click += (_, _) => { first.Text = "1"; last.Text = "65535"; };
        return Page("端口扫描", "扫描指定设备的 TCP 端口，支持 1–65535。",
            Card("扫描参数", "8000–9000 预设包含 8088。", Fields(host, timeout, first, last), Actions(run, dev, all)),
            Card("开放端口", "用途按常见端口号提示。", status, list.View));
    }

    private UIElement Trace()
    {
        var host = Input("目标主机或 IP", "");
        var status = Text("等待追踪", muted: true);
        var list = new ResultList(["跳数", "节点 IP", "反向 DNS", "延迟", "状态"], [70, 180, 230, 90, 130]);
        var run = Command("开始追踪", status, async () =>
        {
            var target = Target(host);
            list.Set([]);
            using var document = await Task.Run(() => NativeBridge.Trace(target));
            var root = document.RootElement;
            CheckError(root);
            list.Set(root.GetProperty("hops").EnumerateArray().Select(row => new[] { Value(row, "hop"), Value(row, "ip"),
                Value(row, "hostname"), Value(row, "latencyMs") is { Length: > 0 } ms ? $"{ms} ms" : "—",
                row.GetProperty("destination").GetBoolean() ? "已到达" : row.GetProperty("timeout").GetBoolean() ? "超时" : "中间节点" }));
            status.Text = root.GetProperty("reached").GetBoolean() ? "已到达目标" : "追踪结束，未收到目标响应";
        });
        return Page("路由追踪", "按跳数查看目标路径、节点和延迟。",
            Card("追踪目标", "支持 IPv4 地址和主机名。", host, run),
            Card("路径节点", "中间节点可能不响应 ICMP。", status, list.View));
    }

    private UIElement Dhcp()
    {
        var iface = Text("尚未选择网络接口", bold: true);
        var first = Input("地址池起始", "");
        var last = Input("地址池结束", "");
        var router = Input("网关", "");
        var dns = Input("DNS", "");
        var lease = Input("租期（秒）", "86400");
        var status = Text("服务已停止", muted: true);
        var leases = Text("可手动刷新租约。", muted: true);
        var list = new ResultList(["IPv4 地址", "MAC 地址", "主机名", "剩余租期"], [160, 185, 220, 125]);
        _adapter.SelectionChanged += (_, _) =>
        {
            if (SelectedAdapter is Adapter adapter && _dhcpIp is null)
            {
                iface.Text = adapter.ToString();
                router.Text = adapter.Gateway;
            }
        };
        var refresh = Command("刷新租约", leases, async () =>
        {
            using var document = await Task.Run(NativeBridge.DhcpLeases);
            var rows = document.RootElement.EnumerateArray().Select(row => new[] { Value(row, "ip"), Value(row, "mac"),
                Value(row, "hostname"), $"{Value(row, "remainingSeconds")} 秒" }).ToArray();
            list.Set(rows);
            leases.Text = $"当前 {rows.Length} 条租约";
        });
        var toggle = Button("启动 DHCP", true);
        toggle.Click += async (_, _) =>
        {
            toggle.IsEnabled = false;
            try
            {
                if (_dhcpIp is { } started)
                {
                    if (await Task.Run(() => NativeBridge.DhcpStop(started)) != 0)
                        status.Text = "该接口上的 DHCP 服务已结束。";
                    else status.Text = "服务已停止";
                    _dhcpIp = null;
                    toggle.Content = "启动 DHCP";
                    iface.Text = SelectedAdapter?.ToString() ?? "尚未选择网络接口";
                    return;
                }
                if (SelectedAdapter is not Adapter adapter || adapter.Prefix is < 1 or > 30)
                    throw new ArgumentException("请先在网络概览选择支持 DHCP 的 IPv4 接口。");
                var start = Target(first);
                var end = Target(last);
                var gateway = router.Text.Trim();
                var server = dns.Text.Trim();
                var seconds = Number(lease, 3600, 604800);
                if (!ScanRange.TryIpv4(start, out _) || !ScanRange.TryIpv4(end, out _) ||
                    (gateway.Length > 0 && !ScanRange.TryIpv4(gateway, out _)) ||
                    (server.Length > 0 && !IPAddress.TryParse(server, out _)))
                    throw new ArgumentException("请检查地址池、网关和 DNS 的地址格式。");
                var mask = new IPAddress(System.Buffers.Binary.BinaryPrimitives.ReverseEndianness(uint.MaxValue << (32 - adapter.Prefix))).ToString();
                var confirm = new ContentDialog { XamlRoot = toggle.XamlRoot, Title = "启用 DHCP 服务？", FontFamily = BodyFont,
                    Content = Text($"接口 {adapter.Name}（{adapter.Ip}）。仅在隔离或受控网络启用，并确认该网段没有其他 DHCP 服务器。"),
                    PrimaryButtonText = "启用", CloseButtonText = "取消", DefaultButton = ContentDialogButton.Close };
                if (await confirm.ShowAsync() != ContentDialogResult.Primary) return;
                await Task.Run(() =>
                {
                    if (NativeBridge.DhcpStart(adapter.Ip, start, end, mask, gateway, server, seconds) != 0)
                        throw new InvalidOperationException(NativeBridge.DhcpError(adapter.Ip));
                });
                _dhcpIp = adapter.Ip;
                iface.Text = adapter.ToString();
                status.Text = $"DHCP 正在 {adapter.Ip} 上运行";
                toggle.Content = "停止 DHCP";
            }
            catch (Exception error) { status.Text = $"DHCP 操作失败。{error.Message}"; }
            finally { toggle.IsEnabled = true; }
        };
        return Page("DHCP 服务", "在网络概览选择接口，然后配置地址池。",
            Card("服务配置", "仅用于隔离或受控网络，启用前确认没有 DHCP 冲突。", iface,
                Fields(first, last, router, dns, lease), toggle, status),
            Card("租约列表", "查看分配地址、设备和剩余租期。", refresh, leases, list.View));
    }
}
