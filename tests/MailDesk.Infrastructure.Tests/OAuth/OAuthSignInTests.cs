using System.Globalization;
using System.Net;
using System.Net.Http.Headers;
using System.Net.Sockets;
using System.Text;
using MailDesk.Core.Accounts;

namespace MailDesk.Infrastructure.Tests.OAuth;

public sealed class OAuthSignInTests : IAsyncDisposable
{
    private readonly OAuthHarness _harness = new(microsoftTenant: "example.com");

    private static CancellationToken Cancellation => TestContext.Current.CancellationToken;

    public ValueTask DisposeAsync() => _harness.DisposeAsync();

    [Fact]
    public async Task Google_sign_in_saves_the_refresh_token_returns_the_address_and_caches_the_access_token()
    {
        SignInRun run = await _harness.SignInAsync(_harness.GoogleClient, null, Cancellation);

        Assert.Equal(OAuthSignInOutcome.Succeeded, run.Result.Outcome);
        Assert.Equal("user@example.com", run.Result.Address);
        Assert.Equal(0, run.Result.RejectedRedirects);
        SecretId refreshToken = run.Result.RefreshToken!.Value;
        Assert.Equal(_harness.Google.CurrentRefreshToken, _harness.Secrets.ValueOf(refreshToken));

        // 轉址位址的主機是 127.0.0.1、作業系統指派的埠、根路徑省略
        Assert.Matches("^http://127\\.0\\.0\\.1:[0-9]+/\\?code=", run.RedirectUri.AbsoluteUri);
        Assert.NotEqual(0, run.RedirectUri.Port);
        Assert.Equal(200, run.RedirectStatus);
        Assert.DoesNotContain("<script", run.RedirectBody, StringComparison.OrdinalIgnoreCase);
        Assert.Contains("MailDesk", run.RedirectBody, StringComparison.Ordinal);

        // 介面拿得到授權網址：描述中的 https 授權端點
        OAuthAuthorizationStarted started = Assert.Single(run.Started);
        Assert.True(started.BrowserOpened);
        Assert.Equal(run.AuthorizationUri, started.AuthorizationUri);
        Assert.Equal("https://accounts.google.com/o/oauth2/v2/auth", started.AuthorizationUri.GetLeftPart(UriPartial.Path));

        // 交換得到的 access token 已在快取中：登入檢查不必再刷新
        AccessTokenCredential credential = Assert.IsType<AccessTokenCredential>(
            await _harness.Credentials.GetAsync(OAuthHarness.OAuthSettings(_harness.GoogleClient, refreshToken), MailService.Incoming, Cancellation));
        Assert.Equal(_harness.Google.LastAccessToken, credential.AccessToken);
        Assert.Equal(OAuthHarness.Start.AddHours(1), credential.ExpiresAt);
        Assert.Equal(["authorization_code"], _harness.Google.GrantTypes);
    }

    [Fact]
    public async Task Microsoft_sign_in_uses_localhost_the_tenant_endpoints_the_scope_and_no_client_secret()
    {
        _harness.Microsoft.AddressClaim = "preferred_username";
        _harness.Microsoft.Address = "person@example.org";

        SignInRun run = await _harness.SignInAsync(_harness.MicrosoftClient, null, Cancellation);

        Assert.Equal(OAuthSignInOutcome.Succeeded, run.Result.Outcome);
        Assert.Equal("person@example.org", run.Result.Address);
        Assert.Equal("https://login.microsoftonline.com/example.com/oauth2/v2.0/authorize", run.AuthorizationUri.GetLeftPart(UriPartial.Path));
        Assert.Matches("^http://localhost:[0-9]+/\\?code=", run.RedirectUri.AbsoluteUri);
        IReadOnlyDictionary<string, string> exchange = Assert.Single(_harness.Microsoft.TokenRequests);
        Assert.Equal("authorization_code", exchange["grant_type"]);
        Assert.False(exchange.ContainsKey("client_secret"));
        Assert.Contains("https://outlook.office.com/IMAP.AccessAsUser.All", exchange["scope"], StringComparison.Ordinal);
        Assert.Equal(_harness.Microsoft.CurrentRefreshToken, _harness.Secrets.ValueOf(run.Result.RefreshToken!.Value));
    }

