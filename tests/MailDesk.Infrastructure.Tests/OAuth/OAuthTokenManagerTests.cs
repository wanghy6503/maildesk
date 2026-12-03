using System.Net;
using MailDesk.Core.Accounts;
using MailDesk.Infrastructure.OAuth;
using Microsoft.Extensions.Logging;

namespace MailDesk.Infrastructure.Tests.OAuth;

public sealed class OAuthTokenManagerTests : IAsyncDisposable
{
    private readonly OAuthHarness _harness = new();

    private static CancellationToken Cancellation => TestContext.Current.CancellationToken;

    public ValueTask DisposeAsync() => _harness.DisposeAsync();

    [Fact]
    public async Task Cached_access_token_is_used_until_less_than_five_minutes_remain()
    {
        SecretId refreshToken = _harness.ProvisionRefreshToken(_harness.Google);

        OAuthAccessToken first = await GetAsync(_harness.GoogleClient, refreshToken);
        _harness.Time.Advance(TimeSpan.FromMinutes(55));
        OAuthAccessToken stillCached = await GetAsync(_harness.GoogleClient, refreshToken);
        _harness.Time.Advance(TimeSpan.FromSeconds(1));
        OAuthAccessToken refreshed = await GetAsync(_harness.GoogleClient, refreshToken);

        Assert.Equal(OAuthHarness.Start.AddHours(1), first.ExpiresAt);
        Assert.Same(first, stillCached);
        Assert.NotEqual(first.Value, refreshed.Value);
        Assert.Equal(_harness.Google.LastAccessToken, refreshed.Value);
        Assert.Equal(["refresh_token", "refresh_token"], _harness.Google.GrantTypes);
    }

    [Theory]
    [InlineData(null, 3600)]
    [InlineData(1800L, 1800)]
    [InlineData(0L, 3600)]
    public async Task Expiry_comes_from_expires_in_or_defaults_to_one_hour(long? expiresIn, int expectedSeconds)
    {
        _harness.Google.ExpiresIn = expiresIn;
        SecretId refreshToken = _harness.ProvisionRefreshToken(_harness.Google);

        OAuthAccessToken token = await GetAsync(_harness.GoogleClient, refreshToken);

        Assert.Equal(OAuthHarness.Start.AddSeconds(expectedSeconds), token.ExpiresAt);
    }

    [Fact]
    public async Task Google_refresh_sends_the_client_secret_and_no_scope_while_Microsoft_sends_the_scope_and_no_secret()
    {
        await GetAsync(_harness.GoogleClient, _harness.ProvisionRefreshToken(_harness.Google));
        await GetAsync(_harness.MicrosoftClient, _harness.ProvisionRefreshToken(_harness.Microsoft));

        IReadOnlyDictionary<string, string> google = Assert.Single(_harness.Google.TokenRequests);
        IReadOnlyDictionary<string, string> microsoft = Assert.Single(_harness.Microsoft.TokenRequests);
        Assert.Equal(_harness.Google.ClientSecretValue, google["client_secret"]);
        Assert.False(google.ContainsKey("scope"));
        Assert.False(microsoft.ContainsKey("client_secret"));
        Assert.Equal(OAuthProviderDescriptor.Microsoft.ScopeParameter, microsoft["scope"]);
        Assert.Equal(OAuthHarness.MicrosoftClientId, microsoft["client_id"]);
    }

    [Fact]
    public async Task Rotated_refresh_token_is_saved_before_the_new_access_token_is_used()
    {
        _harness.Microsoft.RotateRefreshTokens = true;
        SecretId refreshToken = _harness.ProvisionRefreshToken(_harness.Microsoft);
        string original = _harness.Secrets.ValueOf(refreshToken)!;

        OAuthAccessToken token = await GetAsync(_harness.MicrosoftClient, refreshToken);

        Assert.Equal(_harness.Microsoft.LastAccessToken, token.Value);
        Assert.NotEqual(original, _harness.Microsoft.CurrentRefreshToken);
        Assert.Equal(_harness.Microsoft.CurrentRefreshToken, _harness.Secrets.ValueOf(refreshToken));
        Assert.Equal("replace:" + refreshToken.LogPrefix, _harness.Secrets.Operations[^1]);

        // 之後的刷新使用輪替後的 refresh token（舊的已經失效）
        _harness.Time.Advance(TimeSpan.FromHours(1));
        OAuthAccessToken next = await GetAsync(_harness.MicrosoftClient, refreshToken);
        Assert.Equal(_harness.Microsoft.LastAccessToken, next.Value);
    }

