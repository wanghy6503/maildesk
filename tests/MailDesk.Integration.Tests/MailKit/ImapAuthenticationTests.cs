using System.Text;
using MailDesk.ProtocolTesting.Imap;
using MailDesk.ProtocolTesting.Proxy;
using MailDesk.ProtocolTesting.Replay;
using MailKit;
using MailKit.Net.Imap;
using MailKit.Security;

namespace MailDesk.Integration.Tests.MailKit;

/// <summary>IMAP 驗證：機制的選擇方式、強制 LOGIN 或 SASL PLAIN、OAuth 權杖的實際格式，以及各種失敗的例外。</summary>
public sealed class ImapAuthenticationTests(DovecotFixture fixture)
{
    private readonly CancellationToken _cancellationToken = TestContext.Current.CancellationToken;

    [Fact]
    public async Task Credentials_use_sasl_plain_with_the_initial_response_on_the_command_line()
    {
        await using FaultProxy proxy = fixture.StartProxy();

        using ImapClient client = await fixture.CreateAccount().ConnectAsync(proxy.Host, proxy.Port, _cancellationToken);

        Assert.Equal("AUTHENTICATE PLAIN ***", proxy.Transcript.ClientCommands()[0]);
        Assert.DoesNotContain(proxy.Transcript.Entries, e => e.Text.StartsWith('+'));
    }

    [Fact]
    public async Task Without_sasl_ir_plain_waits_for_an_empty_continuation_before_sending_the_credentials()
    {
        await using FaultProxy proxy = fixture.StartProxy();
        proxy.HideCapabilities("SASL-IR");

        using ImapClient client = await fixture.CreateAccount().ConnectAsync(proxy.Host, proxy.Port, _cancellationToken);

        TranscriptEntry[] entries = [.. proxy.Transcript.Entries];
        int authenticate = Array.FindIndex(entries, e => e.Command == "AUTHENTICATE PLAIN");
        Assert.True(authenticate >= 0, "AUTHENTICATE PLAIN without an initial response was not sent.");
        Assert.Equal("+ ", entries[authenticate + 1].Text);
        Assert.Equal(("***", TranscriptDirection.ClientToServer), (entries[authenticate + 2].Text, entries[authenticate + 2].Direction));
    }

    [Fact]
    public async Task Removing_plain_from_the_mechanisms_selects_sasl_login()
    {
        ImapTestAccount account = fixture.CreateAccount();
        await using FaultProxy proxy = fixture.StartProxy();
        using var client = new ImapClient();
        await client.ConnectAsync(proxy.Host, proxy.Port, SecureSocketOptions.None, _cancellationToken);

        client.AuthenticationMechanisms.Remove("PLAIN");
        await client.AuthenticateAsync(account.UserName, account.Password, _cancellationToken);

        Assert.Equal("AUTHENTICATE LOGIN", proxy.Transcript.ClientCommands()[0]);
        Assert.True(client.IsAuthenticated);
    }

    [Fact]
    public async Task Clearing_the_mechanisms_forces_the_login_command()
    {
        ImapTestAccount account = fixture.CreateAccount();
        await using FaultProxy proxy = fixture.StartProxy();
        using var client = new ImapClient();
        await client.ConnectAsync(proxy.Host, proxy.Port, SecureSocketOptions.None, _cancellationToken);

        client.AuthenticationMechanisms.Clear();
        await client.AuthenticateAsync(account.UserName, account.Password, _cancellationToken);

        Assert.Equal($"LOGIN {account.UserName} ***", proxy.Transcript.ClientCommands()[0]);
    }

    [Fact]
    public async Task Explicit_sasl_mechanism_is_used_even_when_it_is_not_the_preferred_one()
    {
        ImapTestAccount account = fixture.CreateAccount();
        await using FaultProxy proxy = fixture.StartProxy();
        using var client = new ImapClient();
        await client.ConnectAsync(proxy.Host, proxy.Port, SecureSocketOptions.None, _cancellationToken);

        await client.AuthenticateAsync(new SaslMechanismLogin(account.UserName, account.Password), _cancellationToken);

        Assert.Equal("AUTHENTICATE LOGIN", proxy.Transcript.ClientCommands()[0]);
    }