    [Theory]
    [InlineData("zh-TW", "登入完成")]
    [InlineData("en", "Sign-in complete")]
    public async Task Completion_page_is_in_the_interface_language_and_has_no_script(string culture, string heading)
    {
        CultureInfo previous = CultureInfo.CurrentUICulture;
        CultureInfo.CurrentUICulture = CultureInfo.GetCultureInfo(culture);
        SignInRun run;
        try
        {
            run = await _harness.SignInAsync(_harness.GoogleClient, null, Cancellation);
        }
        finally
        {
            CultureInfo.CurrentUICulture = previous;
        }

        Assert.Contains($"<html lang=\"{culture}\">", run.RedirectBody, StringComparison.Ordinal);
        Assert.Contains(heading, run.RedirectBody, StringComparison.Ordinal);
        Assert.DoesNotContain("<script", run.RedirectBody, StringComparison.OrdinalIgnoreCase);
    }

    [Fact]
    public async Task Microsoft_redirect_is_accepted_on_both_the_IPv4_and_the_IPv6_loopback_address()
    {
        Assert.SkipUnless(Socket.OSSupportsIPv6, "This machine has no IPv6; only the IPv4 loopback address is verified by the other tests.");
        foreach (IPAddress address in new[] { IPAddress.IPv6Loopback, IPAddress.Loopback })
        {
            await using var harness = new OAuthHarness();
            Task<OAuthSignInResult> signIn = harness.Authorizer.SignInAsync(harness.MicrosoftClient, cancellationToken: Cancellation);
            Uri redirect = harness.Microsoft.Authorize(await harness.Browser.Opened.WaitAsync(OAuthHarness.Patience, Cancellation));
            Assert.SkipWhen(
                harness.Log.Entries.Any(entry => entry.Message.Contains("IPv4 only", StringComparison.Ordinal)),
                "The IPv6 loopback address could not be bound on this machine; only IPv4 is verified.");

            (int status, string body) = await Loopback.GetAtAsync(address, redirect, Cancellation);

            Assert.Equal(200, status);
            Assert.DoesNotContain("<script", body, StringComparison.OrdinalIgnoreCase);
            OAuthSignInResult result = await signIn.WaitAsync(OAuthHarness.Patience, Cancellation);
            harness.Observe(result);
            Assert.Equal(OAuthSignInOutcome.Succeeded, result.Outcome);
        }
    }

    [Fact]
    public async Task Redirect_with_a_wrong_or_missing_state_gets_400_no_token_exchange_and_the_flow_keeps_waiting()
    {
        Task<OAuthSignInResult> signIn = _harness.Authorizer.SignInAsync(_harness.GoogleClient, cancellationToken: Cancellation);
        Uri redirect = _harness.Google.Authorize(await _harness.Browser.Opened.WaitAsync(OAuthHarness.Patience, Cancellation));
        string code = Query(redirect, "code");
        string root = redirect.GetLeftPart(UriPartial.Path);

        (int wrongState, string wrongBody) = await Loopback.GetAsync(new Uri($"{root}?code={code}&state=forged-state-value"), Cancellation);
        (int missingState, _) = await Loopback.GetAsync(new Uri($"{root}?code={code}"), Cancellation);
        (int duplicateState, _) = await Loopback.GetAsync(new Uri($"{root}?code={code}&state={Query(redirect, "state")}&state=forged"), Cancellation);

        Assert.Equal(400, wrongState);
        Assert.Equal(400, missingState);
        Assert.Equal(400, duplicateState);
        Assert.DoesNotContain("<script", wrongBody, StringComparison.OrdinalIgnoreCase);
        Assert.Empty(_harness.Google.TokenRequests);
        Assert.False(signIn.IsCompleted);

        (int status, _) = await Loopback.GetAsync(redirect, Cancellation);
        OAuthSignInResult result = await signIn.WaitAsync(OAuthHarness.Patience, Cancellation);
        _harness.Observe(result);

        Assert.Equal(200, status);
        Assert.Equal(OAuthSignInOutcome.Succeeded, result.Outcome);
        Assert.Equal(3, result.RejectedRedirects);
        Assert.Contains(_harness.Log.Entries, entry => entry.Message.Contains("state-mismatch", StringComparison.Ordinal));
    }

