using MailDesk.Infrastructure.Sync;

namespace MailDesk.Infrastructure.Tests.Sync;

/// <summary>驗證失敗的重試序列：密碼被拒、access token 被拒與事件的時間窗。</summary>
public sealed class CredentialRetryPolicyTests
{
    private static readonly DateTimeOffset Start = new(2026, 12, 1, 8, 0, 0, TimeSpan.Zero);

    [Fact]
    public void A_rejected_password_is_retried_after_thirty_and_then_one_hundred_twenty_seconds_and_the_third_rejection_gives_up()
    {
        var policy = new CredentialRetryPolicy();

        Assert.Equal(new CredentialRetryDecision(CredentialRetryAction.RetryLater, TimeSpan.FromSeconds(30)), policy.Rejected(Start, accessToken: false));
        Assert.Equal(new CredentialRetryDecision(CredentialRetryAction.RetryLater, TimeSpan.FromSeconds(120)), policy.Rejected(Start.AddSeconds(30), accessToken: false));
        Assert.Equal(CredentialRetryAction.GiveUp, policy.Rejected(Start.AddSeconds(150), accessToken: false).Action);
    }

    [Fact]
    public void A_rejected_access_token_is_retried_at_once_with_a_refreshed_token_before_the_password_sequence()
    {
        var policy = new CredentialRetryPolicy();

        Assert.Equal(new CredentialRetryDecision(CredentialRetryAction.RetryNow, TimeSpan.Zero), policy.Rejected(Start, accessToken: true));
        Assert.Equal(TimeSpan.FromSeconds(30), policy.Rejected(Start.AddSeconds(1), accessToken: true).Delay);
        Assert.Equal(TimeSpan.FromSeconds(120), policy.Rejected(Start.AddSeconds(31), accessToken: true).Delay);
        Assert.Equal(CredentialRetryAction.GiveUp, policy.Rejected(Start.AddSeconds(151), accessToken: true).Action);
    }

    [Fact]
    public void A_rejection_more_than_ten_minutes_after_the_first_one_starts_a_new_event()
    {
        CredentialRetryPolicy withinWindow = TwoRejections();
        CredentialRetryPolicy afterWindow = TwoRejections();

        // 與這段事件的第一次失敗相隔正好 10 分鐘仍屬同一段事件
        Assert.Equal(CredentialRetryAction.GiveUp, withinWindow.Rejected(Start.AddMinutes(10), accessToken: false).Action);
        Assert.Equal(TimeSpan.FromSeconds(30), afterWindow.Rejected(Start.AddMinutes(10).AddSeconds(1), accessToken: false).Delay);
    }

    [Fact]
    public void A_reset_after_a_successful_sign_in_ends_the_event()
    {
        var policy = new CredentialRetryPolicy();
        policy.Rejected(Start, accessToken: true);
        policy.Rejected(Start, accessToken: true);
        policy.Reset();

        Assert.Equal(CredentialRetryAction.RetryNow, policy.Rejected(Start.AddMinutes(1), accessToken: true).Action);
    }

    /// <summary>密碼被拒兩次之後的狀態：下一次失敗就停止重試，除非已經是新的一段事件。</summary>
    private static CredentialRetryPolicy TwoRejections()
    {
        var policy = new CredentialRetryPolicy();
        policy.Rejected(Start, accessToken: false);
        policy.Rejected(Start.AddSeconds(30), accessToken: false);
        return policy;
    }
}
