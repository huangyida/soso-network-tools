using System.Collections.Concurrent;
using System.Net.NetworkInformation;
using System.Threading.Channels;
using LanternNetwork.Wpf;

namespace LanternNetwork.WinUI;

internal sealed class NetworkDiscovery(ScanRange range)
{
    internal record Device(string Address, long Latency, string Type, string Evidence);
    internal ConcurrentQueue<Device> Updates { get; } = new();
    private int _completed;
    internal int Completed => Volatile.Read(ref _completed);

    internal async Task RunAsync(CancellationToken token)
    {
        var devices = Channel.CreateUnbounded<Device>();
        var identify = Parallel.ForEachAsync(devices.Reader.ReadAllAsync(token),
            new ParallelOptions { MaxDegreeOfParallelism = 16, CancellationToken = token }, (device, ct) =>
            {
                var ports = new List<int>();
                foreach (var port in new[] { 22, 23, 445, 554, 631, 3389, 9100 })
                {
                    ct.ThrowIfCancellationRequested();
                    if (NativeBridge.Probe(device.Address, port, 120)) ports.Add(port);
                }
                var types = new List<string>();
                if (ports.Contains(445) || ports.Contains(3389)) types.Add("Windows 设备");
                if (ports.Contains(22) || ports.Contains(23)) types.Add("服务器或网络设备");
                if (ports.Contains(554)) types.Add("摄像头 / NVR");
                if (ports.Contains(631) || ports.Contains(9100)) types.Add("网络打印机");
                Updates.Enqueue(device with { Type = types.Count == 0 ? "未知" : string.Join(" / ", types),
                    Evidence = ports.Count == 0 ? "未发现常见开放端口" : string.Join(", ", ports.Select(p => $"{p}/tcp")) });
                return ValueTask.CompletedTask;
            });
        try
        {
            try
            {
                await Parallel.ForEachAsync(Enumerable.Range(0, range.Count),
                    new ParallelOptions { MaxDegreeOfParallelism = 128, CancellationToken = token }, async (offset, ct) =>
                    {
                        using var ping = new Ping();
                        var address = range.AddressAt(offset);
                        try
                        {
                            var reply = await ping.SendPingAsync(address, TimeSpan.FromMilliseconds(350), cancellationToken: ct);
                            if (reply.Status == IPStatus.Success)
                            {
                                var device = new Device(address.ToString(), reply.RoundtripTime, "识别中…", "正在检查常见服务端口");
                                Updates.Enqueue(device);
                                devices.Writer.TryWrite(device);
                            }
                        }
                        catch (PingException) { }
                        Interlocked.Increment(ref _completed);
                    });
            }
            finally { devices.Writer.TryComplete(); }
        }
        finally { await identify; }
    }
}
