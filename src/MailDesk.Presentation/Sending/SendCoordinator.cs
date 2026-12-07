using System.Globalization;
using MailDesk.Core.Compose;
using MailDesk.Core.Sending;
using MailDesk.Core.Sending.Freezing;
using MailDesk.Core.Settings;
using MailDesk.Presentation.Compose;
using MailDesk.Presentation.Compose.Editor;
using MailDesk.Presentation.Feedback;
using MailDesk.Presentation.Localization;

namespace MailDesk.Presentation.Sending;

/// <summary>寄送的協調需要的服務。</summary>
/// <param name="Freezer">送出前檢查的事實、等待附件與凍結。</param>
/// <param name="Commands">寄送的命令（立即寄送、返回草稿）。</param>
/// <param name="Reader">寄送的讀取：倒數的通知與寄送的結果都依它。</param>
/// <param name="Settings">送出前倒數的設定。</param>
/// <param name="Toasts">倒數通知與寄送結果的短暫通知。</param>
/// <param name="Time">延後寄送的時間與本地時區。</param>
/// <param name="Ui">介面執行緒的同步內容；寄送的變動通知轉到這裡。</param>
/// <param name="Launcher">取消倒數之後重新開啟草稿的入口；第一次需要時才取得（開啟入口本身依賴寄送的處理）。</param>
public sealed record SendingServices(
    ISendFreezer Freezer,
    ISubmissionCommands Commands,
    ISubmissionReader Reader,
    ISettingsStore Settings,
    ToastService Toasts,
    TimeProvider Time,
    SynchronizationContext Ui,
    Func<IComposeLauncher> Launcher)
{
    /// <summary>寄送需要處理或結果待確認時登記需要處理的項目；沒有時不登記。</summary>
    public AttentionService? Attention { get; init; }

    /// <summary>延後寄送的選擇器；沒有時延後寄送什麼都不做。</summary>
    public ISendLaterPresenter? SendLater { get; init; }

    /// <summary>背景工作的非預期失敗（記錄用）；預設忽略。</summary>
    public Action<Exception>? ReportFailure { get; init; }
}

/// <summary>
/// 按下寄送之後到寄送進入狀態機的整段（撰寫檢視的 <see cref="IComposeSendHandler"/>）：送出前檢查與它的對話框、
/// 延後寄送的選擇器、等待附件（撰寫檢視唯讀）、凍結；凍結之後的送出前倒數通知（立即寄送、取消），
/// 以及這次執行中送出的寄送在成功、需要處理或結果待確認時的回報。
/// </summary>
/// <remarks>
/// <para>
/// 介面不推測寄送的狀態：倒數通知在寄送離開排程中時才關閉（依讀取到的狀態，不依倒數的計時），取消就是返回草稿，
/// 以命令的結果為準——成功才說「已取消」並重新開啟草稿，不允許時說「已經開始寄送，無法取消」。
/// </para>
/// <para>只能在介面執行緒上使用。</para>
/// </remarks>
public sealed class SendCoordinator : IComposeSendHandler, IDisposable
{
    /// <summary>登記需要處理的項目的來源名稱。</summary>
    public const string AttentionSource = "sending";

    private static readonly string[] OwnNoticeKeys =
    [
        "Notice.AddingAttachments",
        "Notice.AttachmentsTimedOut",
        "Freeze.Failed",
        .. Enum.GetValues<SendFreezeStatus>().Where(status => status != SendFreezeStatus.Frozen).Select(status => "Freeze." + status),
    ];

    private readonly SendingServices _services;
    private readonly StringTable _text = SendingStrings.Table;
    private readonly HashSet<DraftId> _sending = [];
    private readonly Dictionary<SubmissionId, Tracked> _tracked = [];
    private bool _refreshing;
    private bool _refreshAgain;

    public SendCoordinator(SendingServices services)
    {
        ArgumentNullException.ThrowIfNull(services);
        _services = services;
        _services.Reader.Changed += OnSubmissionsChanged;
    }

    /// <summary>這次執行中送出、還在追蹤結果的寄送數（測試用）。</summary>
    public int TrackedCount => _tracked.Count;

    /// <summary>寄送的需要處理項目的種類；待寄匣以同一個種類提供完整的項目。</summary>
    public const string AttentionKind = "submission";

