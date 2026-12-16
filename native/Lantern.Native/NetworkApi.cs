using System.Net;
using System.Net.NetworkInformation;
using System.Net.Sockets;
using System.Runtime.InteropServices;
using System.Runtime.CompilerServices;
using System.Collections.Concurrent;
using System.Diagnostics.CodeAnalysis;

namespace Lantern.Native;

public static class NetworkApi
{
    private static readonly ConcurrentDictionary<string, CancellationTokenSource> Services = new();
    private sealed record Lease(string InterfaceIp, string Address, string Mac, string Hostname, DateTimeOffset ExpiresAt);
    private sealed record Offer(string Address, DateTimeOffset ExpiresAt);
    private static readonly ConcurrentDictionary<string, Lease> Leases = new();
    private static readonly ConcurrentDictionary<string, Offer> Offers = new();
    private static readonly ConcurrentDictionary<string, string> LastErrors = new();

    [UnmanagedCallersOnly(EntryPoint = "lantern_interfaces", CallConvs = [typeof(CallConvCdecl)])]
    public static IntPtr Interfaces()
    {
        try
        {
            var rows = new List<(string id, string name, string description, string ip, int prefix, string gateway)>();
            foreach (var adapter in NetworkInterface.GetAllNetworkInterfaces())
            {
                if (adapter.OperationalStatus != OperationalStatus.Up || adapter.NetworkInterfaceType == NetworkInterfaceType.Loopback) continue;
                try
                {
                    var properties = adapter.GetIPProperties();
                    foreach (var address in properties.UnicastAddresses.Where(item => item.Address.AddressFamily == AddressFamily.InterNetwork && !IPAddress.IsLoopback(item.Address) && !item.Address.ToString().StartsWith("169.254.")))
                    {
                        var prefixMask = PrefixMask(address.PrefixLength);
                        var gateway = properties.GatewayAddresses.FirstOrDefault(item => item.Address.AddressFamily == AddressFamily.InterNetwork &&
                            (ToUInt(item.Address.ToString()) & prefixMask) == (ToUInt(address.Address.ToString()) & prefixMask))?.Address.ToString() ?? "";
                        rows.Add((adapter.Id, adapter.Name, adapter.Description, address.Address.ToString(), address.PrefixLength, gateway));
                    }
                }
                catch (NetworkInformationException) { }
                catch (InvalidOperationException) { }
            }
            var json = "[" + string.Join(",", rows.Select(r => "{\"id\":" + Quote(r.id) + ",\"name\":" + Quote(r.name) + ",\"description\":" + Quote(r.description) + ",\"ip\":" + Quote(r.ip) + ",\"prefix\":" + r.prefix + ",\"gateway\":" + Quote(r.gateway) + "}")) + "]";
            return Utf8(json);
        }
        catch (Exception ex) { return Utf8("{\"error\":" + Quote(ex.Message) + "}"); }
    }

    [UnmanagedCallersOnly(EntryPoint = "lantern_ping", CallConvs = [typeof(CallConvCdecl)])]
    public static int Ping(IntPtr address, int timeoutMs)
    {
        try
        {
            var ip = Marshal.PtrToStringUTF8(address);
            if (ip is null) return -1;
            using var ping = new Ping();
            var reply = ping.Send(ip, Math.Clamp(timeoutMs, 100, 5000));
            return reply.Status == IPStatus.Success ? (int)Math.Min(reply.RoundtripTime, int.MaxValue) : -1;
        }
        catch { return -1; }
    }

    [UnmanagedCallersOnly(EntryPoint = "lantern_tcp_probe", CallConvs = [typeof(CallConvCdecl)])]
    public static int TcpProbe(IntPtr ipPtr, int port, int timeoutMs)
    {
        try
        {
            using var client = new TcpClient();
            var task = client.ConnectAsync(IPAddress.Parse(Read(ipPtr)), Math.Clamp(port, 1, 65535));
            return task.Wait(Math.Clamp(timeoutMs, 50, 10000)) && client.Connected ? 1 : 0;
        }
        catch { return 0; }
    }

