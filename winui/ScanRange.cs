using System.Buffers.Binary;
using System.Net;
using System.Net.Sockets;

namespace LanternNetwork.WinUI;

internal readonly record struct ScanRange(uint First, int Count)
{
    internal static bool TryIpv4(string text, out IPAddress address)
    {
        address = IPAddress.None;
        var parts = text.Split('.');
        if (parts.Length != 4 || parts.Any(part => part.Length is < 1 or > 3 ||
            part.Any(c => c is < '0' or > '9') || !byte.TryParse(part, out _))) return false;
        address = new IPAddress(parts.Select(byte.Parse).ToArray());
        return true;
    }

    internal static ScanRange Parse(string cidr)
    {
        var parts = cidr.Trim().Split('/');
        if (parts.Length != 2 || !TryIpv4(parts[0], out var address) ||
            !int.TryParse(parts[1], out var prefix) || prefix is < 16 or > 32)
            throw new ArgumentException("请输入 IPv4 CIDR，例如 192.168.10.0/24，前缀须在 /16 至 /32 之间。");
        return ForAddress(address, prefix);
    }

    internal static ScanRange ForAddress(IPAddress address, int prefix)
    {
        if (address.AddressFamily != AddressFamily.InterNetwork || prefix is < 16 or > 32)
            throw new ArgumentException("支持 /16 至 /32 的 IPv4 网段。");
        var size = 1 << (32 - prefix);
        var first = BinaryPrimitives.ReadUInt32BigEndian(address.GetAddressBytes()) & ~((uint)size - 1);
        return prefix < 31 ? new(first + 1, size - 2) : new(first, size);
    }

    internal IPAddress AddressAt(int offset)
    {
        Span<byte> bytes = stackalloc byte[4];
        BinaryPrimitives.WriteUInt32BigEndian(bytes, First + (uint)offset);
        return new IPAddress(bytes);
    }
}