    /// <summary>需要處理的項目的實體識別：寄送的識別碼。</summary>
    public static string AttentionEntity(SubmissionId submission) => submission.Value.ToString(CultureInfo.InvariantCulture);

    /// <summary>需要處理的項目的鍵。</summary>
    public static string AttentionItem(SubmissionId submission) => Attention.AttentionItem.KeyOf(AttentionKind, AttentionEntity(submission));

    /// <inheritdoc/>
    public async Task<bool> SendAsync(ComposeViewModel compose, ComposeSendAction action, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(compose);

        // 檢查與對話框進行中再按一次寄送：不重複寄送
        if (!_sending.Add(compose.Draft))
        {
            return false;
        }

        bool locked = false;
        try
        {
            if (compose.Notice is { } notice && IsOwnNotice(notice))
            {
                compose.ShowNotice(null);
            }

            SendPreparation? preparation = await PrepareAsync(compose, cancellationToken).ConfigureAwait(true);
            if (preparation is null)
            {
                compose.ShowNotice(_text["Freeze.DraftNotEditable"]);
                return false;
            }

            if (!await ReviewAsync(compose, preparation, alreadyConfirmed: null).ConfigureAwait(true))
            {
                return false;
            }

            DateTimeOffset? sendAt = null;
            if (action == ComposeSendAction.SendLater && (sendAt = await PickSendTimeAsync(compose).ConfigureAwait(true)) is null)
            {
                return false;
            }

            compose.SetLocked(true);
            locked = true;
            if (preparation.HasPendingAttachments)
            {
                preparation = await WaitForAttachmentsAsync(compose, preparation, cancellationToken).ConfigureAwait(true);
                if (preparation is null)
                {
                    return false;
                }
            }

            int countdown = sendAt is null ? SendingPreferences.Read(_services.Settings).EffectiveUndoSeconds : 0;
            SendFreezeResult result;
            try
            {
                result = await _services.Freezer.FreezeAsync(
                    new SendFreezeRequest(compose.Draft, preparation.Revision)
                    {
                        Action = action == ComposeSendAction.SendAndArchive ? SendAction.SendAndArchive : SendAction.Send,
                        Countdown = TimeSpan.FromSeconds(countdown),
                        SendAt = sendAt,
                        Reminder = compose.Reminder.Request,
                    },
                    cancellationToken).ConfigureAwait(true);
            }
            catch (Exception exception) when (exception is not OperationCanceledException)
            {
                _services.ReportFailure?.Invoke(exception);
                compose.ShowNotice(_text["Freeze.Failed"]);
                return false;
            }

            if (result.Submission is not { } submission)
            {
                compose.ShowNotice(_text["Freeze." + result.Status]);
                return false;
            }

            // 凍結之後草稿不能再修改：撰寫檢視保持唯讀直到關閉
            locked = false;
            Start(submission, compose.Draft, preparation.Addresses, countdown, sendAt);
            return true;
        }
        finally
        {
            if (locked)
            {
                compose.SetLocked(false);
            }

            _sending.Remove(compose.Draft);
        }
    }

    public void Dispose() => _services.Reader.Changed -= OnSubmissionsChanged;

    /// <summary>行內訊息是寄送上一次留下的說明（再寄送時清除）；撰寫檢視自己的訊息（例如保存失敗）不是。</summary>
    private bool IsOwnNotice(string notice) =>
        OwnNoticeKeys.Any(key => _text[key] == notice);

    private static string FieldOf(DraftAddresses addresses, string address) =>
        addresses.Cc.Any(candidate => string.Equals(candidate.Address, address, StringComparison.OrdinalIgnoreCase)) ? "cc"
        : addresses.Bcc.Any(candidate => string.Equals(candidate.Address, address, StringComparison.OrdinalIgnoreCase)) ? "bcc"
        : "to";