    [Fact]
    public async Task Refresh_token_that_comes_back_unchanged_is_not_written_again()
    {
        SecretId refreshToken = _harness.ProvisionRefreshToken(_harness.Google);
        int operations = _harness.Secrets.Operations.Count;

        await GetAsync(_harness.GoogleClient, refreshToken);

        Assert.Equal(operations, _harness.Secrets.Operations.Count);
    }

    [Fact]
    public async Task Failed_save_of_a_rotated_refresh_token_is_logged_and_the_new_tokens_are_still_used()
    {
        _harness.Microsoft.RotateRefreshTokens = true;
        SecretId refreshToken = _harness.ProvisionRefreshToken(_harness.Microsoft);
        string original = _harness.Secrets.ValueOf(refreshToken)!;
        _harness.Secrets.FailReplace = true;

        OAuthAccessToken token = await GetAsync(_harness.MicrosoftClient, refreshToken);

        Assert.Equal(_harness.Microsoft.LastAccessToken, token.Value);
        Assert.Equal(original, _harness.Secrets.ValueOf(refreshToken));
        Assert.Contains(_harness.Log.Entries, entry => entry.Level == LogLevel.Error && entry.Message.Contains(refreshToken.LogPrefix, StringComparison.Ordinal));

        // 本次執行繼續使用記憶體中新的 refresh token：伺服器已經不接受舊的
        _harness.Time.Advance(TimeSpan.FromHours(1));
        OAuthAccessToken second = await GetAsync(_harness.MicrosoftClient, refreshToken);
        Assert.Equal(_harness.Microsoft.LastAccessToken, second.Value);

        // 寫入恢復之後，最新的 refresh token 被保存
        _harness.Secrets.FailReplace = false;
        _harness.Time.Advance(TimeSpan.FromHours(1));
        await GetAsync(_harness.MicrosoftClient, refreshToken);
        Assert.Equal(_harness.Microsoft.CurrentRefreshToken, _harness.Secrets.ValueOf(refreshToken));
    }

    [Fact]
    public async Task Concurrent_requests_for_one_refresh_token_send_a_single_refresh()
    {
        SecretId refreshToken = _harness.ProvisionRefreshToken(_harness.Google);
        _harness.Google.RefreshGate = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);

        Task<OAuthAccessToken>[] requests = [.. Enumerable.Range(0, 8).Select(_ => _harness.Tokens.GetAccessTokenAsync(_harness.GoogleClient, refreshToken, Cancellation).AsTask())];
        await _harness.Google.RefreshArrived.WaitAsync(OAuthHarness.Patience, Cancellation);
        Task<OAuthAccessToken> late = _harness.Tokens.GetAccessTokenAsync(_harness.GoogleClient, refreshToken, Cancellation).AsTask();
        Assert.DoesNotContain(requests, request => request.IsCompleted);
        _harness.Google.RefreshGate.SetResult();
        OAuthAccessToken[] tokens = await Task.WhenAll(requests.Append(late)).WaitAsync(OAuthHarness.Patience, Cancellation);

