using System.Globalization;
using MailDesk.Core.Calendar;
using MailDesk.Presentation.Feedback;
using MailDesk.Presentation.Localization;
using MailDesk.Presentation.Reading;

namespace MailDesk.Presentation.Attention;

/// <summary>
/// MailDesk 代寄的邀請郵件（邀請、更新、取消、提議新時間、拒絕提議）沒有寄出時的需要處理：每封一個項目，說明郵件的主旨與原因
/// （沒有可以寄送的身分，或無法交給寄送），以對話框讓使用者再試一次（例如補上寄件身分之後）或不寄了。寄出或放棄之後項目消失。
/// </summary>
/// <remarks>
/// 啟動時讀取一次（問題可能發生在上一次執行），之後每當需要處理的邀請郵件改變再讀一次。
/// 只能在介面執行緒上使用；改變的通知會轉到建立時的同步內容。
/// </remarks>
public sealed class CalendarInvitationAttentionSource : IDisposable
{
    /// <summary>登記項目的來源名稱。</summary>
    public const string Source = "calendarInvitations";

    /// <summary>項目的種類；實體是邀請郵件的識別碼。</summary>
    public const string Kind = "calendar.invitation";

    private readonly StringTable _text = InviteStrings.Table;
    private readonly AttentionService _attention;
    private readonly ICalendarInvitations _invitations;
    private readonly ConfirmationService _confirmations;
    private readonly SynchronizationContext _ui;
    private readonly Action<Exception> _onFailure;
    private int _generation;
    private bool _started;
    private bool _disposed;

    /// <param name="attention">登記項目的地方。</param>
    /// <param name="invitations">代寄的邀請郵件：需要處理的項目、再試一次與放棄。</param>
    /// <param name="confirmations">選擇處理方式的對話框。</param>
    /// <param name="ui">介面執行緒的同步內容。</param>
    /// <param name="onFailure">讀取失敗時呼叫（已在介面執行緒上）；項目維持原狀。</param>
    public CalendarInvitationAttentionSource(
        AttentionService attention,
        ICalendarInvitations invitations,
        ConfirmationService confirmations,
        SynchronizationContext ui,
        Action<Exception> onFailure)
    {
        ArgumentNullException.ThrowIfNull(attention);
        ArgumentNullException.ThrowIfNull(invitations);
        ArgumentNullException.ThrowIfNull(confirmations);
        ArgumentNullException.ThrowIfNull(ui);
        ArgumentNullException.ThrowIfNull(onFailure);
        _attention = attention;
        _invitations = invitations;
        _confirmations = confirmations;
        _ui = ui;
        _onFailure = onFailure;
    }

    /// <summary>最近一次讀取；供呼叫端等待，這個工作本身不會失敗。</summary>
    public Task CurrentLoad { get; private set; } = Task.CompletedTask;

    /// <summary>開始追蹤改變並讀取一次。只呼叫一次。</summary>
    public void Start()
    {
        if (_started || _disposed)
        {
            return;
        }

        _started = true;
        _invitations.Changed += OnChanged;
        Load();
    }

    public void Dispose()
    {
        if (_disposed)
        {
            return;
        }

        _disposed = true;
        _invitations.Changed -= OnChanged;
        _attention.Withdraw(Source);
    }

    private void OnChanged(object? sender, EventArgs e) => _ui.Post(_ => Load(), null);

    private void Load()
    {
        if (!_disposed)
        {
            CurrentLoad = LoadAsync(++_generation);
        }
    }

    private async Task LoadAsync(int generation)
    {
        try
        {
            IReadOnlyList<CalendarInvitationProblem> problems = await _invitations.GetProblemsAsync(CancellationToken.None);
            if (generation == _generation && !_disposed)
            {
                _attention.Replace(Source, [.. problems.Select(Item)]);
            }
        }
#pragma warning disable CA1031 // 讀取失敗時項目維持原狀；交給呼叫端記錄
        catch (Exception exception)
#pragma warning restore CA1031
        {
            _onFailure(exception);
        }
    }

    private AttentionItem Item(CalendarInvitationProblem problem) => new(
        Kind,
        problem.Invitation.Value.ToString(CultureInfo.InvariantCulture),
        problem.Subject.Trim().Length > 0 ? problem.Subject.Trim() : _text["NoTitle"],
        Description(problem),
        problem.OccurredAt,
        AttentionSeverity.Error,
        AttentionPriority.Normal,
        new AttentionAction(_text["InvitationAttentionAction"], () => ResolveAsync(problem)));

    private string Description(CalendarInvitationProblem problem) =>
        _text.Format("InvitationAttentionDescription", _text[$"InvitationAttentionReason{problem.Reason}"]);

    /// <summary>再試一次或不寄了；取消時項目保留。</summary>
    private async Task ResolveAsync(CalendarInvitationProblem problem)
    {
        var request = new ConfirmationRequest(_text["InvitationAttentionTitle"], Description(problem), _text["InvitationAttentionRetry"])
        {
            SecondaryText = _text["InvitationAttentionDiscard"],
        };
        ConfirmationResult result = await _confirmations.ConfirmAsync(request);
        if (result.Choice == ConfirmationChoice.Primary)
        {
            await _invitations.RetryAsync(problem.Invitation, CancellationToken.None);
        }
        else if (result.Choice == ConfirmationChoice.Secondary)
        {
            await _invitations.DiscardAsync(problem.Invitation, CancellationToken.None);
        }
    }
}