    /// <summary>以編輯器提供的使用者文字與空白範本變數做送出前檢查；編輯器不可用時這兩項不檢查。</summary>
    private async Task<SendPreparation?> PrepareAsync(ComposeViewModel compose, CancellationToken cancellationToken)
    {
        string userText = string.Empty;
        int unfilled = 0;
        if (compose.Editor is { IsReady: true } editor
            && await editor.RequestContentAsync(cancellationToken).ConfigureAwait(true) is { Status: ComposeEditorStatus.Applied, Content: { } content })
        {
            userText = content.UserText;
            unfilled = content.UnfilledVariables;
        }

        return await _services.Freezer.PrepareAsync(compose.Draft, userText, unfilled, cancellationToken).ConfigureAwait(true);
    }

    /// <summary>
    /// 阻擋時顯示第一個錯誤並把焦點帶回有問題的欄位，傳回否；有警告時列出全部讓使用者選擇（預設取消）。
    /// <paramref name="alreadyConfirmed"/> 中的警告已經確認過，不再詢問。
    /// </summary>
    private async Task<bool> ReviewAsync(ComposeViewModel compose, SendPreparation preparation, IReadOnlyList<SendWarning>? alreadyConfirmed)
    {
        if (preparation.Check.Blockers is [{ } blocker, ..])
        {
            await ShowBlockerAsync(compose, blocker, preparation.Addresses).ConfigureAwait(true);
            return false;
        }

        List<SendWarning> warnings = [.. preparation.Check.Warnings.Where(warning => alreadyConfirmed?.Contains(warning) != true)];
        if (warnings.Count == 0)
        {
            return true;
        }

        string message = string.Join(Environment.NewLine, warnings.Select(WarningText));
        if (compose.Confirmations is not { } confirmations)
        {
            // 沒有可以詢問的對話框時不擅自寄出
            compose.ShowNotice(message);
            return false;
        }

        ConfirmationResult result = await confirmations.ConfirmAsync(new ConfirmationRequest(_text["Warning.Title"], message, _text["Warning.Send"])
        {
            // 預設按鈕是取消
            IsDestructive = true,
        }).ConfigureAwait(true);
        return result.Choice == ConfirmationChoice.Primary;
    }

    private async Task ShowBlockerAsync(ComposeViewModel compose, SendBlocker blocker, DraftAddresses addresses)
    {
        string message = blocker.Kind switch
        {
            SendBlockerKind.InvalidAddress or SendBlockerKind.NonAsciiAddress => _text.Format("Blocker." + blocker.Kind, blocker.Address),
            SendBlockerKind.FailedAttachment => _text.Format("Blocker.FailedAttachment", blocker.Attachment?.FileName),
            SendBlockerKind.AttachmentsTooLarge => _text.Format("Blocker.AttachmentsTooLarge", SendCheck.MaxTotalAttachmentBytes / 1_000_000),
            _ => _text["Blocker." + blocker.Kind],
        };
        if (compose.Confirmations is { } confirmations)
        {
            await confirmations.ConfirmAsync(new ConfirmationRequest(_text["Blocker.Title"], message, _text["Blocker.Edit"])).ConfigureAwait(true);
        }
        else
        {
            compose.ShowNotice(message);
        }

        switch (blocker.Kind)
        {
            case SendBlockerKind.NoIdentity or SendBlockerKind.IdentityUnavailable:
                compose.RequestFocus(ComposeFocusTarget.Identity);
                break;
            case SendBlockerKind.FailedAttachment or SendBlockerKind.AttachmentsTooLarge:
                compose.RequestFocus(ComposeFocusTarget.Attachments);
                break;
            case SendBlockerKind.InvalidAddress or SendBlockerKind.NonAsciiAddress when blocker.Address is { } address:
                FocusRecipientField(compose, FieldOf(addresses, address));
                break;
            default:
                compose.FocusTo();
                break;
        }
    }

    private static void FocusRecipientField(ComposeViewModel compose, string field)
    {
        switch (field)
        {
            case "cc":
                compose.Recipients.ShowCc();
                break;
            case "bcc":
                compose.Recipients.ShowBcc();
                break;
            default:
                compose.FocusTo();
                break;
        }
    }

    private string WarningText(SendWarning warning) => warning.Kind == SendWarningKind.UnfilledVariables
        ? _text.Format("Warning.UnfilledVariables", warning.Count)
        : _text["Warning." + warning.Kind];