    [UnmanagedCallersOnly(EntryPoint = "lantern_tcp_check", CallConvs = [typeof(CallConvCdecl)])]
    public static IntPtr TcpCheck(IntPtr ipPtr, int port, int timeoutMs)
    {
        var ip = Read(ipPtr);
        var watch = System.Diagnostics.Stopwatch.StartNew();
        try
        {
            using var client = new TcpClient();
            var connect = client.ConnectAsync(ip, Math.Clamp(port, 1, 65535));
            var connected = connect.Wait(Math.Clamp(timeoutMs, 100, 10000)) && client.Connected;
            watch.Stop();
            return Utf8("{\"host\":" + Quote(ip) + ",\"port\":" + Math.Clamp(port, 1, 65535) + ",\"connected\":" + (connected ? "true" : "false") + ",\"latencyMs\":" + (connected ? watch.Elapsed.TotalMilliseconds.ToString("F1", System.Globalization.CultureInfo.InvariantCulture) : "null") + ",\"status\":" + Quote(connected ? "connected" : "refused_or_timeout") + "}");
        }
        catch (Exception ex)
        {
            watch.Stop();
            return Utf8("{\"host\":" + Quote(ip) + ",\"port\":" + Math.Clamp(port, 1, 65535) + ",\"connected\":false,\"latencyMs\":null,\"status\":" + Quote(ex is AggregateException ae && ae.InnerException is SocketException innerSocket ? innerSocket.SocketErrorCode.ToString() : ex is SocketException se ? se.SocketErrorCode.ToString() : ex.GetType().Name) + "}");
        }
    }

    [UnmanagedCallersOnly(EntryPoint = "lantern_tcp_scan", CallConvs = [typeof(CallConvCdecl)])]
    public static IntPtr TcpScan(IntPtr ipPtr, int start, int end, int timeoutMs)
    {
        try
        {
            var ip = IPAddress.Parse(Read(ipPtr));
            start = Math.Clamp(start, 1, 65535);
            end = Math.Clamp(end, start, 65535);
            if (end - start > 65534) throw new ArgumentException("端口范围必须在 1 到 65535 之间");
            using var gate = new SemaphoreSlim(64);
            var open = new ConcurrentBag<int>();
            const int batchSize = 256;
            for (var batchStart = start; batchStart <= end; batchStart += batchSize)
            {
                var batchEnd = Math.Min(end, batchStart + batchSize - 1);
                var tasks = Enumerable.Range(batchStart, batchEnd - batchStart + 1).Select(async port =>
                {
                    await gate.WaitAsync();
                    try
                    {
                        using var client = new TcpClient();
                        var connect = client.ConnectAsync(ip, port);
                        if (await Task.WhenAny(connect, Task.Delay(Math.Clamp(timeoutMs, 50, 5000))) == connect && client.Connected) open.Add(port);
                    }
                    catch { }
                    finally { gate.Release(); }
                });
                Task.WhenAll(tasks).GetAwaiter().GetResult();
            }
            return Utf8("{\"checked\":" + (end - start + 1) + ",\"open\":[" + string.Join(",", open.Order().Select(x => x.ToString())) + "]}");
        }
        catch (Exception ex) { return Utf8("{\"error\":" + Quote(ex.Message) + ",\"checked\":0,\"open\":[]}"); }
    }