        Assert.Single(_harness.Google.TokenRequests);
        Assert.All(tokens, token => Assert.Same(tokens[0], token));
    }

    [Fact]
    public async Task Concurrent_requests_share_a_failed_refresh_and_the_next_request_tries_again()
    {
        SecretId refreshToken = _harness.ProvisionRefreshToken(_harness.Google);
        _harness.Google.RefreshGate = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        _harness.Google.InjectResponse(HttpStatusCode.ServiceUnavailable, """{"error":"temporarily_unavailable"}""");

        Task<OAuthAccessToken>[] requests = [.. Enumerable.Range(0, 4).Select(_ => _harness.Tokens.GetAccessTokenAsync(_harness.GoogleClient, refreshToken, Cancellation).AsTask())];
        await _harness.Google.RefreshArrived.WaitAsync(OAuthHarness.Patience, Cancellation);
        _harness.Google.RefreshGate.SetResult();
        foreach (Task<OAuthAccessToken> request in requests)
        {
            MailError error = await _harness.FailureOfAsync(() => request.WaitAsync(OAuthHarness.Patience, Cancellation));
            Assert.Equal(MailErrorReason.ServerUnavailable, error.Reason);
        }

        Assert.Single(_harness.Google.TokenRequests);
        await GetAsync(_harness.GoogleClient, refreshToken);
        Assert.Equal(2, _harness.Google.TokenRequests.Count);
    }

    [Fact]
    public async Task Cancelling_one_waiter_leaves_the_refresh_running_for_the_others()
    {
        SecretId refreshToken = _harness.ProvisionRefreshToken(_harness.Google);
        _harness.Google.RefreshGate = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        using var impatient = CancellationTokenSource.CreateLinkedTokenSource(Cancellation);

        Task<OAuthAccessToken> cancelled = _harness.Tokens.GetAccessTokenAsync(_harness.GoogleClient, refreshToken, impatient.Token).AsTask();
        Task<OAuthAccessToken> patient = _harness.Tokens.GetAccessTokenAsync(_harness.GoogleClient, refreshToken, Cancellation).AsTask();
        await _harness.Google.RefreshArrived.WaitAsync(OAuthHarness.Patience, Cancellation);
        await impatient.CancelAsync();
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => cancelled);
        _harness.Google.RefreshGate.SetResult();

        OAuthAccessToken token = await patient.WaitAsync(OAuthHarness.Patience, Cancellation);
        _harness.Observe(token);
        Assert.Equal(_harness.Google.LastAccessToken, token.Value);
        Assert.Single(_harness.Google.TokenRequests);
    }

    [Fact]
    public async Task Reject_discards_only_the_token_that_is_still_cached()
    {
        SecretId refreshToken = _harness.ProvisionRefreshToken(_harness.Google);
        OAuthAccessToken first = await GetAsync(_harness.GoogleClient, refreshToken);

        _harness.Tokens.Reject(refreshToken, "some-other-access-token");
        Assert.Same(first, await GetAsync(_harness.GoogleClient, refreshToken));

        _harness.Tokens.Reject(refreshToken, first.Value);
        OAuthAccessToken second = await GetAsync(_harness.GoogleClient, refreshToken);
        Assert.NotEqual(first.Value, second.Value);

        // 另一條連線晚一步回報舊的權杖被拒：剛刷新的權杖不受影響
        _harness.Tokens.Reject(refreshToken, first.Value);
        Assert.Same(second, await GetAsync(_harness.GoogleClient, refreshToken));
        Assert.Equal(2, _harness.Google.TokenRequests.Count);
    }

    [Fact]
    public async Task Forget_drops_the_cached_token()
    {
        SecretId refreshToken = _harness.ProvisionRefreshToken(_harness.Google);
        OAuthAccessToken first = await GetAsync(_harness.GoogleClient, refreshToken);

        _harness.Authorizer.ForgetAccessToken(refreshToken);

        Assert.NotEqual(first.Value, (await GetAsync(_harness.GoogleClient, refreshToken)).Value);
    }

    [Fact]
    public async Task Revoked_refresh_token_fails_with_authorization_revoked()
    {
        SecretId refreshToken = _harness.ProvisionRefreshToken(_harness.Google);
        _harness.Google.RevokeRefreshToken();

        MailError error = await _harness.FailureOfAsync(() => GetAsync(_harness.GoogleClient, refreshToken));

        Assert.Equal(MailErrorReason.AuthorizationRevoked, error.Reason);
        Assert.Equal("http=400; error=invalid_grant", error.Diagnostic);
        Assert.Contains(_harness.Log.Entries, entry => entry.Level == LogLevel.Warning && entry.Message.Contains("invalid_grant", StringComparison.Ordinal));
    }

    [Fact]
    public async Task Client_rejected_by_the_token_endpoint_fails_with_client_registration_invalid()
    {
        SecretId refreshToken = _harness.ProvisionRefreshToken(_harness.Google);
        _harness.Secrets.Replace(_harness.GoogleClient.ClientSecret!.Value, "client-secret-that-is-wrong");

        MailError error = await _harness.FailureOfAsync(() => GetAsync(_harness.GoogleClient, refreshToken));

        Assert.Equal(MailErrorReason.ClientRegistrationInvalid, error.Reason);
        Assert.Equal("http=401; error=invalid_client", error.Diagnostic);
    }

    /// <summary>
    /// 權杖端點錯誤的分類表。Microsoft 的錯誤代碼優先於 error 欄位：條件式存取以 invalid_grant 回應，
    /// 但重新登入也無法解決，所以是政策而不是授權失效。
    /// </summary>
    public static TheoryData<int, string, long[], MailErrorReason> TokenErrors => new()
    {
        { 400, "invalid_grant", [], MailErrorReason.AuthorizationRevoked },
        { 400, "interaction_required", [], MailErrorReason.AuthorizationRevoked },
        { 400, "consent_required", [], MailErrorReason.AuthorizationRevoked },
        { 401, "invalid_client", [], MailErrorReason.ClientRegistrationInvalid },
        { 400, "unauthorized_client", [], MailErrorReason.ClientRegistrationInvalid },
        { 400, "access_denied", [], MailErrorReason.AccessBlocked },
        { 503, "temporarily_unavailable", [], MailErrorReason.ServerUnavailable },
        { 400, "temporarily_unavailable", [], MailErrorReason.ServerUnavailable },
        { 500, "server_error", [], MailErrorReason.ServerUnavailable },
        { 429, "slow_down", [], MailErrorReason.ServerUnavailable },
        { 400, "invalid_request", [], MailErrorReason.UnexpectedResponse },
        { 400, "unsupported_grant_type", [], MailErrorReason.UnexpectedResponse },

        // 條件式存取：裝置必須符合規範、加入網域、只允許核准的應用程式、原則封鎖、因風險封鎖註冊、安全性原則、一般失敗
        { 400, "invalid_grant", [53000], MailErrorReason.AccessBlocked },
        { 400, "invalid_grant", [53001], MailErrorReason.AccessBlocked },
        { 400, "invalid_grant", [53002], MailErrorReason.AccessBlocked },
        { 400, "invalid_grant", [53003], MailErrorReason.AccessBlocked },
        { 400, "invalid_grant", [53004], MailErrorReason.AccessBlocked },
        { 400, "invalid_grant", [530032], MailErrorReason.AccessBlocked },
        { 400, "invalid_grant", [50131], MailErrorReason.AccessBlocked },

        // 系統管理員的封鎖：使用者未被指派、帳號停用、帳號鎖定、需要系統管理員同意
        { 400, "invalid_grant", [50105], MailErrorReason.AccessBlocked },
        { 400, "invalid_grant", [50057], MailErrorReason.AccessBlocked },
        { 400, "invalid_grant", [50053], MailErrorReason.AccessBlocked },
        { 400, "invalid_grant", [90094], MailErrorReason.AccessBlocked },
        { 400, "invalid_grant", [90095], MailErrorReason.AccessBlocked },

        // 用戶端登錄：轉址位址不符、單一租用戶的應用程式用了 common、找不到應用程式、密鑰錯誤、沒有允許公開用戶端流程
        { 400, "invalid_request", [50011], MailErrorReason.ClientRegistrationInvalid },
        { 400, "invalid_request", [50194], MailErrorReason.ClientRegistrationInvalid },
        { 400, "unauthorized_client", [700016], MailErrorReason.ClientRegistrationInvalid },
        { 401, "invalid_client", [7000215], MailErrorReason.ClientRegistrationInvalid },
        { 401, "invalid_client", [7000218], MailErrorReason.ClientRegistrationInvalid },

        // 不在表中的代碼依 error 欄位：需要多重要素驗證、refresh token 因閒置過期、密碼變更後需要新的授權
        { 400, "interaction_required", [50076], MailErrorReason.AuthorizationRevoked },
        { 400, "invalid_grant", [70008], MailErrorReason.AuthorizationRevoked },
        { 400, "invalid_grant", [50173], MailErrorReason.AuthorizationRevoked },

        // 政策優先於其他代碼
        { 400, "invalid_grant", [50011, 53003], MailErrorReason.AccessBlocked },
    };

    [Theory]
    [MemberData(nameof(TokenErrors))]
    public async Task Token_endpoint_errors_are_classified_by_error_and_Microsoft_error_codes(int status, string error, long[] codes, MailErrorReason reason)
    {
        SecretId refreshToken = _harness.ProvisionRefreshToken(_harness.Microsoft);
        _harness.Microsoft.InjectResponse(
            (HttpStatusCode)status,
            FakeAuthorizationServer.MicrosoftError(error, codes, Guid.NewGuid(), Guid.NewGuid()));

        MailError classified = await _harness.FailureOfAsync(() => GetAsync(_harness.MicrosoftClient, refreshToken));

        Assert.Equal(reason, classified.Reason);
    }

    [Fact]
    public async Task Conditional_access_block_reports_and_logs_the_error_code_and_trace_identifiers()
    {
        SecretId refreshToken = _harness.ProvisionRefreshToken(_harness.Microsoft);
        var traceId = Guid.Parse("11111111-2222-3333-4444-555555555555");
        var correlationId = Guid.Parse("66666666-7777-8888-9999-aaaaaaaaaaaa");
        _harness.Microsoft.InjectResponse(HttpStatusCode.BadRequest, FakeAuthorizationServer.MicrosoftError("invalid_grant", [53003], traceId, correlationId));

        MailError error = await _harness.FailureOfAsync(() => GetAsync(_harness.MicrosoftClient, refreshToken));

        Assert.Equal(MailErrorReason.AccessBlocked, error.Reason);
        Assert.Equal(MailErrorCategory.Policy, error.Category);
        Assert.Equal(
            "http=400; error=invalid_grant; codes=AADSTS53003; trace_id=11111111-2222-3333-4444-555555555555; correlation_id=66666666-7777-8888-9999-aaaaaaaaaaaa",
            error.Diagnostic);
        Assert.Contains(_harness.Log.Entries, entry =>
            entry.Message.Contains("AADSTS53003", StringComparison.Ordinal)
            && entry.Message.Contains(traceId.ToString("D"), StringComparison.Ordinal)
            && entry.Message.Contains(correlationId.ToString("D"), StringComparison.Ordinal));
    }

    [Fact]
    public async Task Diagnostic_keeps_only_values_that_look_like_codes_and_identifiers()
    {
        SecretId refreshToken = _harness.ProvisionRefreshToken(_harness.Microsoft);
        _harness.Microsoft.InjectResponse(
            HttpStatusCode.BadRequest,
            """{"error":"invalid grant <b>from a portal</b>","error_codes":["53003"],"trace_id":"not a guid","correlation_id":"<script>"}""");

        MailError error = await _harness.FailureOfAsync(() => GetAsync(_harness.MicrosoftClient, refreshToken));

        Assert.Equal(MailErrorReason.UnexpectedResponse, error.Reason);
        Assert.Equal("http=400; error=unrecognised", error.Diagnostic);
    }

    [Theory]
    [InlineData(200, "<html><body>Sign in to the hotel network</body></html>", MailErrorReason.UnexpectedResponse)]
    [InlineData(400, "<html>Bad request</html>", MailErrorReason.UnexpectedResponse)]
    [InlineData(502, "<html>Bad gateway</html>", MailErrorReason.ServerUnavailable)]
    [InlineData(503, "", MailErrorReason.ServerUnavailable)]
    [InlineData(200, """{"token_type":"Bearer"}""", MailErrorReason.UnexpectedResponse)]
    [InlineData(200, """{"access_token":"value-of-a-mac-token","token_type":"mac"}""", MailErrorReason.UnexpectedResponse)]
    [InlineData(302, "", MailErrorReason.UnexpectedResponse)]
    public async Task Responses_that_cannot_be_understood_are_unexpected_unless_the_server_is_unavailable(int status, string body, MailErrorReason reason)
    {
        SecretId refreshToken = _harness.ProvisionRefreshToken(_harness.Google);
        _harness.Google.InjectResponse((HttpStatusCode)status, body, "text/html");

        MailError error = await _harness.FailureOfAsync(() => GetAsync(_harness.GoogleClient, refreshToken));

        Assert.Equal(reason, error.Reason);
    }

    [Theory]
    [InlineData(HttpRequestError.NameResolutionError, MailErrorReason.Unreachable)]
    [InlineData(HttpRequestError.ConnectionError, MailErrorReason.Unreachable)]
    [InlineData(HttpRequestError.SecureConnectionError, MailErrorReason.Unreachable)]
    [InlineData(HttpRequestError.ResponseEnded, MailErrorReason.ConnectionLost)]
    public async Task Network_failures_are_network_errors_that_are_retried(HttpRequestError failure, MailErrorReason reason)
    {
        SecretId refreshToken = _harness.ProvisionRefreshToken(_harness.Google);
        _harness.Google.Inject(_ => throw new HttpRequestException(failure, "Simulated network failure."));

        MailError error = await _harness.FailureOfAsync(() => GetAsync(_harness.GoogleClient, refreshToken));

        Assert.Equal(reason, error.Reason);
        Assert.Equal(MailErrorCategory.Network, error.Category);
    }

    [Fact]
    public async Task Token_request_times_out_after_thirty_seconds()
    {
        SecretId refreshToken = _harness.ProvisionRefreshToken(_harness.Google);
        _harness.Google.Inject(async cancellationToken =>
        {
            await Task.Delay(Timeout.Infinite, cancellationToken);
            return new HttpResponseMessage(HttpStatusCode.OK);
        });

        Task<OAuthAccessToken> request = _harness.Tokens.GetAccessTokenAsync(_harness.GoogleClient, refreshToken, Cancellation).AsTask();
        await _harness.Google.TokenRequestArrived.WaitAsync(OAuthHarness.Patience, Cancellation);
        _harness.Time.Advance(TimeSpan.FromSeconds(29));
        Assert.False(request.IsCompleted);
        _harness.Time.Advance(TimeSpan.FromSeconds(1));
        MailError error = await _harness.FailureOfAsync(() => request.WaitAsync(OAuthHarness.Patience, Cancellation));

        Assert.Equal(MailErrorReason.TimedOut, error.Reason);
        Assert.Equal(MailErrorCategory.Network, error.Category);
    }

    [Theory]
    [InlineData(false, MailErrorReason.SecretMissing)]
    [InlineData(true, MailErrorReason.SecretUndecryptable)]
    public async Task Unreadable_refresh_token_fails_without_a_request(bool undecryptable, MailErrorReason reason)
    {
        SecretId refreshToken = _harness.ProvisionRefreshToken(_harness.Google);
        if (undecryptable)
        {
            _harness.Secrets.MakeUndecryptable(refreshToken);
        }
        else
        {
            _harness.Secrets.Delete(refreshToken);
        }

        MailError error = await _harness.FailureOfAsync(() => GetAsync(_harness.GoogleClient, refreshToken));

        Assert.Equal(reason, error.Reason);
        Assert.Equal("refresh-token", error.Diagnostic);
        Assert.Empty(_harness.Google.TokenRequests);
    }

    [Fact]
    public async Task Revoking_a_Google_refresh_token_calls_the_revocation_endpoint_and_forgets_the_cache()
    {
        SecretId refreshToken = _harness.ProvisionRefreshToken(_harness.Google);
        await GetAsync(_harness.GoogleClient, refreshToken);

        OAuthRevocationResult result = await _harness.Authorizer.RevokeAsync(_harness.GoogleClient, refreshToken, Cancellation);

        Assert.Equal(OAuthRevocationOutcome.Revoked, result.Outcome);
        Assert.True(_harness.Google.RefreshTokenRevoked);
        MailError error = await _harness.FailureOfAsync(() => GetAsync(_harness.GoogleClient, refreshToken));
        Assert.Equal(MailErrorReason.AuthorizationRevoked, error.Reason);
    }

    [Fact]
    public async Task Microsoft_has_no_revocation_endpoint()
    {
        SecretId refreshToken = _harness.ProvisionRefreshToken(_harness.Microsoft);

        OAuthRevocationResult result = await _harness.Authorizer.RevokeAsync(_harness.MicrosoftClient, refreshToken, Cancellation);

        Assert.Equal(OAuthRevocationOutcome.NotSupported, result.Outcome);
        Assert.Equal(0, _harness.Microsoft.RevocationRequests);
    }

    [Fact]
    public async Task Failed_revocation_is_logged_and_reported_without_an_exception()
    {
        SecretId refreshToken = _harness.ProvisionRefreshToken(_harness.Google);
        _harness.Google.InjectResponse(HttpStatusCode.ServiceUnavailable, "<html>unavailable</html>", "text/html");

        OAuthRevocationResult unavailable = await _harness.Authorizer.RevokeAsync(_harness.GoogleClient, refreshToken, Cancellation);
        _harness.Secrets.Delete(refreshToken);
        OAuthRevocationResult missing = await _harness.Authorizer.RevokeAsync(_harness.GoogleClient, refreshToken, Cancellation);
        _harness.Observe(unavailable);
        _harness.Observe(missing);

        Assert.Equal(OAuthRevocationOutcome.Failed, unavailable.Outcome);
        Assert.Equal(MailErrorReason.ServerUnavailable, unavailable.Error!.Reason);
        Assert.Equal(MailErrorReason.SecretMissing, missing.Error!.Reason);
        Assert.Equal(1, _harness.Google.RevocationRequests);
        Assert.Equal(2, _harness.Log.Entries.Count(entry => entry.Level == LogLevel.Warning && entry.Message.Contains("Revoking", StringComparison.Ordinal)));
    }

    private async Task<OAuthAccessToken> GetAsync(OAuthClientRegistration client, SecretId refreshToken)
    {
        OAuthAccessToken token = await _harness.Tokens.GetAccessTokenAsync(client, refreshToken, Cancellation);
        _harness.Observe(token);
        return token;
    }
}