    private async Task<DateTimeOffset?> PickSendTimeAsync(ComposeViewModel compose)
    {
        if (_services.SendLater is not { } presenter)
        {
            return null;
        }

        var picker = new SendLaterPickerViewModel(_services.Time);
        presenter.Show(compose, picker);
        return await picker.Result.ConfigureAwait(true);
    }

    /// <summary>
    /// 撰寫檢視已是唯讀：顯示「正在加入附件」並等待，最多 20 秒。就緒時保存並重新檢查（失敗的附件此時才成為阻擋，
    /// 已經確認過的警告不再詢問）；逾時、保存失敗或檢查沒有通過時傳回 <see langword="null"/>。
    /// </summary>
    private async Task<SendPreparation?> WaitForAttachmentsAsync(ComposeViewModel compose, SendPreparation preparation, CancellationToken cancellationToken)
    {
        compose.ShowNotice(_text["Notice.AddingAttachments"]);
        if (!await _services.Freezer.WaitForAttachmentsAsync(compose.Draft, cancellationToken).ConfigureAwait(true))
        {
            compose.ShowNotice(_text["Notice.AttachmentsTimedOut"]);
            return null;
        }

        compose.ShowNotice(null);
        if (!await compose.SaveNowAsync().ConfigureAwait(true))
        {
            return null;
        }

        SendPreparation? again = await PrepareAsync(compose, cancellationToken).ConfigureAwait(true);
        if (again is null)
        {
            compose.ShowNotice(_text["Freeze.DraftNotEditable"]);
            return null;
        }

        if (again.HasPendingAttachments)
        {
            compose.ShowNotice(_text["Notice.AttachmentsTimedOut"]);
            return null;
        }

        return await ReviewAsync(compose, again, preparation.Check.Warnings).ConfigureAwait(true) ? again : null;
    }

    /// <summary>凍結之後：開始追蹤寄送的結果，依倒數、延後寄送或直接待送出顯示通知。</summary>
    private void Start(SubmissionId submission, DraftId draft, DraftAddresses addresses, int countdown, DateTimeOffset? sendAt)
    {
        var tracked = new Tracked(submission, draft, sendAt is null && countdown == 0 ? SubmissionState.Queued : SubmissionState.Scheduled);
        _tracked[submission] = tracked;
        if (sendAt is { } at)
        {
            string time = TimeZoneInfo.ConvertTime(at, _services.Time.LocalTimeZone).ToString("g", CultureInfo.CurrentCulture);
            _services.Toasts.Show(new Toast(_text.Format("Toast.Scheduled", time)));
        }
        else if (countdown > 0)
        {
            string summary = SendingText.RecipientSummary(addresses.All);
            Countdown notice = _services.Toasts.StartCountdown(summary, countdown, new CountdownOptions
            {
                RunNowLabel = _text["Countdown.SendNow"],
                CancelLabel = _text["Countdown.Cancel"],
                RemainingFormat = _text["Countdown.Remaining"],
                Announcement = _text.Format("Countdown.Announcement", summary, countdown),
                ClosesWhenElapsed = false,
            });
            tracked.Countdown = notice;
            Observe(HandleCountdownAsync(tracked, notice));
        }
        else
        {
            _services.Toasts.Show(new Toast(_text["Toast.Queued"]));
        }

        // 寄送可能在追蹤開始之前就已經改變（例如倒數很短而排程已經到期）
        QueueRefresh();
    }

    private async Task HandleCountdownAsync(Tracked tracked, Countdown countdown)
    {
        switch (await countdown.Completion.ConfigureAwait(true))
        {
            case CountdownOutcome.Cancelled:
                await ReturnToDraftAsync(tracked).ConfigureAwait(true);
                break;
            case CountdownOutcome.RunNow:
                // 結果（待送出或已經開始寄送）都由讀取到的狀態呈現
                await _services.Commands.SendNowAsync(tracked.Id, CancellationToken.None).ConfigureAwait(true);
                break;
        }
    }

