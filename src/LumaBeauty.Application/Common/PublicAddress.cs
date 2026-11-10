using System.Net;
using System.Net.Sockets;

namespace LumaBeauty.Application.Common;

/// <summary>
/// Whether an IP address belongs to the public internet. The price scraper fetches pages an administrator names, so it
/// must never be pointed at the server's own network: loopback, private ranges, link-local (cloud metadata answers at
/// 169.254.169.254), carrier-grade NAT, multicast, reserved and documentation ranges all answer false, and so do the
/// IPv6 forms that wrap one of those (IPv4-mapped, NAT64, 6to4).
/// </summary>
public static class PublicAddress
{
    public static bool IsPublic(IPAddress address)
    {
        ArgumentNullException.ThrowIfNull(address);

        return address.AddressFamily switch
        {
            AddressFamily.InterNetwork => IsPublicV4(address.GetAddressBytes()),
            AddressFamily.InterNetworkV6 => IsPublicV6(address),
            _ => false
        };
    }

    private static bool IsPublicV4(ReadOnlySpan<byte> b) =>
        !(b[0] == 0                                                  // 0.0.0.0/8 "this network"
          || b[0] == 10                                              // 10.0.0.0/8
          || (b[0] == 100 && (b[1] & 0xC0) == 64)                    // 100.64.0.0/10 carrier-grade NAT
          || b[0] == 127                                             // loopback
          || (b[0] == 169 && b[1] == 254)                            // link-local, includes cloud metadata
          || (b[0] == 172 && (b[1] & 0xF0) == 16)                    // 172.16.0.0/12
          || (b[0] == 192 && b[1] == 0 && b[2] == 0)                 // 192.0.0.0/24 protocol assignments
          || (b[0] == 192 && b[1] == 0 && b[2] == 2)                 // TEST-NET-1
          || (b[0] == 192 && b[1] == 88 && b[2] == 99)               // 6to4 relay anycast (deprecated)
          || (b[0] == 192 && b[1] == 168)                            // 192.168.0.0/16
          || (b[0] == 198 && (b[1] & 0xFE) == 18)                    // 198.18.0.0/15 benchmarking
          || (b[0] == 198 && b[1] == 51 && b[2] == 100)              // TEST-NET-2
          || (b[0] == 203 && b[1] == 0 && b[2] == 113)               // TEST-NET-3
          || b[0] >= 224);                                           // multicast and reserved, incl. broadcast

    private static bool IsPublicV6(IPAddress address)
    {
        if (address.IsIPv4MappedToIPv6)
        {
            return IsPublicV4(address.MapToIPv4().GetAddressBytes());
        }

        var b = address.GetAddressBytes();

        // ::/96 holds the unspecified address, the loopback and the deprecated IPv4-compatible form (::a.b.c.d).
        if (IsZero(b, 0, 12))
        {
            return false;
        }

        // ::ffff:0:a.b.c.d (IPv4-translated, RFC 2765): the IPv4 address is in the last four bytes.
        if (IsZero(b, 0, 8) && b[8] == 0xFF && b[9] == 0xFF && b[10] == 0 && b[11] == 0)
        {
            return IsPublicV4(b.AsSpan(12, 4));
        }

        // 64:ff9b::/96 NAT64 carries an IPv4 address; 64:ff9b:1::/48 is local-use.
        if (b[0] == 0x00 && b[1] == 0x64 && b[2] == 0xFF && b[3] == 0x9B)
        {
            return IsZero(b, 4, 8) && IsPublicV4(b.AsSpan(12, 4));
        }

        // 2002::/16 6to4 carries an IPv4 address in bytes 2..5.
        if (b[0] == 0x20 && b[1] == 0x02)
        {
            return IsPublicV4(b.AsSpan(2, 4));
        }

        return !((b[0] == 0x01 && b[1] == 0x00 && IsZero(b, 2, 6))                       // 100::/64 discard-only
                 || (b[0] == 0x20 && b[1] == 0x01 && b[2] == 0x00 && b[3] == 0x00)       // 2001::/32 Teredo
                 || (b[0] == 0x20 && b[1] == 0x01 && b[2] == 0x0D && b[3] == 0xB8)       // 2001:db8::/32 documentation
                 || (b[0] == 0x3F && b[1] == 0xFF && (b[2] & 0xF0) == 0)                 // 3fff::/20 documentation
                 || (b[0] & 0xFE) == 0xFC                                                // fc00::/7 unique local
                 || (b[0] == 0xFE && (b[1] & 0xC0) == 0x80)                              // fe80::/10 link-local
                 || (b[0] == 0xFE && (b[1] & 0xC0) == 0xC0)                              // fec0::/10 site-local (deprecated)
                 || b[0] == 0xFF);                                                       // ff00::/8 multicast
    }

    private static bool IsZero(byte[] bytes, int start, int count)
    {
        for (var i = start; i < start + count; i++)
        {
            if (bytes[i] != 0)
            {
                return false;
            }
        }

        return true;
    }
}