    [UnmanagedCallersOnly(EntryPoint = "lantern_trace", CallConvs = [typeof(CallConvCdecl)])]
    public static IntPtr Trace(IntPtr targetPtr, int maxHops, int probes, int timeoutMs)
    {
        var target = Read(targetPtr);
        try
        {
            var address = Dns.GetHostAddresses(target).FirstOrDefault(x => x.AddressFamily == AddressFamily.InterNetwork);
            if (address is null) return Utf8("{\"error\":\"无法解析目标地址\",\"hops\":[]}");
            var rows = new List<string>();
            var reached = false;
            for (var ttl = 1; ttl <= Math.Clamp(maxHops, 1, 30) && !reached; ttl++)
            {
                var replies = new List<(string ip, long ms)>();
                for (var n = 0; n < Math.Clamp(probes, 1, 3); n++)
                {
                    try
                    {
                        using var ping = new Ping();
                        var sw = System.Diagnostics.Stopwatch.StartNew();
                        var reply = ping.Send(address, Math.Clamp(timeoutMs, 200, 5000), new byte[32], new PingOptions(ttl, true));
                        sw.Stop();
                        if (reply.Status is IPStatus.Success or IPStatus.TtlExpired or IPStatus.TimedOut)
                        {
                            var hopIp = reply.Address?.ToString() ?? "*";
                            replies.Add((hopIp, reply.Status == IPStatus.TimedOut ? -1 : sw.ElapsedMilliseconds));
                            if (reply.Status == IPStatus.Success && reply.Address?.Equals(address) == true) reached = true;
                        }
                    }
                    catch { replies.Add(("*", -1)); }
                }
                var distinct = replies.Select(x => x.ip).Where(x => x != "*").Distinct().ToArray();
                var ipText = distinct.Length == 0 ? "*" : string.Join(", ", distinct);
                var times = replies.Where(x => x.ms >= 0).Select(x => x.ms).ToArray();
                var latency = times.Length == 0 ? "null" : times.Average().ToString("F1", System.Globalization.CultureInfo.InvariantCulture);
                var hostname = "";
                if (distinct.Length == 1)
                {
                    try
                    {
                        var lookup = Dns.GetHostEntryAsync(distinct[0]);
                        if (lookup.Wait(250)) hostname = lookup.Result.HostName;
                    }
                    catch { }
                }
                var row = "{\"hop\":" + ttl + ",\"ip\":" + Quote(ipText) + ",\"hostname\":" + Quote(hostname) + ",\"latencyMs\":" + latency + ",\"timeout\":" + (distinct.Length == 0 ? "true" : "false") + ",\"destination\":" + (reached ? "true" : "false") + "}";
                rows.Add(row);
            }
            return Utf8("{\"target\":" + Quote(target) + ",\"resolved\":" + Quote(address.ToString()) + ",\"reached\":" + (reached ? "true" : "false") + ",\"hops\":[" + string.Join(",", rows) + "]}");
        }
        catch (Exception ex) { return Utf8("{\"error\":" + Quote(ex.Message) + ",\"hops\":[]}"); }
    }


    [UnmanagedCallersOnly(EntryPoint = "lantern_dhcp_start", CallConvs = [typeof(CallConvCdecl)])]
    public static int DhcpStart(IntPtr interfaceIpPtr, IntPtr rangeStartPtr, IntPtr rangeEndPtr, IntPtr maskPtr, IntPtr routerPtr, IntPtr dnsPtr, int leaseSeconds)
    {
        var ip = Read(interfaceIpPtr); var first = Read(rangeStartPtr); var last = Read(rangeEndPtr); var mask = Read(maskPtr); var router = Read(routerPtr); var dns = Read(dnsPtr);
        if (string.IsNullOrWhiteSpace(ip) || Services.ContainsKey(ip)) { LastErrors[ip] = "该接口已运行 DHCP 服务"; return -1; }
        try
        {
            var leaseSecondsClamped = Math.Clamp(leaseSeconds, 3600, 604800);
            ValidateDhcp(ip, first, last, mask, router, dns);
            var probe = new UdpClient(AddressFamily.InterNetwork);
            probe.Client.ExclusiveAddressUse = true;
            probe.EnableBroadcast = true;
            probe.Client.Bind(new IPEndPoint(IPAddress.Parse(ip), 67));
            var cts = new CancellationTokenSource();
            if (!Services.TryAdd(ip, cts)) { probe.Dispose(); LastErrors[ip] = "该接口已运行 DHCP 服务"; return -1; }
            var ready = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
            _ = Task.Run(() => ServeDhcp(ip, first, last, mask, router, dns, leaseSecondsClamped, cts, probe, ready));
            if (!ready.Task.Wait(TimeSpan.FromSeconds(3))) { Services.TryRemove(ip, out _); cts.Cancel(); probe.Dispose(); return -1; }
            if (!ready.Task.Result) { Services.TryRemove(ip, out _); cts.Cancel(); return -1; }
            LastErrors.TryRemove(ip, out _);
            return 0;
        }
        catch (SocketException ex) { LastErrors[ip] = $"Windows socket error {ex.SocketErrorCode} ({ex.NativeErrorCode}): {ex.Message}"; return -1; }
        catch (Exception ex) { LastErrors[ip] = ex.Message; return -1; }
    }