    [Fact]
    public async Task Xoauth2_sends_the_user_and_bearer_token_as_the_initial_response()
    {
        string initial = Base64("user=alice@example.com\u0001auth=Bearer fictional-token\u0001\u0001");
        ImapScript script = ImapScript.Parse(
            $"""
            S: * OK [CAPABILITY IMAP4rev1 SASL-IR AUTH=XOAUTH2 AUTH=OAUTHBEARER] Scripted server ready
            C: <tag> AUTHENTICATE XOAUTH2 {initial}
            S: <tag> OK [CAPABILITY IMAP4rev1] alice@example.com authenticated (Success)
            C: <tag> LIST "" ""
            S: * LIST (\Noselect) "/" ""
            S: <tag> OK Success
            C: <tag> LIST "" "INBOX"
            S: * LIST (\HasNoChildren) "/" "INBOX"
            S: <tag> OK Success
            C: <tag> LOGOUT
            S: * BYE Logging out
            S: <tag> OK Logout completed
            """);
        await using ScriptedImapServer server = ScriptedImapServer.Start(script);
        using var client = new ImapClient();
        await client.ConnectAsync(server.Host, server.Port, SecureSocketOptions.None, _cancellationToken);

        // 伺服器沒有 NAMESPACE 與 LIST-EXTENDED 時，登入後的探索命令改成 LIST "" "" 與 LIST "" "INBOX"
        await client.AuthenticateAsync(new SaslMechanismOAuth2("alice@example.com", "fictional-token"), _cancellationToken);
        bool authenticated = client.IsAuthenticated;
        await client.DisconnectAsync(true, _cancellationToken);
        await server.Completion;

        Assert.True(authenticated);
    }

    [Fact]
    public async Task Oauthbearer_sends_a_gs2_header_with_host_and_a_port_of_minus_one()
    {
        string initial = Base64("n,a=alice@example.com,\u0001host=127.0.0.1\u0001port=-1\u0001auth=Bearer fictional-token\u0001\u0001");
        ImapScript script = ImapScript.Parse(
            $"""
            S: * OK [CAPABILITY IMAP4rev1 SASL-IR AUTH=XOAUTH2 AUTH=OAUTHBEARER] Scripted server ready
            C: <tag> AUTHENTICATE OAUTHBEARER {initial}
            S: <tag> NO [AUTHENTICATIONFAILED] Invalid credentials (Failure)
            """);
        await using ScriptedImapServer server = ScriptedImapServer.Start(script);
        using var client = new ImapClient();
        await client.ConnectAsync(server.Host, server.Port, SecureSocketOptions.None, _cancellationToken);

        await Assert.ThrowsAsync<AuthenticationException>(() => client.AuthenticateAsync(new SaslMechanismOAuthBearer("alice@example.com", "fictional-token"), _cancellationToken));
        await server.Completion;
    }

    [Fact]
    public async Task Rejected_oauth_token_gets_an_empty_reply_to_the_error_challenge_and_a_refreshed_token_can_retry()
    {
        // Gmail 拒絕權杖時先送出 base64 的 JSON 錯誤說明作為挑戰，用戶端必須回一個空行，伺服器才送出 NO
        string error = Base64("{\"status\":\"401\",\"schemes\":\"Bearer\",\"scope\":\"https://mail.example.com/\"}");
        string refreshed = Base64("user=alice@example.com\u0001auth=Bearer refreshed-token\u0001\u0001");
        ImapScript script = ImapScript.Parse(
            $"""
            S: * OK [CAPABILITY IMAP4rev1 SASL-IR AUTH=XOAUTH2] Scripted server ready
            C: <tag> AUTHENTICATE XOAUTH2 <any>
            S: + {error}
            C:
            S: <tag> NO [AUTHENTICATIONFAILED] Invalid credentials (Failure)
            C: <tag> AUTHENTICATE XOAUTH2 {refreshed}
            S: <tag> OK [CAPABILITY IMAP4rev1] alice@example.com authenticated (Success)
            C: <tag> LIST "" ""
            S: * LIST (\Noselect) "/" ""
            S: <tag> OK Success
            C: <tag> LIST "" "INBOX"
            S: * LIST (\HasNoChildren) "/" "INBOX"
            S: <tag> OK Success
            """);
        await using ScriptedImapServer server = ScriptedImapServer.Start(script);
        using var client = new ImapClient();
        await client.ConnectAsync(server.Host, server.Port, SecureSocketOptions.None, _cancellationToken);

        AuthenticationException exception = await Assert.ThrowsAsync<AuthenticationException>(
            () => client.AuthenticateAsync(new SaslMechanismOAuth2("alice@example.com", "expired-token"), _cancellationToken));

        // 訊息是 MailKit 的通用文字，不是伺服器的回應文字；連線仍在，但未驗證時任何命令都在用戶端就被拒絕
        Assert.Equal("Authentication failed.", exception.Message);
        Assert.True(client.IsConnected);
        await Assert.ThrowsAsync<ServiceNotAuthenticatedException>(() => client.NoOpAsync(_cancellationToken));
        await client.AuthenticateAsync(new SaslMechanismOAuth2("alice@example.com", "refreshed-token"), _cancellationToken);
        Assert.True(client.IsAuthenticated);
        await server.Completion;
    }

