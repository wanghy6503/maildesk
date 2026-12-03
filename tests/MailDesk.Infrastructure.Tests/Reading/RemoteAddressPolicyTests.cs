using System.Net;
using MailDesk.Infrastructure.Reading;

namespace MailDesk.Infrastructure.Tests.Reading;

public sealed class RemoteAddressPolicyTests
{
    [Theory]
    [InlineData("8.8.8.8")]
    [InlineData("1.1.1.1")]
    [InlineData("203.0.113.10")]
    [InlineData("100.63.255.255")]
    [InlineData("100.128.0.1")]
    [InlineData("172.15.255.255")]
    [InlineData("172.32.0.1")]
    [InlineData("223.255.255.255")]
    [InlineData("2606:4700:4700::1111")]
    [InlineData("2001:db8::1")]
    public void Public_unicast_addresses_are_allowed(string address) =>
        Assert.True(RemoteAddressPolicy.IsAllowed(IPAddress.Parse(address)));

    [Theory]
    [InlineData("127.0.0.1")]
    [InlineData("127.255.255.254")]
    [InlineData("10.0.0.1")]
    [InlineData("172.16.0.1")]
    [InlineData("172.31.255.255")]
    [InlineData("192.168.0.1")]
    [InlineData("169.254.169.254")]
    [InlineData("100.64.0.1")]
    [InlineData("100.127.255.255")]
    [InlineData("224.0.0.1")]
    [InlineData("239.255.255.250")]
    [InlineData("240.0.0.1")]
    [InlineData("255.255.255.255")]
    [InlineData("0.0.0.0")]
    [InlineData("0.1.2.3")]
    [InlineData("::")]
    [InlineData("::1")]
    [InlineData("fe80::1")]
    [InlineData("fec0::1")]
    [InlineData("fc00::1")]
    [InlineData("fd12:3456:789a::1")]
    [InlineData("ff02::1")]
    [InlineData("ff0e::1")]
    [InlineData("::ffff:127.0.0.1")]
    [InlineData("::ffff:8.8.8.8")]
    [InlineData("::10.0.0.1")]
    public void Loopback_private_link_local_cgnat_multicast_broadcast_unspecified_and_mapped_addresses_are_refused(string address) =>
        Assert.False(RemoteAddressPolicy.IsAllowed(IPAddress.Parse(address)));

    [Theory]
    [InlineData("64:ff9b::10.0.0.1", false)]
    [InlineData("64:ff9b::127.0.0.1", false)]
    [InlineData("64:ff9b::192.168.1.1", false)]
    [InlineData("64:ff9b::8.8.8.8", true)]
    [InlineData("2002:0a00:0001::1", false)]
    [InlineData("2002:c0a8:0101::1", false)]
    [InlineData("2002:7f00:0001::1", false)]
    [InlineData("2002:0808:0808::1", true)]
    public void Nat64_and_6to4_addresses_are_judged_by_the_ipv4_address_they_embed(string address, bool allowed) =>
        Assert.Equal(allowed, RemoteAddressPolicy.IsAllowed(IPAddress.Parse(address)));
}
