using MailDesk.Core.Ai;

namespace MailDesk.Core.Tests.Ai;

public sealed class AiEndpointAddressTests
{
    public static TheoryData<string, string, string, string, bool> Accepted => new()
    {
        // 輸入、正規化、來源、主機、是否回送位址
        { "https://api.anthropic.com", "https://api.anthropic.com", "https://api.anthropic.com", "api.anthropic.com", false },
        { "  https://API.Example.com/v1/  ", "https://api.example.com/v1", "https://api.example.com", "api.example.com", false },
        { "HTTPS://api.example.com:443/v1", "https://api.example.com/v1", "https://api.example.com", "api.example.com", false },
        { "https://api.example.com:8443/", "https://api.example.com:8443", "https://api.example.com:8443", "api.example.com", false },
        { "https://api.example.com/openai/v1///", "https://api.example.com/openai/v1", "https://api.example.com", "api.example.com", false },
        { "https://192.168.1.10/v1", "https://192.168.1.10/v1", "https://192.168.1.10", "192.168.1.10", false },
        { "http://127.0.0.1:11434/v1", "http://127.0.0.1:11434/v1", "http://127.0.0.1:11434", "127.0.0.1", true },
        { "http://127.1.2.3:8080", "http://127.1.2.3:8080", "http://127.1.2.3:8080", "127.1.2.3", true },
        { "http://localhost:1234/v1/", "http://localhost:1234/v1", "http://localhost:1234", "localhost", true },
        { "http://LocalHost:1234", "http://localhost:1234", "http://localhost:1234", "localhost", true },
        { "http://[::1]:8080/v1", "http://[::1]:8080/v1", "http://[::1]:8080", "[::1]", true },
        { "https://localhost/v1", "https://localhost/v1", "https://localhost", "localhost", true },
    };

    public static TheoryData<string?, AiEndpointAddressError> Rejected => new()
    {
        { null, AiEndpointAddressError.Empty },
        { "   ", AiEndpointAddressError.Empty },
        { "api.example.com/v1", AiEndpointAddressError.NotAbsolute },
        { "https://", AiEndpointAddressError.NotAbsolute },
        { "ftp://example.com", AiEndpointAddressError.UnsupportedScheme },
        { "file:///etc/hosts", AiEndpointAddressError.UnsupportedScheme },
        { "http://api.example.com/v1", AiEndpointAddressError.InsecureRemote },
        { "http://192.168.1.10:11434/v1", AiEndpointAddressError.InsecureRemote },
        { "http://10.0.0.5", AiEndpointAddressError.InsecureRemote },
        { "http://0.0.0.0:8080", AiEndpointAddressError.InsecureRemote },
        { "http://localhost.:1234", AiEndpointAddressError.InsecureRemote },
        { "http://models.localhost:1234", AiEndpointAddressError.InsecureRemote },
        { "http://[::ffff:10.0.0.1]:8080", AiEndpointAddressError.InsecureRemote },
        { "http://[fe80::1]:8080", AiEndpointAddressError.InsecureRemote },
        { "https://user:secret@api.example.com", AiEndpointAddressError.UserInfo },
        { "https://@api.example.com", AiEndpointAddressError.UserInfo },
        { "https://api.example.com/v1?key=1", AiEndpointAddressError.Query },
        { "https://api.example.com/v1?", AiEndpointAddressError.Query },
        { "https://api.example.com/v1#part", AiEndpointAddressError.Fragment },
        { "https://api.exa mple.com", AiEndpointAddressError.InvalidCharacters },
        { "https:\\\\api.example.com", AiEndpointAddressError.InvalidCharacters },
        { "https://api.exa\nmple.com/v1", AiEndpointAddressError.InvalidCharacters },
    };

    [Theory]
    [MemberData(nameof(Accepted))]
    public void Accepted_addresses_are_normalized_with_their_origin_host_and_location(string text, string normalized, string origin, string host, bool loopback)
    {
        Assert.True(AiEndpointAddress.TryParse(text, out AiEndpointAddress? address, out _));

        Assert.Equal(normalized, address.Normalized);
        Assert.Equal(origin, address.Origin);
        Assert.Equal(host, address.Host);
        Assert.Equal(loopback, address.IsLoopback);
        Assert.Equal(address, AiEndpointAddress.Parse(address.Normalized));
    }

    [Theory]
    [MemberData(nameof(Rejected))]
    public void Rejected_addresses_report_the_reason(string? text, AiEndpointAddressError error)
    {
        Assert.False(AiEndpointAddress.TryParse(text, out AiEndpointAddress? address, out AiEndpointAddressError actual));
        Assert.Null(address);
        Assert.Equal(error, actual);
        AiEndpointAddressException exception = Assert.Throws<AiEndpointAddressException>(() => AiEndpointAddress.Parse(text));
        Assert.Equal(error, exception.Error);
        Assert.DoesNotContain("example", exception.Message, StringComparison.Ordinal);
    }

    [Theory]
    [InlineData("http://[::ffff:127.0.0.1]:8080/v1", true)]
    [InlineData("http://[::ffff:7f00:1]:8080/v1", true)]
    [InlineData("http://127.255.255.254", true)]
    [InlineData("http://128.0.0.1", false)]
    [InlineData("http://[::2]", false)]
    public void Loopback_detection_covers_ipv4_mapped_ipv6_and_the_whole_127_block(string text, bool loopback)
    {
        Assert.Equal(loopback, AiEndpointAddress.IsLoopbackHost(new Uri(text)));
        Assert.Equal(loopback, AiEndpointAddress.TryParse(text, out _, out _));
    }

    [Fact]
    public void Different_spellings_of_the_same_endpoint_share_the_origin_and_a_different_port_does_not()
    {
        AiEndpointAddress first = AiEndpointAddress.Parse("https://API.example.com/v1/");
        AiEndpointAddress second = AiEndpointAddress.Parse("https://api.example.com:443/v1");
        AiEndpointAddress other = AiEndpointAddress.Parse("https://api.example.com:444/v1");

        Assert.Equal(first.Origin, second.Origin);
        Assert.Equal(first, second);
        Assert.NotEqual(first.Origin, other.Origin);
    }

    [Fact]
    public void The_origin_of_a_redirect_target_has_no_path()
    {
        Assert.Equal("https://other.example.net", AiEndpointAddress.OriginOf(new Uri("https://other.example.net/v1/chat?x=1")));
        Assert.Equal("http://127.0.0.1:9000", AiEndpointAddress.OriginOf(new Uri("http://127.0.0.1:9000/")));
    }
}
