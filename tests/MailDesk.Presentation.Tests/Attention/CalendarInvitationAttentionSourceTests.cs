using MailDesk.Core.Calendar;
using MailDesk.Core.Mailbox;
using MailDesk.Presentation.Attention;
using MailDesk.Presentation.Feedback;
using MailDesk.Presentation.Tests.Feedback;
using MailDesk.Presentation.Tests.Mailbox;
using MailDesk.Presentation.Tests.Shell;

namespace MailDesk.Presentation.Tests.Attention;

/// <summary>
/// 代寄的邀請郵件沒有寄出時的需要處理：每封一個不能略過的項目，標題是主旨、說明是原因；處理時選擇再試一次或不寄了；
/// 邀請郵件改變時重新讀取，寄出或放棄之後項目消失。兩種語言都有每種原因的說明。
/// </summary>
public sealed class CalendarInvitationAttentionSourceTests : IDisposable
{
    private readonly CultureScope _culture = CultureScope.Chinese();
    private readonly AttentionService _attention = new(new InMemorySettingsStore(), new TestClock());
    private readonly FakeInvitations _invitations = new();
    private readonly RecordingConfirmationPresenter _confirmations = new();
    private readonly List<Exception> _failures = [];

    public void Dispose() => _culture.Dispose();

    [Fact]
    public async Task Each_unsent_invitation_is_an_item_explaining_why_and_disappears_when_resolved()
    {
        _invitations.Problems.Add(Problem(1, CalendarInvitationProblemReason.IdentityUnavailable, "邀請：產品週會"));
        _invitations.Problems.Add(Problem(2, CalendarInvitationProblemReason.Failed, " "));
        using CalendarInvitationAttentionSource source = Source();

        source.Start();
        await source.CurrentLoad;

        AttentionItem first = Assert.Single(_attention.Items, item => item.Key == "calendar.invitation:1");
        Assert.Equal(
            ("邀請：產品週會", "這封邀請郵件沒有寄出：沒有可以寄送的身分（身分已刪除或帳號已停用），補上之後可以再試一次。", "處理"),
            (first.Title, first.Description, first.PrimaryAction.Label));
        Assert.False(first.CanDismiss);
        AttentionItem second = Assert.Single(_attention.Items, item => item.Key == "calendar.invitation:2");
        Assert.Equal(("（沒有標題）", "這封邀請郵件沒有寄出：無法交給寄送。"), (second.Title, second.Description));

        _invitations.Problems.Clear();
        _invitations.RaiseChanged();
        await source.CurrentLoad;
        Assert.Empty(_attention.Items);
        Assert.Empty(_failures);
    }

    [Theory]
    [InlineData(ConfirmationChoice.Primary, "retry 1")]
    [InlineData(ConfirmationChoice.Secondary, "discard 1")]
    [InlineData(ConfirmationChoice.Cancel, "")]
    public async Task Resolving_asks_whether_to_try_again_or_not_send(ConfirmationChoice choice, string expected)
    {
        _invitations.Problems.Add(Problem(1, CalendarInvitationProblemReason.IdentityUnavailable, "已取消：產品週會"));
        using CalendarInvitationAttentionSource source = Source();
        source.Start();
        await source.CurrentLoad;

        Task resolving = Assert.Single(_attention.Items).PrimaryAction.Invoke();
        (ConfirmationDialog dialog, TaskCompletionSource<ConfirmationResult> result) = Assert.Single(_confirmations.Shown);
        Assert.Equal(("邀請郵件沒有寄出", "再試一次", "不寄了"), (dialog.Title, dialog.PrimaryText, dialog.SecondaryText));
        result.SetResult(new ConfirmationResult(choice, false));
        await resolving;

        Assert.Equal(expected, string.Join(",", _invitations.Calls));
    }

    [Fact]
    public void Every_reason_has_text_in_both_languages()
    {
        foreach (Func<CultureScope> culture in new Func<CultureScope>[] { CultureScope.Chinese, CultureScope.English })
        {
            using CultureScope scope = culture();
            foreach (CalendarInvitationProblemReason reason in Enum.GetValues<CalendarInvitationProblemReason>())
            {
                Assert.False(string.IsNullOrWhiteSpace(new System.Resources.ResourceManager(typeof(MailDesk.Presentation.Reading.InviteStrings)).GetString($"InvitationAttentionReason{reason}", System.Globalization.CultureInfo.CurrentUICulture)));
            }
        }
    }

    [Fact]
    public async Task Disposing_withdraws_the_items_and_stops_listening()
    {
        _invitations.Problems.Add(Problem(1, CalendarInvitationProblemReason.Failed, "邀請：產品週會"));
        CalendarInvitationAttentionSource source = Source();
        source.Start();
        await source.CurrentLoad;

        source.Dispose();

        Assert.Empty(_attention.Items);
        Assert.Equal(0, _invitations.Listeners);
    }

    private CalendarInvitationAttentionSource Source() =>
        new(_attention, _invitations, new ConfirmationService(_confirmations), new InlineSynchronizationContext(), _failures.Add);

    private static CalendarInvitationProblem Problem(long id, CalendarInvitationProblemReason reason, string subject) =>
        new(new CalendarInvitationId(id), new AccountId(1), CalendarInvitationKind.Request, subject, reason, new DateTimeOffset(2026, 12, 10, 8, 0, 0, TimeSpan.Zero));

    private sealed class FakeInvitations : ICalendarInvitations
    {
        private EventHandler? _changed;

        public event EventHandler? Changed
        {
            add
            {
                _changed += value;
                Listeners++;
            }

            remove
            {
                _changed -= value;
                Listeners--;
            }
        }

        public List<CalendarInvitationProblem> Problems { get; } = [];

        public List<string> Calls { get; } = [];

        public int Listeners { get; private set; }

        public void RaiseChanged() => _changed?.Invoke(this, EventArgs.Empty);

        public Task<IReadOnlyList<CalendarInvitationProblem>> GetProblemsAsync(CancellationToken cancellationToken = default) =>
            Task.FromResult<IReadOnlyList<CalendarInvitationProblem>>([.. Problems]);

        public Task RetryAsync(CalendarInvitationId invitation, CancellationToken cancellationToken = default)
        {
            Calls.Add($"retry {invitation.Value}");
            return Task.CompletedTask;
        }

        public Task DiscardAsync(CalendarInvitationId invitation, CancellationToken cancellationToken = default)
        {
            Calls.Add($"discard {invitation.Value}");
            return Task.CompletedTask;
        }
    }
}