    [UnmanagedCallersOnly(EntryPoint = "lantern_dhcp_error", CallConvs = [typeof(CallConvCdecl)])]
    public static IntPtr DhcpError(IntPtr interfaceIpPtr) => Utf8(LastErrors.GetValueOrDefault(Read(interfaceIpPtr), ""));

    [UnmanagedCallersOnly(EntryPoint = "lantern_dhcp_stop", CallConvs = [typeof(CallConvCdecl)])]
    public static int DhcpStop(IntPtr interfaceIpPtr)
    {
        var ip = Read(interfaceIpPtr);
        if (!Services.TryRemove(ip, out var cts)) return -1;
        cts.Cancel(); cts.Dispose();
        return 0;
    }

    [UnmanagedCallersOnly(EntryPoint = "lantern_dhcp_leases", CallConvs = [typeof(CallConvCdecl)])]
    public static IntPtr DhcpLeases()
    {
        var now = DateTimeOffset.UtcNow;
        foreach (var item in Leases.Where(x => x.Value.ExpiresAt <= now).ToArray()) Leases.TryRemove(item.Key, out _);
        var rows = Leases.Values.OrderBy(x => x.InterfaceIp).ThenBy(x => ToUInt(x.Address));
        var json = "[" + string.Join(",", rows.Select(x => "{\"interfaceIp\":" + Quote(x.InterfaceIp) + ",\"ip\":" + Quote(x.Address) + ",\"mac\":" + Quote(x.Mac) + ",\"hostname\":" + Quote(x.Hostname) + ",\"expiresAt\":" + Quote(x.ExpiresAt.ToString("O")) + ",\"remainingSeconds\":" + Math.Max(0, (int)(x.ExpiresAt - now).TotalSeconds) + "}")) + "]";
        return Utf8(json);
    }

    [UnmanagedCallersOnly(EntryPoint = "lantern_free", CallConvs = [typeof(CallConvCdecl)])]
    public static void Free(IntPtr ptr) { if (ptr != IntPtr.Zero) Marshal.FreeCoTaskMem(ptr); }