    [Fact]
    public async Task Requests_for_another_path_get_404_and_other_methods_get_405_while_the_flow_keeps_waiting()
    {
        Task<OAuthSignInResult> signIn = _harness.Authorizer.SignInAsync(_harness.GoogleClient, cancellationToken: Cancellation);
        Uri redirect = _harness.Google.Authorize(await _harness.Browser.Opened.WaitAsync(OAuthHarness.Patience, Cancellation));

        (int favicon, _) = await Loopback.GetAsync(new Uri($"http://127.0.0.1:{redirect.Port}/favicon.ico"), Cancellation);
        (int otherPath, _) = await Loopback.GetAsync(new Uri($"http://127.0.0.1:{redirect.Port}/callback{redirect.Query}"), Cancellation);
        (int post, _) = await Loopback.SendRawAsync(
            IPAddress.Loopback,
            redirect.Port,
            Encoding.ASCII.GetBytes($"POST {redirect.PathAndQuery} HTTP/1.1\r\nHost: 127.0.0.1\r\nContent-Length: 0\r\n\r\n"),
            Cancellation);

        Assert.Equal(404, favicon);
        Assert.Equal(404, otherPath);
        Assert.Equal(405, post);
        Assert.Empty(_harness.Google.TokenRequests);
        Assert.False(signIn.IsCompleted);

        await Loopback.GetAsync(redirect, Cancellation);
        OAuthSignInResult result = await signIn.WaitAsync(OAuthHarness.Patience, Cancellation);
        _harness.Observe(result);
        Assert.Equal(OAuthSignInOutcome.Succeeded, result.Outcome);
        Assert.Equal(0, result.RejectedRedirects);
    }

    [Fact]
    public async Task Stalled_and_garbage_connections_do_not_keep_the_right_redirect_from_completing()
    {
        Task<OAuthSignInResult> signIn = _harness.Authorizer.SignInAsync(_harness.GoogleClient, cancellationToken: Cancellation);
        Uri redirect = _harness.Google.Authorize(await _harness.Browser.Opened.WaitAsync(OAuthHarness.Patience, Cancellation));

        // 連上後什麼都不送，以及送了一半的請求：兩者都卡住，直到伺服器的讀取期限
        using var silent = new TcpClient(AddressFamily.InterNetwork);
        await silent.ConnectAsync(IPAddress.Loopback, redirect.Port, Cancellation);
        using var partial = new TcpClient(AddressFamily.InterNetwork);
        await partial.ConnectAsync(IPAddress.Loopback, redirect.Port, Cancellation);
        await partial.GetStream().WriteAsync("GET /?state="u8.ToArray(), Cancellation);

        // 不是 HTTP 的位元組，以及到達 8 KiB 上限仍沒有結束的標頭
        (int garbage, _) = await Loopback.SendRawAsync(IPAddress.Loopback, redirect.Port, [0x16, 0x03, 0x01, 0x00, 0xff, 0x0d, 0x0a, 0x0d, 0x0a], Cancellation);
        (int oversized, _) = await Loopback.SendRawAsync(
            IPAddress.Loopback,
            redirect.Port,
            Encoding.ASCII.GetBytes("GET /?" + new string('a', (8 * 1024) - 6)),
            Cancellation);

        Assert.Equal(400, garbage);
        Assert.Equal(431, oversized);

        (int status, _) = await Loopback.GetAsync(redirect, Cancellation);
        OAuthSignInResult result = await signIn.WaitAsync(OAuthHarness.Patience, Cancellation);
        _harness.Observe(result);
        Assert.Equal(200, status);
        Assert.Equal(OAuthSignInOutcome.Succeeded, result.Outcome);

        // 卡住的連線在讀取期限到了之後被伺服器關閉
        _harness.Time.Advance(TimeSpan.FromSeconds(10));
        Assert.Equal(string.Empty, await Loopback.ReadToEndAsync(silent.GetStream(), Cancellation).WaitAsync(OAuthHarness.Patience, Cancellation));
    }

    [Fact]
    public async Task Stalled_connection_is_closed_after_ten_seconds_while_the_flow_keeps_waiting()
    {
        Task<OAuthSignInResult> signIn = _harness.Authorizer.SignInAsync(_harness.GoogleClient, cancellationToken: Cancellation);
        Uri redirect = _harness.Google.Authorize(await _harness.Browser.Opened.WaitAsync(OAuthHarness.Patience, Cancellation));
        using var silent = new TcpClient(AddressFamily.InterNetwork);
        await silent.ConnectAsync(IPAddress.Loopback, redirect.Port, Cancellation);
        Task<string> closed = Loopback.ReadToEndAsync(silent.GetStream(), Cancellation);

        await WaitUntilAsync(() => _harness.Time.Advance(TimeSpan.FromSeconds(10)), closed);

        Assert.Equal(string.Empty, await closed);
        Assert.Contains(_harness.Log.Entries, entry => entry.Message.Contains("read-timeout", StringComparison.Ordinal));
        Assert.False(signIn.IsCompleted);
        await Loopback.GetAsync(redirect, Cancellation);
        _harness.Observe(await signIn.WaitAsync(OAuthHarness.Patience, Cancellation));
    }

