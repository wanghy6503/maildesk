namespace MailDesk.Infrastructure.Sync;

/// <summary>伺服器拒絕憑證之後怎麼做。</summary>
public enum CredentialRetryAction
{
    /// <summary>立即重試（access token 被拒的第一次：憑證來源已丟棄快取，重新連線時會刷新）。</summary>
    RetryNow,

    /// <summary>等待 <see cref="CredentialRetryDecision.Delay"/> 之後重試。</summary>
    RetryLater,

    /// <summary>不再重試：帳號需要重新授權。</summary>
    GiveUp,
}

/// <summary>一次憑證被拒之後的決定。</summary>
/// <param name="Action">怎麼做。</param>
/// <param name="Delay"><see cref="CredentialRetryAction.RetryLater"/> 時等待的時間；其他為零。</param>
public readonly record struct CredentialRetryDecision(CredentialRetryAction Action, TimeSpan Delay);

/// <summary>
/// 驗證失敗的重試：同一段事件內（與這段事件的第一次失敗相隔不超過 10 分鐘）等 30 秒、再等 120 秒各重試一次，
/// 第三次失敗就停止；access token 被拒時先立即重試一次（刷新後的新權杖），之後同上。
/// 所以不會因為不斷重試而讓供應者鎖住帳號，也不會在一次失敗後就要使用者重新登入。不是執行緒安全的：每個帳號一個實例。
/// </summary>
public sealed class CredentialRetryPolicy
{
    /// <summary>一段事件的長度：與第一次失敗相隔超過這個時間的失敗開始新的一段事件。</summary>
    public static readonly TimeSpan EventWindow = TimeSpan.FromMinutes(10);

    /// <summary>密碼被拒之後依序等待的時間；用完之後的失敗就停止重試。</summary>
    public static readonly IReadOnlyList<TimeSpan> Waits = [TimeSpan.FromSeconds(30), TimeSpan.FromSeconds(120)];

    private DateTimeOffset? _eventStartedAt;
    private int _rejections;
    private bool _refreshedOnce;

    /// <summary>伺服器拒絕了憑證。</summary>
    /// <param name="now">現在時間。</param>
    /// <param name="accessToken">被拒的是 OAuth 的 access token；否則是密碼。</param>
    public CredentialRetryDecision Rejected(DateTimeOffset now, bool accessToken)
    {
        if (_eventStartedAt is not { } started || now - started > EventWindow)
        {
            _eventStartedAt = now;
            _rejections = 0;
            _refreshedOnce = false;
        }

        if (accessToken && !_refreshedOnce)
        {
            _refreshedOnce = true;
            return new CredentialRetryDecision(CredentialRetryAction.RetryNow, TimeSpan.Zero);
        }

        _rejections++;
        return _rejections <= Waits.Count
            ? new CredentialRetryDecision(CredentialRetryAction.RetryLater, Waits[_rejections - 1])
            : new CredentialRetryDecision(CredentialRetryAction.GiveUp, TimeSpan.Zero);
    }

    /// <summary>驗證成功，或使用者重新登入、修改設定、重試：結束目前的事件。</summary>
    public void Reset()
    {
        _eventStartedAt = null;
        _rejections = 0;
        _refreshedOnce = false;
    }
}