    /// <summary>取消就是返回草稿：只有服務的轉換成功才說已取消並重新開啟草稿。</summary>
    private async Task ReturnToDraftAsync(Tracked tracked)
    {
        SubmissionCommandResult result = await _services.Commands.ReturnToDraftAsync(tracked.Id, CancellationToken.None).ConfigureAwait(true);
        switch (result.Status)
        {
            case SubmissionCommandStatus.Completed:
                Untrack(tracked);
                await _services.Launcher().OpenDraftAsync(result.Draft ?? tracked.Draft).ConfigureAwait(true);
                _services.Toasts.Show(new Toast(_text["Toast.Cancelled"]));
                break;
            case SubmissionCommandStatus.NotAllowed:
                _services.Toasts.Show(new Toast(_text["Toast.CannotCancel"]));
                break;
            default:
                // 寄送已經在別處返回草稿或被捨棄
                Untrack(tracked);
                break;
        }
    }

    private void OnSubmissionsChanged(object? sender, EventArgs e) => _services.Ui.Post(_ => QueueRefresh(), null);

    private void QueueRefresh()
    {
        if (_tracked.Count == 0)
        {
            return;
        }

        if (_refreshing)
        {
            _refreshAgain = true;
            return;
        }

        Observe(RefreshAsync());
    }

    private async Task RefreshAsync()
    {
        _refreshing = true;
        try
        {
            do
            {
                _refreshAgain = false;
                foreach (Tracked tracked in _tracked.Values.ToList())
                {
                    OutboxEntry? entry = await _services.Reader.GetAsync(tracked.Id, CancellationToken.None).ConfigureAwait(true);
                    if (_tracked.ContainsKey(tracked.Id))
                    {
                        Apply(tracked, entry);
                    }
                }
            }
            while (_refreshAgain);
        }
        finally
        {
            _refreshing = false;
        }
    }

    /// <summary>依讀取到的狀態更新通知：離開排程中時關閉倒數；成功、需要處理與結果待確認各回報一次。</summary>
    private void Apply(Tracked tracked, OutboxEntry? entry)
    {
        SubmissionState? state = entry?.State;
        if (state != SubmissionState.Scheduled)
        {
            tracked.Countdown?.Close();
            tracked.Countdown = null;
        }

        if (state == tracked.State)
        {
            return;
        }

        tracked.State = state;
        switch (state)
        {
            case null:
                Untrack(tracked);
                break;
            case SubmissionState.Accepted:
                Untrack(tracked);
                _services.Toasts.Show(new Toast(_text["Toast.Sent"]));
                break;
            case SubmissionState.NeedsAttention:
                _services.Attention?.Add(AttentionSource, AttentionItem(tracked.Id));
                _services.Toasts.Show(new Toast(_text.Format(
                    "Toast.NeedsAttention",
                    entry!.AttentionReason is { } reason ? SendingText.AttentionReason(reason) : SendingText.ErrorReason(entry.LastError?.Reason))));
                break;
            case SubmissionState.OutcomeUnknown:
                _services.Attention?.Add(AttentionSource, AttentionItem(tracked.Id));
                _services.Toasts.Show(new Toast(_text["Toast.OutcomeUnknown"]));
                break;
            default:
                // 回到排程中、待送出或提交中（例如在待寄匣重試）：不再需要處理
                _services.Attention?.Remove(AttentionSource, AttentionItem(tracked.Id));
                break;
        }
    }

    private void Untrack(Tracked tracked)
    {
        tracked.Countdown?.Close();
        tracked.Countdown = null;
        _tracked.Remove(tracked.Id);
        _services.Attention?.Remove(AttentionSource, AttentionItem(tracked.Id));
    }

    private void Observe(Task work) => _ = ObserveAsync(work);

    private async Task ObserveAsync(Task work)
    {
        try
        {
            await work.ConfigureAwait(true);
        }
        catch (OperationCanceledException)
        {
            // 應用程式關閉中
        }
#pragma warning disable CA1031 // 背景工作的失敗不得讓應用程式結束；交給記錄
        catch (Exception exception)
        {
            _services.ReportFailure?.Invoke(exception);
        }
#pragma warning restore CA1031
    }

    /// <summary>這次執行中送出的一筆寄送：最後讀到的狀態與還在顯示的倒數。</summary>
    private sealed class Tracked(SubmissionId id, DraftId draft, SubmissionState? state)
    {
        public SubmissionId Id { get; } = id;

        public DraftId Draft { get; } = draft;

        public SubmissionState? State { get; set; } = state;

        public Countdown? Countdown { get; set; }
    }
}
