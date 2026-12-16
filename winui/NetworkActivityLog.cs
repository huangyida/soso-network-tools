using System.Text.Json;

namespace LanternNetwork.WinUI;

internal sealed record NetworkActivityEntry(DateTimeOffset Time, string Message, string Level);

internal sealed class NetworkActivityLog
{
    private readonly string _path = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
        "Soso Network Tools", "network-activity.jsonl");
    private readonly SemaphoreSlim _gate = new(1, 1);

    internal async Task AddAsync(string message, string level = "info", CancellationToken cancellationToken = default)
    {
        await _gate.WaitAsync(cancellationToken);
        try
        {
            Directory.CreateDirectory(Path.GetDirectoryName(_path)!);
            await File.AppendAllTextAsync(_path,
                JsonSerializer.Serialize(new NetworkActivityEntry(DateTimeOffset.Now, message, level)) + Environment.NewLine,
                cancellationToken);
        }
        finally { _gate.Release(); }
    }

    internal async Task<IReadOnlyList<NetworkActivityEntry>> ReadLatestAsync(int count = 100, CancellationToken cancellationToken = default)
    {
        if (!File.Exists(_path)) return [];
        await _gate.WaitAsync(cancellationToken);
        try
        {
            var lines = await File.ReadAllLinesAsync(_path, cancellationToken);
            return lines.Reverse().Take(Math.Clamp(count, 1, 500)).Select(line =>
            {
                try { return JsonSerializer.Deserialize<NetworkActivityEntry>(line); }
                catch (JsonException) { return null; }
            }).Where(entry => entry is not null).Cast<NetworkActivityEntry>().ToArray();
        }
        finally { _gate.Release(); }
    }
}