    [Fact]
    public async Task User_who_denies_access_ends_the_flow_with_authorization_denied_and_nothing_saved()
    {
        _harness.Google.AuthorizationError = "access_denied";
        int secretsBefore = _harness.Secrets.Values.Count;

        SignInRun run = await _harness.SignInAsync(_harness.GoogleClient, null, Cancellation);

        Assert.Equal(OAuthSignInOutcome.Failed, run.Result.Outcome);
        Assert.Equal(MailErrorReason.AuthorizationDenied, run.Result.Error!.Reason);
        Assert.Equal(MailErrorCategory.Policy, run.Result.Error.Category);
        Assert.Equal(200, run.RedirectStatus);
        Assert.DoesNotContain("<script", run.RedirectBody, StringComparison.OrdinalIgnoreCase);
        Assert.Empty(_harness.Google.TokenRequests);
        Assert.Equal(secretsBefore, _harness.Secrets.Values.Count);
    }

    [Theory]
    [InlineData("unauthorized_client", MailErrorReason.ClientRegistrationInvalid)]
    [InlineData("invalid_scope", MailErrorReason.ClientRegistrationInvalid)]
    [InlineData("temporarily_unavailable", MailErrorReason.ServerUnavailable)]
    [InlineData("server_error", MailErrorReason.ServerUnavailable)]
    [InlineData("invalid_request", MailErrorReason.UnexpectedResponse)]
    public async Task Other_authorization_errors_are_classified_by_their_code(string error, MailErrorReason reason)
    {
        _harness.Microsoft.AuthorizationError = error;

        SignInRun run = await _harness.SignInAsync(_harness.MicrosoftClient, null, Cancellation);

        Assert.Equal(OAuthSignInOutcome.Failed, run.Result.Outcome);
        Assert.Equal(reason, run.Result.Error!.Reason);
        Assert.Contains("error=" + error, run.Result.Error.Diagnostic, StringComparison.Ordinal);
        Assert.Empty(_harness.Microsoft.TokenRequests);
    }

    [Fact]
    public async Task Flow_ends_after_ten_minutes_without_a_redirect_and_stops_listening()
    {
        Task<OAuthSignInResult> signIn = _harness.Authorizer.SignInAsync(_harness.GoogleClient, cancellationToken: Cancellation);
        Uri authorization = await _harness.Browser.Opened.WaitAsync(OAuthHarness.Patience, Cancellation);
        int port = new Uri(Query(authorization, "redirect_uri")).Port;

        _harness.Time.Advance(TimeSpan.FromMinutes(10) - TimeSpan.FromSeconds(1));
        Assert.False(signIn.IsCompleted);
        _harness.Time.Advance(TimeSpan.FromSeconds(1));
        OAuthSignInResult result = await signIn.WaitAsync(OAuthHarness.Patience, Cancellation);
        _harness.Observe(result);

        Assert.Equal(OAuthSignInOutcome.TimedOut, result.Outcome);
        Assert.Null(result.RefreshToken);
        Assert.True(await Loopback.RefusesAsync(IPAddress.Loopback, port, Cancellation));
        Assert.Empty(_harness.Google.TokenRequests);
    }

    [Fact]
    public async Task Cancelling_ends_the_flow_without_an_exception_and_stops_listening()
    {
        using var cancel = CancellationTokenSource.CreateLinkedTokenSource(Cancellation);
        Task<OAuthSignInResult> signIn = _harness.Authorizer.SignInAsync(_harness.GoogleClient, cancellationToken: cancel.Token);
        Uri authorization = await _harness.Browser.Opened.WaitAsync(OAuthHarness.Patience, Cancellation);
        int port = new Uri(Query(authorization, "redirect_uri")).Port;

        await cancel.CancelAsync();
        OAuthSignInResult result = await signIn.WaitAsync(OAuthHarness.Patience, Cancellation);
        _harness.Observe(result);

        Assert.Equal(OAuthSignInOutcome.Cancelled, result.Outcome);
        Assert.True(await Loopback.RefusesAsync(IPAddress.Loopback, port, Cancellation));
        Assert.Empty(_harness.Google.TokenRequests);
    }