    private static async Task ServeDhcp(string bindIp, string first, string last, string mask, string router, string dns, int leaseSeconds, CancellationTokenSource cts, UdpClient udp, TaskCompletionSource<bool> ready)
    {
        var firstNumber = ToUInt(first); var lastNumber = ToUInt(last);
        if (lastNumber < firstNumber || lastNumber - firstNumber > 4095) return;
        var pool = Enumerable.Range(0, checked((int)(lastNumber - firstNumber + 1))).Select(offset => FromUInt(firstNumber + (uint)offset)).ToArray();
        using (udp)
        {
            udp.EnableBroadcast = true;
            ready.TrySetResult(true);
            try
            {
                while (!cts.IsCancellationRequested)
                {
                    UdpReceiveResult req;
                    try { req = await udp.ReceiveAsync(cts.Token); }
                    catch (OperationCanceledException) { break; }
                    catch (ObjectDisposedException) { break; }
                    var data = req.Buffer;
                    if (data.Length < 240 || data[0] != 1 || data[1] != 1) continue;
                    var options = ParseOptions(data, 240);
                    if (!options.TryGetValue(53, out var typeBytes) || typeBytes.Length == 0) continue;
                    var type = typeBytes[0];
                    var macBytes = data.AsSpan(28, 6).ToArray();
                    var mac = string.Join(":", macBytes.Select(b => b.ToString("X2")));
                    var key = bindIp + ":" + mac;
                    var requested = options.TryGetValue(50, out var reqBytes) && reqBytes.Length == 4 ? new IPAddress(reqBytes).ToString() : null;
                    var ciaddr = new IPAddress(data.AsSpan(12, 4)).ToString();
                    if (ciaddr == "0.0.0.0") ciaddr = null;
                    var hostname = options.TryGetValue(12, out var hostnameBytes) ? System.Text.Encoding.ASCII.GetString(hostnameBytes).TrimEnd('\0') : "";
                    var now = DateTimeOffset.UtcNow;
                    foreach (var item in Leases.Where(x => x.Value.ExpiresAt <= now).ToArray()) Leases.TryRemove(item.Key, out _);
                    foreach (var item in Offers.Where(x => x.Value.ExpiresAt <= now).ToArray()) Offers.TryRemove(item.Key, out _);
                    if (type == 1)
                    {
                        var existing = Leases.GetValueOrDefault(key);
                        var offered = existing is not null && pool.Contains(existing.Address) ? existing.Address : Offers.GetValueOrDefault(key)?.Address;
                        if (offered is null || !pool.Contains(offered)) offered = requested is not null && pool.Contains(requested) && !AddressInUse(bindIp, requested, key) ? requested : pool.FirstOrDefault(a => !AddressInUse(bindIp, a, key));
                        if (offered is null) continue;
                        Offers[key] = new Offer(offered, now.AddSeconds(60));
                        await SendReply(udp, data, 2, offered, bindIp, mask, router, dns, leaseSeconds);
                    }
                    else if (type == 3)
                    {
                        var requestedIp = requested ?? ciaddr ?? Leases.GetValueOrDefault(key)?.Address ?? Offers.GetValueOrDefault(key)?.Address;
                        var serverId = options.TryGetValue(54, out var serverBytes) && serverBytes.Length == 4 ? new IPAddress(serverBytes).ToString() : null;
                        if (serverId is not null && serverId != bindIp) continue;
                        if (requestedIp is null || !pool.Contains(requestedIp) || AddressInUse(bindIp, requestedIp, key)) continue;
                        var expiry = now.AddSeconds(leaseSeconds);
                        Leases[key] = new Lease(bindIp, requestedIp, mac, hostname, expiry);
                        Offers.TryRemove(key, out _);
                        await SendReply(udp, data, 5, requestedIp, bindIp, mask, router, dns, leaseSeconds);
                    }
                    else if (type == 7 || type == 4)
                    {
                        Leases.TryRemove(key, out _);
                        Offers.TryRemove(key, out _);
                    }
                }
            }
            catch { ready.TrySetResult(false); }
            finally { Services.TryRemove(bindIp, out _); }
        }
    }

    private static bool AddressInUse(string interfaceIp, string address, string ownKey) => Leases.Any(x => x.Key != ownKey && x.Value.InterfaceIp == interfaceIp && x.Value.Address == address && x.Value.ExpiresAt > DateTimeOffset.UtcNow) || Offers.Any(x => x.Key != ownKey && x.Key.StartsWith(interfaceIp + ":", StringComparison.Ordinal) && x.Value.Address == address && x.Value.ExpiresAt > DateTimeOffset.UtcNow);

