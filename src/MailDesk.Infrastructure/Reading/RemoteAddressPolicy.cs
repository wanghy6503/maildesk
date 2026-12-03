using System.Net;
using System.Net.Sockets;

namespace MailDesk.Infrastructure.Reading;

/// <summary>
/// 代取遠端圖片時，連線目標位址的檢查。郵件的作者可以讓任何主機名稱解析到任何位址，
/// 所以只允許公開的單點傳播位址；檢查在名稱解析之後、連線之前進行，每一次轉址都重新檢查。
/// </summary>
public static class RemoteAddressPolicy
{
    /// <summary>
    /// 位址可以連線。拒絕迴路、私有、鏈路本機、CGNAT（100.64.0.0/10）、多播、廣播與保留、未指定位址，
    /// 以及在 IPv6 中嵌入 IPv4 的對應與相容位址（它們實際連到的是 IPv4 位址，不能因為外表是 IPv6 而放行）。
    /// </summary>
    public static bool IsAllowed(IPAddress address)
    {
        ArgumentNullException.ThrowIfNull(address);
        return address.AddressFamily switch
        {
            AddressFamily.InterNetwork => IsAllowedIPv4(address),
            AddressFamily.InterNetworkV6 => IsAllowedIPv6(address),
            _ => false,
        };
    }

    private static bool IsAllowedIPv4(IPAddress address)
    {
        Span<byte> octets = stackalloc byte[4];
        address.TryWriteBytes(octets, out _);
        return !(octets[0] == 0 // 0.0.0.0/8：未指定；連線到 0.0.0.0 在部分系統上等於連到本機
            || octets[0] == 10
            || octets[0] == 127
            || (octets[0] == 100 && (octets[1] & 0xC0) == 64) // 100.64.0.0/10：CGNAT
            || (octets[0] == 169 && octets[1] == 254)
            || (octets[0] == 172 && (octets[1] & 0xF0) == 16)
            || (octets[0] == 192 && octets[1] == 168)
            || octets[0] >= 224); // 224.0.0.0/4 多播，240.0.0.0/4 保留（含廣播 255.255.255.255）
    }

    private static bool IsAllowedIPv6(IPAddress address)
    {
        if (address.IsIPv4MappedToIPv6
            || address.IsIPv6LinkLocal
            || address.IsIPv6SiteLocal
            || address.IsIPv6UniqueLocal
            || address.IsIPv6Multicast)
        {
            return false;
        }

        // ::/96 包含未指定位址 ::、迴路 ::1 與已棄用的 IPv4 相容位址 ::a.b.c.d
        Span<byte> bytes = stackalloc byte[16];
        address.TryWriteBytes(bytes, out _);
        if (!bytes[..12].ContainsAnyExcept((byte)0))
        {
            return false;
        }

        // NAT64（64:ff9b::/96）與 6to4（2002::/16）由閘道轉換成內嵌的 IPv4 位址連線：
        // 內嵌的是私有或迴路位址時，實際連到的就是區域網路中的裝置，依內嵌的位址判斷
        if (bytes[0] == 0x00 && bytes[1] == 0x64 && bytes[2] == 0xFF && bytes[3] == 0x9B && !bytes[4..12].ContainsAnyExcept((byte)0))
        {
            return IsAllowedIPv4(new IPAddress(bytes[12..16]));
        }

        if (bytes[0] == 0x20 && bytes[1] == 0x02)
        {
            return IsAllowedIPv4(new IPAddress(bytes[2..6]));
        }

        return true;
    }
}