    [Fact]
    public async Task Browser_that_does_not_open_still_hands_out_the_address_to_copy_and_the_flow_continues()
    {
        _harness.Browser.Opens = false;

        SignInRun run = await _harness.SignInAsync(_harness.GoogleClient, null, Cancellation);

        Assert.False(Assert.Single(run.Started).BrowserOpened);
        Assert.Equal(OAuthSignInOutcome.Succeeded, run.Result.Outcome);
    }

    [Theory]
    [InlineData(OAuthProvider.Google, "openid email")]
    [InlineData(OAuthProvider.Microsoft, "https://outlook.office.com/IMAP.AccessAsUser.All offline_access openid email")]
    public async Task Granted_scope_without_mail_access_fails_and_saves_nothing(OAuthProvider provider, string grantedScope)
    {
        OAuthClientRegistration client = provider == OAuthProvider.Google ? _harness.GoogleClient : _harness.MicrosoftClient;
        _harness.ServerFor(client).GrantedScope = grantedScope;
        int secretsBefore = _harness.Secrets.Values.Count;

        SignInRun run = await _harness.SignInAsync(client, null, Cancellation);

        Assert.Equal(OAuthSignInOutcome.Failed, run.Result.Outcome);
        Assert.Equal(MailErrorReason.ScopeNotGranted, run.Result.Error!.Reason);
        Assert.Equal(secretsBefore, _harness.Secrets.Values.Count);
    }

    [Fact]
    public async Task Response_without_a_scope_field_grants_what_was_requested()
    {
        _harness.Google.OmitScope = true;

        SignInRun run = await _harness.SignInAsync(_harness.GoogleClient, null, Cancellation);

        Assert.Equal(OAuthSignInOutcome.Succeeded, run.Result.Outcome);
    }

    [Fact]
    public async Task Scope_comparison_ignores_case_and_extra_scopes()
    {
        _harness.Microsoft.GrantedScope = "https://outlook.office.com/imap.accessasuser.all https://outlook.office.com/smtp.send https://outlook.office.com/User.Read";

        SignInRun run = await _harness.SignInAsync(_harness.MicrosoftClient, null, Cancellation);

        Assert.Equal(OAuthSignInOutcome.Succeeded, run.Result.Outcome);
    }

    [Fact]
    public async Task Response_without_a_refresh_token_fails_and_saves_nothing()
    {
        _harness.Microsoft.IssueRefreshToken = false;
        int secretsBefore = _harness.Secrets.Values.Count;

        SignInRun run = await _harness.SignInAsync(_harness.MicrosoftClient, null, Cancellation);

        Assert.Equal(MailErrorReason.ScopeNotGranted, run.Result.Error!.Reason);
        Assert.Equal("no-refresh-token", run.Result.Error.Diagnostic);
        Assert.Equal(secretsBefore, _harness.Secrets.Values.Count);
    }

    [Fact]
    public async Task Id_token_without_an_address_fails_and_saves_nothing()
    {
        _harness.Microsoft.AddressClaim = "preferred_username";
        _harness.Microsoft.Address = "+886 2 0000 0000";
        int secretsBefore = _harness.Secrets.Values.Count;

        SignInRun run = await _harness.SignInAsync(_harness.MicrosoftClient, null, Cancellation);

        Assert.Equal(MailErrorReason.UnexpectedResponse, run.Result.Error!.Reason);
        Assert.Equal(secretsBefore, _harness.Secrets.Values.Count);
    }

    [Fact]
    public async Task Exchange_rejected_for_an_invalid_client_fails_with_client_registration_invalid_and_saves_nothing()
    {
        _harness.Google.InjectResponse(HttpStatusCode.Unauthorized, """{"error":"invalid_client","error_description":"The OAuth client was not found."}""");
        int secretsBefore = _harness.Secrets.Values.Count;

        SignInRun run = await _harness.SignInAsync(_harness.GoogleClient, null, Cancellation);

        Assert.Equal(MailErrorReason.ClientRegistrationInvalid, run.Result.Error!.Reason);
        Assert.Equal("http=401; error=invalid_client", run.Result.Error.Diagnostic);
        Assert.Equal(secretsBefore, _harness.Secrets.Values.Count);
    }

    [Fact]
    public async Task Exchange_that_cannot_reach_the_token_endpoint_fails_as_a_network_error()
    {
        _harness.Google.Inject(_ => throw new HttpRequestException(HttpRequestError.NameResolutionError, "Simulated name resolution failure."));

        SignInRun run = await _harness.SignInAsync(_harness.GoogleClient, null, Cancellation);

        Assert.Equal(MailErrorReason.Unreachable, run.Result.Error!.Reason);
        Assert.Equal(MailErrorCategory.Network, run.Result.Error.Category);
    }