    private static async Task SendReply(UdpClient udp, byte[] req, byte messageType, string offered, string server, string mask, string router, string dns, int leaseSeconds)
    {
        var outp = new byte[240]; outp[0] = 2; outp[1] = 1; outp[2] = 6;
        Buffer.BlockCopy(req, 4, outp, 4, 4); Buffer.BlockCopy(req, 10, outp, 10, 2);
        Buffer.BlockCopy(req, 28, outp, 28, 16);
        Buffer.BlockCopy(IPAddress.Parse(offered).GetAddressBytes(), 0, outp, 16, 4);
        Buffer.BlockCopy(IPAddress.Parse(server).GetAddressBytes(), 0, outp, 20, 4);
        Buffer.BlockCopy(req, 24, outp, 24, 4);
        outp[236] = 99; outp[237] = 130; outp[238] = 83; outp[239] = 99;
        var opts = new List<byte> { 53, 1, messageType, 54, 4 }; opts.AddRange(IPAddress.Parse(server).GetAddressBytes());
        opts.AddRange([1, 4]); opts.AddRange(IPAddress.Parse(mask).GetAddressBytes());
        opts.AddRange([51, 4]); opts.AddRange(BitConverter.GetBytes(IPAddress.HostToNetworkOrder(leaseSeconds)));
        if (!string.IsNullOrWhiteSpace(router)) { opts.AddRange([3, 4]); opts.AddRange(IPAddress.Parse(router).GetAddressBytes()); }
        if (!string.IsNullOrWhiteSpace(dns)) { opts.AddRange([6, 4]); opts.AddRange(IPAddress.Parse(dns).GetAddressBytes()); }
        opts.Add(255);
        var packet = outp.Concat(opts).ToArray();
        var flags = (req[10] << 8) | req[11];
        var clientIp = new IPAddress(req.AsSpan(12, 4));
        var relayIp = new IPAddress(req.AsSpan(24, 4));
        var target = !relayIp.Equals(IPAddress.Any)
            ? new IPEndPoint(relayIp, 67)
            : !clientIp.Equals(IPAddress.Any) && (flags & 0x8000) == 0
                ? new IPEndPoint(clientIp, 68)
                : new IPEndPoint(IPAddress.Broadcast, 68);
        await udp.SendAsync(packet, packet.Length, target);
    }

    private static void ValidateDhcp(string ip, string first, string last, string mask, string router, string dns)
    {
        var begin = ToUInt(first); var end = ToUInt(last); var maskNumber = ToUInt(mask);
        var inverse = ~maskNumber;
        if ((inverse & (inverse + 1)) != 0) throw new ArgumentException("Subnet mask is not contiguous");
        var prefix = System.Numerics.BitOperations.PopCount(maskNumber);
        if (prefix < 1 || prefix > 30) throw new ArgumentException("Subnet mask prefix must be between /1 and /30");
        var netMask = maskNumber;
        var interfaceNumber = ToUInt(ip);
        var interfaceNet = interfaceNumber & netMask;
        var broadcast = interfaceNet | ~netMask;
        if (begin > end || (begin & netMask) != interfaceNet || (end & netMask) != interfaceNet || begin == interfaceNet || end == broadcast || (interfaceNumber >= begin && interfaceNumber <= end)) throw new ArgumentException("Address pool is outside interface subnet or contains reserved address");
        if (!string.IsNullOrWhiteSpace(router) && (ToUInt(router) & netMask) != interfaceNet) throw new ArgumentException("Router is outside interface subnet");
        if (!string.IsNullOrWhiteSpace(dns)) _ = IPAddress.Parse(dns);
    }

    private static Dictionary<byte, byte[]> ParseOptions(byte[] data, int pos)
    {
        var result = new Dictionary<byte, byte[]>();
        while (pos < data.Length)
        {
            var code = data[pos++]; if (code == 255) break; if (code == 0) continue; if (pos >= data.Length) break;
            var len = data[pos++]; if (pos + len > data.Length) break; result[code] = data.AsSpan(pos, len).ToArray(); pos += len;
        }
        return result;
    }
    private static uint PrefixMask(int prefix) => prefix <= 0 ? 0u : uint.MaxValue << (32 - prefix);
    private static uint ToUInt(string ip) => BitConverter.ToUInt32(IPAddress.Parse(ip).GetAddressBytes().Reverse().ToArray());
    private static string FromUInt(uint value) => new IPAddress(BitConverter.GetBytes(value).Reverse().ToArray()).ToString();
    private static string Quote(string value) => "\"" + value.Replace("\\", "\\\\").Replace("\"", "\\\"").Replace("\r", "\\r").Replace("\n", "\\n") + "\"";
    private static string Read(IntPtr ptr) => Marshal.PtrToStringUTF8(ptr) ?? "";
    private static IntPtr Utf8(string value) { var b = System.Text.Encoding.UTF8.GetBytes(value + "\0"); var p = Marshal.AllocCoTaskMem(b.Length); Marshal.Copy(b, 0, p, b.Length); return p; }
}
