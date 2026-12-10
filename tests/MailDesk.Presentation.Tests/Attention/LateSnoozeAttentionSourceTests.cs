using MailDesk.Core.Mailbox;
using MailDesk.Core.Snooze;
using MailDesk.Presentation.Attention;
using MailDesk.Presentation.Feedback;
using MailDesk.Presentation.Tests.Mailbox;
using MailDesk.Presentation.Tests.Shell;
using MailDesk.Presentation.Tests.Snooze;

namespace MailDesk.Presentation.Tests.Attention;

/// <summary>
/// 延遲喚回的稍後處理：每個還沒開啟的討論串一個可以略過的告知項目，主要的動作開啟討論串；開啟或再次稍後處理之後、
/// 或喚回超過一天之後在中心開啟時消失；略過之後，同一個討論串再一次延遲喚回時再出現。
/// </summary>
public sealed class LateSnoozeAttentionSourceTests : IDisposable
{
    private static readonly ThreadId Late = new(5);

    private readonly CultureScope _culture = CultureScope.Chinese();
    private readonly TestClock _clock = new();
    private readonly AttentionService _attention;
    private readonly FakeSnoozeService _snooze;
    private readonly List<ThreadId> _shown = [];
    private readonly List<Exception> _failures = [];

    public LateSnoozeAttentionSourceTests()
    {
        _attention = new AttentionService(new InMemorySettingsStore(), _clock);
        _snooze = new FakeSnoozeService(_clock);
    }

    public void Dispose() => _culture.Dispose();

    [Fact]
    public async Task A_late_wake_up_not_yet_opened_is_a_notice_that_can_be_dismissed_and_opens_the_conversation()
    {
        _snooze.States[Late] = _snooze.Woken(Late, SnoozeWakeReason.Late, _clock.Now.AddHours(-10));
        _snooze.States[new ThreadId(6)] = _snooze.Woken(new ThreadId(6), SnoozeWakeReason.Due, _clock.Now);
        _snooze.States[new ThreadId(7)] = _snooze.Snooze(new ThreadId(7), _clock.Now.AddDays(1));
        using LateSnoozeAttentionSource source = Source();

        source.Start();
        await source.CurrentLoad;

        AttentionItem item = Assert.Single(_attention.Items);
        Assert.Equal("snooze.late:5", item.Key);
        Assert.Equal(("稍後處理的郵件延遲喚回", "開啟郵件"), (item.Title, item.PrimaryAction.Label));
        Assert.Equal("原定 2026/12/24 上午5:30 喚回，那時電腦在睡眠或 MailDesk 沒有執行，2026/12/24 下午3:30 才喚回。", item.Description);
        Assert.Equal(_clock.Now, item.OccurredAt);
        Assert.Equal((AttentionSeverity.Warning, AttentionPriority.Normal), (item.Severity, item.Priority));
        Assert.True(item.CanDismiss);

        await item.PrimaryAction.Invoke();
        Assert.Equal([Late], _shown);
        Assert.Empty(_failures);
    }

    [Fact]
    public async Task Opening_the_conversation_or_snoozing_it_again_removes_the_notice()
    {
        _snooze.States[Late] = _snooze.Woken(Late, SnoozeWakeReason.Late, _clock.Now.AddHours(-10));
        _snooze.States[new ThreadId(8)] = _snooze.Woken(new ThreadId(8), SnoozeWakeReason.Late, _clock.Now.AddHours(-10));
        using LateSnoozeAttentionSource source = Source();
        source.Start();
        await source.CurrentLoad;
        Assert.Equal(2, _attention.Count);

        await _snooze.ClearWakeOrderAsync(Late, CancellationToken.None);
        await source.CurrentLoad;
        Assert.Equal(["snooze.late:8"], _attention.Items.Select(item => item.Key));

        await _snooze.SnoozeAsync([new ThreadId(8)], _clock.Now.AddDays(1), CancellationToken.None);
        await source.CurrentLoad;
        Assert.Empty(_attention.Items);
    }

    [Fact]
    public async Task The_notice_leaves_when_the_center_opens_a_day_after_the_late_wake_up()
    {
        _snooze.States[Late] = _snooze.Woken(Late, SnoozeWakeReason.Late, _clock.Now.AddHours(-10));
        using LateSnoozeAttentionSource source = Source();
        source.Start();
        await source.CurrentLoad;

        _clock.Advance(LateSnoozeAttentionSource.ShownFor - TimeSpan.FromMinutes(1));
        _attention.RequestRefresh();
        await source.CurrentLoad;
        Assert.Single(_attention.Items);

        _clock.Advance(TimeSpan.FromMinutes(1));
        _attention.RequestRefresh();
        await source.CurrentLoad;
        Assert.Empty(_attention.Items);
    }

    [Fact]
    public async Task A_dismissed_notice_comes_back_when_the_conversation_is_woken_late_again()
    {
        _snooze.States[Late] = _snooze.Woken(Late, SnoozeWakeReason.Late, _clock.Now.AddHours(-10));
        using LateSnoozeAttentionSource source = Source();
        source.Start();
        await source.CurrentLoad;

        Assert.True(_attention.Dismiss("snooze.late:5"));
        _snooze.Raise([Late]);
        await source.CurrentLoad;
        Assert.Empty(_attention.Items);

        _clock.Advance(TimeSpan.FromHours(2));
        _snooze.States[Late] = _snooze.Woken(Late, SnoozeWakeReason.Late, _clock.Now.AddHours(-1));
        _snooze.Raise([Late]);
        await source.CurrentLoad;
        Assert.Equal(_clock.Now, Assert.Single(_attention.Items).OccurredAt);
    }

    [Fact]
    public async Task Disposing_withdraws_the_notices_and_stops_following_changes()
    {
        _snooze.States[Late] = _snooze.Woken(Late, SnoozeWakeReason.Late, _clock.Now.AddHours(-10));
        LateSnoozeAttentionSource source = Source();
        source.Start();
        await source.CurrentLoad;
        Assert.Single(_attention.Items);

        source.Dispose();
        _snooze.Raise([Late]);
        _attention.RequestRefresh();

        Assert.Empty(_attention.Items);
    }

    private LateSnoozeAttentionSource Source() => new(
        _attention,
        _snooze,
        thread =>
        {
            _shown.Add(thread);
            return Task.CompletedTask;
        },
        _clock,
        new InlineSynchronizationContext(),
        _failures.Add);
}