    [Fact]
    public async Task Wrong_password_throws_authentication_exception_and_the_same_connection_can_retry()
    {
        ImapTestAccount account = fixture.CreateAccount();
        using var client = new ImapClient();
        await client.ConnectAsync(account.Host, account.Port, SecureSocketOptions.None, _cancellationToken);

        AuthenticationException exception = await Assert.ThrowsAsync<AuthenticationException>(
            () => client.AuthenticateAsync(account.UserName, "wrong-password", _cancellationToken));

        Assert.Equal("Authentication failed.", exception.Message);
        Assert.Null(exception.InnerException);
        Assert.True(client.IsConnected);
        Assert.False(client.IsAuthenticated);
        await client.AuthenticateAsync(account.UserName, account.Password, _cancellationToken);
        Assert.True(client.IsAuthenticated);
    }

    [Fact]
    public async Task Mechanism_the_server_does_not_offer_is_sent_anyway_and_rejected_by_the_server()
    {
        ImapTestAccount account = fixture.CreateAccount();
        await using FaultProxy proxy = fixture.StartProxy();
        using var client = new ImapClient();
        await client.ConnectAsync(proxy.Host, proxy.Port, SecureSocketOptions.None, _cancellationToken);

        AuthenticationException exception = await Assert.ThrowsAsync<AuthenticationException>(
            () => client.AuthenticateAsync(new SaslMechanismOAuth2(account.UserName, "fictional-token"), _cancellationToken));

        // MailKit 不檢查伺服器是否宣告這個機制；訊息是 Dovecot 的回應文字
        Assert.Equal("Unsupported authentication mechanism.", exception.Message);
        Assert.Contains("AUTHENTICATE XOAUTH2 ***", proxy.Transcript.ClientCommands());
        Assert.True(client.IsConnected);
    }

    [Fact]
    public async Task Connection_dropped_during_authentication_throws_protocol_exception_and_the_client_can_connect_again()
    {
        ImapTestAccount account = fixture.CreateAccount();
        await using FaultProxy proxy = fixture.StartProxy();
        proxy.AddRule(new ProxyRule("AUTHENTICATE", ProxyAction.CutBeforeReply));
        using var client = new ImapClient();
        await client.ConnectAsync(proxy.Host, proxy.Port, SecureSocketOptions.None, _cancellationToken);

        ImapProtocolException exception = await Assert.ThrowsAsync<ImapProtocolException>(
            () => client.AuthenticateAsync(account.UserName, account.Password, _cancellationToken));

        Assert.Equal(ProtocolErrorType.UnexpectedDisconnect, exception.ErrorType);
        Assert.False(client.IsConnected);
        await client.ConnectAsync(proxy.Host, proxy.Port, SecureSocketOptions.None, _cancellationToken);
        await client.AuthenticateAsync(account.UserName, account.Password, _cancellationToken);
        Assert.True(client.IsAuthenticated);
    }

    private static string Base64(string text) => Convert.ToBase64String(Encoding.UTF8.GetBytes(text));
}
