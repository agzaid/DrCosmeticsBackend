using System.Net;
using LumaBeauty.Application.Common;

namespace LumaBeauty.UnitTests;

/// <summary>
/// Which addresses the price scraper may connect to. Every row of the second table is a way an administrator (or a
/// hostile page) could aim the server at its own network; the first table is the neighbourhood of each boundary, where
/// an off-by-one would block a real shop.
/// </summary>
public sealed class PublicAddressTests
{
    [Theory]
    [InlineData("8.8.8.8")]
    [InlineData("1.1.1.1")]
    [InlineData("93.184.216.34")]
    [InlineData("172.15.255.255")]      // just below 172.16.0.0/12
    [InlineData("172.32.0.1")]          // just above it
    [InlineData("100.63.255.255")]      // just below carrier-grade NAT
    [InlineData("100.128.0.1")]         // just above it
    [InlineData("169.253.255.255")]
    [InlineData("169.255.0.1")]
    [InlineData("192.167.255.255")]
    [InlineData("192.169.0.1")]
    [InlineData("198.17.255.255")]
    [InlineData("198.20.0.1")]
    [InlineData("223.255.255.254")]
    [InlineData("2606:4700:4700::1111")]
    [InlineData("2001:4860:4860::8888")]
    [InlineData("2a00:1450:4001:81b::200e")]
    [InlineData("::ffff:8.8.8.8")]                // IPv4-mapped, the embedded address is public
    [InlineData("64:ff9b::808:808")]              // NAT64 of 8.8.8.8
    [InlineData("2002:808:808::1")]               // 6to4 of 8.8.8.8
    public void The_public_internet_is_public(string address) =>
        Assert.True(PublicAddress.IsPublic(IPAddress.Parse(address)), address);

    [Theory]
    [InlineData("0.0.0.0")]
    [InlineData("0.1.2.3")]
    [InlineData("10.0.0.1")]
    [InlineData("10.255.255.255")]
    [InlineData("100.64.0.1")]
    [InlineData("100.127.255.255")]
    [InlineData("127.0.0.1")]
    [InlineData("127.255.255.254")]
    [InlineData("169.254.169.254")]     // cloud metadata
    [InlineData("169.254.0.1")]
    [InlineData("172.16.0.1")]
    [InlineData("172.31.255.255")]
    [InlineData("192.0.0.1")]
    [InlineData("192.0.2.5")]
    [InlineData("192.88.99.1")]
    [InlineData("192.168.0.1")]
    [InlineData("192.168.255.255")]
    [InlineData("198.18.0.1")]
    [InlineData("198.19.255.255")]
    [InlineData("198.51.100.7")]
    [InlineData("203.0.113.9")]
    [InlineData("224.0.0.1")]
    [InlineData("239.255.255.255")]
    [InlineData("240.0.0.1")]
    [InlineData("255.255.255.255")]
    [InlineData("::")]
    [InlineData("::1")]
    [InlineData("::ffff:127.0.0.1")]    // IPv4-mapped loopback
    [InlineData("::ffff:10.0.0.1")]
    [InlineData("::ffff:169.254.169.254")]
    [InlineData("::192.168.1.1")]       // the deprecated IPv4-compatible form
    [InlineData("::ffff:0:a00:1")]      // IPv4-translated 10.0.0.1
    [InlineData("64:ff9b::7f00:1")]     // NAT64 of 127.0.0.1
    [InlineData("64:ff9b::a00:1")]      // NAT64 of 10.0.0.1
    [InlineData("64:ff9b:1::1")]        // local-use NAT64
    [InlineData("2002:7f00:1::1")]      // 6to4 of 127.0.0.1
    [InlineData("2002:c0a8:101::1")]    // 6to4 of 192.168.1.1
    [InlineData("100::1")]
    [InlineData("2001::1")]             // Teredo
    [InlineData("2001:db8::1")]
    [InlineData("3fff::1")]
    [InlineData("fc00::1")]
    [InlineData("fd12:3456:789a::1")]
    [InlineData("fe80::1")]
    [InlineData("fec0::1")]
    [InlineData("ff02::1")]
    public void Everything_that_reaches_the_servers_own_network_is_not(string address) =>
        Assert.False(PublicAddress.IsPublic(IPAddress.Parse(address)), address);
}
