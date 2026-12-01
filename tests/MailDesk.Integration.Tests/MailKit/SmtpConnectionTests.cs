using System.Net;
using MailDesk.ProtocolTesting.Messages;
using MailDesk.ProtocolTesting.Proxy;
using MailDesk.ProtocolTesting.Smtp;
using MailKit;
using MailKit.Net.Smtp;
using MailKit.Security;

namespace MailDesk.Integration.Tests.MailKit;

/// <summary>SMTP 連線：EHLO 送出的名稱、宣告的能力、驗證機制的選擇，以及 XOAUTH2 的實際內容。</summary>
public sealed class SmtpConnectionTests
{
    private readonly CancellationToken _cancellationToken = TestContext.Current.CancellationToken;

    [Fact]
    public async Task Ehlo_sends_the_machine_host_name_unless_local_domain_is_set()
    {
        await using ScriptedSmtpServer server = ScriptedSmtpServer.Start();
        await using FaultProxy proxy = FaultProxy.Start(server.Host, server.Port, ProxyProtocol.Smtp);

        using (var client = new SmtpClient())
        {
            await client.ConnectAsync(proxy.Host, proxy.Port, SecureSocketOptions.None, _cancellationToken);
            await client.DisconnectAsync(true, _cancellationToken);
        }

        using (var client = new SmtpClient { LocalDomain = "client.example.com" })
        {
            await client.ConnectAsync(proxy.Host, proxy.Port, SecureSocketOptions.None, _cancellationToken);
            await client.DisconnectAsync(true, _cancellationToken);
        }

        // 預設值會把這台電腦的主機名稱告訴每一台 SMTP 伺服器（也會出現在收件者看到的 Received 標頭中）
        Assert.Equal("EHLO " + Dns.GetHostName(), proxy.Transcript.ClientCommands(1)[0], ignoreCase: true);
        Assert.Equal("EHLO client.example.com", proxy.Transcript.ClientCommands(2)[0]);
    }

    [Fact]
    public async Task Capabilities_and_limits_come_from_the_ehlo_reply()
    {
        await using ScriptedSmtpServer server = ScriptedSmtpServer.Start(new SmtpServerOptions { MaxSize = 5_000_000_000 });
        using var client = new SmtpClient();

        await client.ConnectAsync(server.Host, server.Port, SecureSocketOptions.None, _cancellationToken);

        Assert.True(client.Capabilities.Contains(SmtpCapability.Size));
        Assert.True(client.Capabilities.Contains(SmtpCapability.EightBitMime));
        Assert.True(client.Capabilities.Contains(SmtpCapability.Pipelining));
        Assert.True(client.Capabilities.Contains(SmtpCapability.Authentication));
        Assert.False(client.Capabilities.Contains(SmtpCapability.UTF8));
        long maxSize = client.MaxSize;
        Assert.Equal(5_000_000_000, maxSize);
        Assert.Equal(["LOGIN", "PLAIN", "XOAUTH2"], client.AuthenticationMechanisms.Order(StringComparer.Ordinal));
    }

    [Theory]
    [InlineData(new[] { "PLAIN", "LOGIN", "XOAUTH2" }, "PLAIN")]
    [InlineData(new[] { "LOGIN", "XOAUTH2" }, "LOGIN")]
    public async Task Credentials_pick_the_strongest_common_password_mechanism_and_never_xoauth2(string[] advertised, string expected)
    {
        await using ScriptedSmtpServer server = ScriptedSmtpServer.Start(new SmtpServerOptions { AuthMechanisms = advertised });
        using var client = new SmtpClient();
        await client.ConnectAsync(server.Host, server.Port, SecureSocketOptions.None, _cancellationToken);

        await client.AuthenticateAsync("sender@example.com", "secret", _cancellationToken);
        await client.SendAsync(new TestMessageBuilder(90).Build().Message, _cancellationToken);

        Assert.Equal(expected, Assert.Single(server.Messages).AuthenticationMechanism);
    }

    [Fact]
    public async Task Credentials_fail_without_sending_anything_when_only_xoauth2_is_offered()
    {
        await using ScriptedSmtpServer server = ScriptedSmtpServer.Start(new SmtpServerOptions { AuthMechanisms = ["XOAUTH2"] });
        await using FaultProxy proxy = FaultProxy.Start(server.Host, server.Port, ProxyProtocol.Smtp);
        using var client = new SmtpClient();
        await client.ConnectAsync(proxy.Host, proxy.Port, SecureSocketOptions.None, _cancellationToken);

        Exception? exception = await Record.ExceptionAsync(() => client.AuthenticateAsync("sender@example.com", "secret", _cancellationToken));

        Assert.IsType<NotSupportedException>(exception);
        Assert.DoesNotContain(proxy.Transcript.ClientCommands(), c => c.StartsWith("AUTH", StringComparison.Ordinal));
        Assert.True(client.IsConnected);
    }

    [Fact]
    public async Task Xoauth2_sends_user_and_bearer_token_as_the_initial_response_of_auth()
    {
        await using ScriptedSmtpServer server = ScriptedSmtpServer.Start();
        await using FaultProxy proxy = FaultProxy.Start(server.Host, server.Port, ProxyProtocol.Smtp);
        using var client = new SmtpClient();
        await client.ConnectAsync(proxy.Host, proxy.Port, SecureSocketOptions.None, _cancellationToken);

        await client.AuthenticateAsync(new SaslMechanismOAuth2("alice@example.com", "fictional-token"), _cancellationToken);
        await client.SendAsync(new TestMessageBuilder(91).Build().Message, _cancellationToken);

        ReceivedSmtpMessage received = Assert.Single(server.Messages);
        Assert.Equal("XOAUTH2", received.AuthenticationMechanism);
        Assert.Equal("user=alice@example.com\u0001auth=Bearer fictional-token\u0001\u0001", received.AuthenticationResponse);
        Assert.Contains("AUTH XOAUTH2 ***", proxy.Transcript.ClientCommands());
        Assert.DoesNotContain(proxy.Transcript.Entries, e => e.Text.StartsWith("334", StringComparison.Ordinal));
    }

    [Theory]
    [InlineData(535, false)]
    [InlineData(454, true)]
    public async Task Rejected_authentication_throws_authentication_exception_and_keeps_the_connection(int code, bool transient)
    {
        await using ScriptedSmtpServer server = ScriptedSmtpServer.Start();
        server.RejectAt(SmtpStage.Auth, code, $"{code / 100}.7.8 Authentication rejected by the test");
        using var client = new SmtpClient();
        await client.ConnectAsync(server.Host, server.Port, SecureSocketOptions.None, _cancellationToken);

        AuthenticationException exception = await Assert.ThrowsAsync<AuthenticationException>(
            () => client.AuthenticateAsync("sender@example.com", "secret", _cancellationToken));

        // 驗證例外不帶狀態碼；暫時性（4xx）與永久性（5xx）只能從內部的 SmtpCommandException 分辨
        SmtpCommandException inner = Assert.IsType<SmtpCommandException>(exception.InnerException);
        Assert.Equal(code, (int)inner.StatusCode);
        Assert.Equal(transient, inner.IsTransient);
        Assert.True(client.IsConnected);
        Assert.False(client.IsAuthenticated);
    }
}
