using System.Globalization;
using MailDesk.Core.Calendar;
using MailDesk.Core.Invites;
using MailDesk.Presentation.Feedback;
using MailDesk.Presentation.Localization;
using MailDesk.Presentation.Reading;

namespace MailDesk.Presentation.Attention;

/// <summary>
/// 行事曆的寫入（加入行事曆、寫回回覆狀態）被放棄或暫停而需要使用者處理的項目：每筆一個不能略過的項目，主要的動作以對話框
/// 讓使用者處理：連續衝突與伺服器拒絕可以再試一次或放棄；副本已在伺服器刪除時以原本的邀請郵件重新加入行事曆或放棄；
/// 其他原因（行事曆已刪除或不可寫入、不再是與會者、副本已是另一個事件、內容無法安全地修改）再試也不會成功，只能放棄。
/// 寫入完成或被放棄之後項目消失。
/// </summary>
/// <remarks>
/// 啟動時讀取一次（問題可能發生在上一次執行），之後每當待送出或需要處理的寫入改變再讀一次。
/// 只能在介面執行緒上使用；寫入的通知會轉到建立時的同步內容。
/// </remarks>
public sealed class CalendarWriteAttentionSource : IDisposable
{
    /// <summary>登記項目的來源名稱。</summary>
    public const string Source = "calendarWrites";

    /// <summary>項目的種類；實體是寫入意圖的識別碼。</summary>
    public const string Kind = "calendar.write";

    private readonly StringTable _text = InviteStrings.Table;
    private readonly AttentionService _attention;
    private readonly ICalendarWrites _writes;
    private readonly IMessageInvites? _invites;
    private readonly ConfirmationService _confirmations;
    private readonly SynchronizationContext _ui;
    private readonly Action<Exception> _onFailure;
    private int _generation;
    private bool _started;
    private bool _disposed;

    /// <param name="attention">登記項目的地方。</param>
    /// <param name="writes">行事曆的寫入：需要處理的項目、再試一次與放棄。</param>
    /// <param name="invites">邀請郵件：副本已刪除時以它重新加入行事曆；沒有時只能放棄。</param>
    /// <param name="confirmations">選擇處理方式的對話框。</param>
    /// <param name="ui">介面執行緒的同步內容。</param>
    /// <param name="onFailure">讀取失敗時呼叫（已在介面執行緒上）；項目維持原狀。</param>
    public CalendarWriteAttentionSource(
        AttentionService attention,
        ICalendarWrites writes,
        IMessageInvites? invites,
        ConfirmationService confirmations,
        SynchronizationContext ui,
        Action<Exception> onFailure)
    {
        ArgumentNullException.ThrowIfNull(attention);
        ArgumentNullException.ThrowIfNull(writes);
        ArgumentNullException.ThrowIfNull(confirmations);
        ArgumentNullException.ThrowIfNull(ui);
        ArgumentNullException.ThrowIfNull(onFailure);
        _attention = attention;
        _writes = writes;
        _invites = invites;
        _confirmations = confirmations;
        _ui = ui;
        _onFailure = onFailure;
    }

    /// <summary>最近一次讀取；供呼叫端等待，這個工作本身不會失敗。</summary>
    public Task CurrentLoad { get; private set; } = Task.CompletedTask;

    /// <summary>開始追蹤寫入的改變並讀取一次。只呼叫一次。</summary>
    public void Start()
    {
        if (_started || _disposed)
        {
            return;
        }

        _started = true;
        _writes.Changed += OnChanged;
        Load();
    }

    public void Dispose()
    {
        if (_disposed)
        {
            return;
        }

        _disposed = true;
        _writes.Changed -= OnChanged;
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
            IReadOnlyList<CalendarWriteProblem> problems = await _writes.GetProblemsAsync(CancellationToken.None);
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

    private AttentionItem Item(CalendarWriteProblem problem) => new(
        Kind,
        problem.Change.Value.ToString(CultureInfo.InvariantCulture),
        problem.Summary.Trim().Length > 0 ? problem.Summary.Trim() : _text["NoTitle"],
        Description(problem),
        problem.OccurredAt,
        AttentionSeverity.Error,
        AttentionPriority.Normal,
        new AttentionAction(_text["AttentionAction"], () => ResolveAsync(problem)));

    private string Description(CalendarWriteProblem problem) => _text.Format(
        problem.Kind == CalendarWriteKind.AddToCalendar ? "AttentionAddFailed" : "AttentionAnswerFailed",
        _text[$"AttentionReason{problem.Reason}"]);

    /// <summary>
    /// 讓使用者選擇處理方式（見類別的說明）。重新加入成功排入之後放棄原本的寫入；重新加入沒有排入時原本的項目保留。
    /// </summary>
    private async Task ResolveAsync(CalendarWriteProblem problem)
    {
        bool addAgain = problem.Reason == CalendarWriteProblemReason.CopyDeleted && problem.SourceMessage is not null && _invites is not null;
        bool retry = problem.Reason is CalendarWriteProblemReason.RepeatedConflicts or CalendarWriteProblemReason.Rejected;
        string primary = addAgain ? "AttentionAddAgain" : retry ? "AttentionRetry" : "AttentionDiscard";
        var request = new ConfirmationRequest(_text["AttentionDialogTitle"], Description(problem), _text[primary])
        {
            SecondaryText = primary == "AttentionDiscard" ? null : _text["AttentionDiscard"],
        };
        ConfirmationResult result = await _confirmations.ConfirmAsync(request);
        if (result.Choice == ConfirmationChoice.Secondary || (result.Choice == ConfirmationChoice.Primary && primary == "AttentionDiscard"))
        {
            await _writes.DiscardAsync(problem.Change, CancellationToken.None);
        }
        else if (result.Choice == ConfirmationChoice.Primary && addAgain)
        {
            CalendarWriteResult? added = await _invites!.AddToCalendarAsync(problem.SourceMessage!.Value, CancellationToken.None);
            if (added?.Outcome is CalendarWriteOutcome.Queued or CalendarWriteOutcome.AlreadyInCalendar)
            {
                await _writes.DiscardAsync(problem.Change, CancellationToken.None);
            }
        }
        else if (result.Choice == ConfirmationChoice.Primary)
        {
            await _writes.RetryAsync(problem.Change, CancellationToken.None);
        }
    }
}