    [Fact]
    public async Task Reauthorization_with_another_account_fails_and_creates_no_secret()
    {
        int secretsBefore = _harness.Secrets.Values.Count;

        SignInRun run = await _harness.SignInAsync(_harness.GoogleClient, "someone-else@example.com", Cancellation);

        Assert.Equal(OAuthSignInOutcome.WrongAccount, run.Result.Outcome);
        Assert.Equal("user@example.com", run.Result.Address);
        Assert.Null(run.Result.RefreshToken);
        Assert.Equal(secretsBefore, _harness.Secrets.Values.Count);
        Assert.DoesNotContain("example.com", run.Result.ToString(), StringComparison.Ordinal);
    }

    [Fact]
    public async Task Reauthorization_compares_the_address_without_case()
    {
        SignInRun run = await _harness.SignInAsync(_harness.GoogleClient, "User@Example.COM", Cancellation);

        Assert.Equal(OAuthSignInOutcome.Succeeded, run.Result.Outcome);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task Unreadable_client_secret_fails_before_the_browser_opens(bool undecryptable)
    {
        SecretId clientSecret = _harness.GoogleClient.ClientSecret!.Value;
        if (undecryptable)
        {
            _harness.Secrets.MakeUndecryptable(clientSecret);
        }
        else
        {
            _harness.Secrets.Delete(clientSecret);
        }

        OAuthSignInResult result = await _harness.Authorizer.SignInAsync(_harness.GoogleClient, cancellationToken: Cancellation);
        _harness.Observe(result);

        Assert.Equal(undecryptable ? MailErrorReason.SecretUndecryptable : MailErrorReason.SecretMissing, result.Error!.Reason);
        Assert.Equal("client-secret", result.Error.Diagnostic);
        Assert.Equal(0, _harness.Browser.OpenCount);
    }

    [Fact]
    public async Task Fake_server_accepts_each_authorization_code_once_and_only_with_the_right_verifier()
    {
        // 驗證假伺服器本身的核對：成功的流程因此證明了 PKCE 與 redirect_uri 都正確
        Task<OAuthSignInResult> signIn = _harness.Authorizer.SignInAsync(_harness.GoogleClient, cancellationToken: Cancellation);
        Uri authorization = await _harness.Browser.Opened.WaitAsync(OAuthHarness.Patience, Cancellation);
        Uri redirect = _harness.Google.Authorize(authorization);
        await Loopback.GetAsync(redirect, Cancellation);
        _harness.Observe(await signIn.WaitAsync(OAuthHarness.Patience, Cancellation));
        IReadOnlyDictionary<string, string> exchange = Assert.Single(_harness.Google.TokenRequests);

        HttpStatusCode replay = await PostTokenAsync(exchange);
        Uri second = _harness.Google.Authorize(authorization);
        HttpStatusCode wrongVerifier = await PostTokenAsync(new Dictionary<string, string>(exchange)
        {
            ["code"] = Query(second, "code"),
            ["code_verifier"] = new string('v', 43),
        });

        Assert.Equal(HttpStatusCode.BadRequest, replay);
        Assert.Equal(HttpStatusCode.BadRequest, wrongVerifier);
    }

    private static string Query(Uri uri, string name) =>
        uri.Query.TrimStart('?').Split('&').Select(pair => pair.Split('=', 2)).Where(pair => pair[0] == name).Select(pair => Uri.UnescapeDataString(pair[1])).Single();

    /// <summary>反覆推進時間直到工作完成：被測的元件可能在推進之後才建立它的計時器。</summary>
    private static async Task WaitUntilAsync(Action advance, Task task)
    {
        DateTime deadline = DateTime.UtcNow + OAuthHarness.Patience;
        while (!task.IsCompleted && DateTime.UtcNow < deadline)
        {
            advance();
            await Task.WhenAny(task, Task.Delay(50, Cancellation));
        }
    }

    private async Task<HttpStatusCode> PostTokenAsync(IReadOnlyDictionary<string, string> form)
    {
        using var content = new FormUrlEncodedContent(form);
        content.Headers.ContentType = new MediaTypeHeaderValue("application/x-www-form-urlencoded");
        using HttpResponseMessage response = await _harness.Http.PostAsync(new Uri("https://oauth2.googleapis.com/token"), content, Cancellation);
        return response.StatusCode;
    }
}
