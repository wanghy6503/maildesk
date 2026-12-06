using System.Globalization;
using MailDesk.Core.Ai.Access;
using MailDesk.Core.Ai.Proposals;
using MailDesk.Core.Compose;
using MailDesk.Core.Compose.Drafts;
using MailDesk.Core.Compose.Identities;
using MailDesk.Core.Mailbox;
using MailDesk.Core.Operations;
using MailDesk.Core.Snooze;
using MailDesk.Presentation.Compose;
using MailDesk.Presentation.Feedback;
using MailDesk.Presentation.Operations;

namespace MailDesk.Presentation.Ai.Proposals;

/// <summary>使用者對一個提案的確認：採用的參數（可能已修改）、新草稿的寄件身分，以及「這次對話中同類的動作不再詢問」。</summary>
/// <param name="Parameters">採用的參數；型別必須符合提案的種類，草稿的帳號與回覆的郵件不能改變。</param>
public sealed record AiProposalDecision(AiProposalParameters Parameters)
{
    /// <summary>新草稿與寄送要求的寄件身分（必須屬於草稿的帳號）；<see langword="null"/> 時使用帳號身分。</summary>
    public IdentityId? Identity { get; init; }

    /// <summary>記住這個對話、帳號與種類（只對整理類有效，草稿與寄送類忽略）。</summary>
    public bool RememberForSession { get; init; }
}

/// <summary>採用的結果。</summary>
public enum AiProposalApplyStatus
{
    /// <summary>已執行並記錄為已採用。</summary>
    Applied,

    /// <summary>提案已不是待確認（已採用、處理中、已拒絕、已過期或執行失敗），什麼都沒有執行。</summary>
    Unavailable,

    /// <summary>確認的參數不能執行（見 <see cref="AiProposalApplyResult.Problem"/>）；提案仍是待確認，什麼都沒有執行。</summary>
    Invalid,

    /// <summary>已改為處理中但執行失敗，記錄為執行失敗（見 <see cref="AiProposalApplyResult.Failure"/>）。</summary>
    Failed,
}

/// <summary>採用的結果。</summary>
/// <param name="Status">結果。</param>
/// <param name="Proposal">採用之後的提案（重新讀取）；已不存在時為 <see langword="null"/>。</param>
public sealed record AiProposalApplyResult(AiProposalApplyStatus Status, AiProposal? Proposal)
{
    /// <summary>執行失敗的原因；其他結果為 <see langword="null"/>。</summary>
    public AiProposalFailure? Failure { get; init; }

    /// <summary>參數不能執行時說明問題的資源鍵；其他結果為 <see langword="null"/>。</summary>
    public string? Problem { get; init; }
}

/// <summary>執行提案需要的服務。</summary>
/// <param name="Store">提案的保存。</param>
/// <param name="Policy">存取政策；執行前再次檢查等級與每個作用對象。</param>
/// <param name="Operations">郵件操作的入口（整理類）。</param>
/// <param name="Undo">復原堆疊；整理類的批次與使用者自己的操作一樣加入。</param>
/// <param name="Snooze">稍後處理。</param>
/// <param name="Drafts">草稿服務（建立草稿、回覆草稿）。</param>
/// <param name="Compose">開啟撰寫檢視。</param>
/// <param name="Identities">寄件身分（新草稿的身分只能是草稿帳號的身分）。</param>
/// <param name="Facts">帳號的資料夾與標籤：搬移的目的地是資料夾還是標籤、確認的目的地與標籤屬於帳號。</param>
/// <param name="Memory">「這次對話中同類的動作不再詢問」。</param>
/// <param name="Toasts">短暫通知：結果、復原與失敗。</param>
/// <param name="Time">現在（喚回時間必須晚於現在）與本機時區。</param>
/// <param name="DraftFormat">新草稿的內文格式（撰寫格式的設定）。</param>
/// <param name="ReportFailure">非預期的例外（記錄用）；使用者看到的是「執行失敗」。</param>
public sealed record AiProposalExecutionServices(
    IAiProposalStore Store,
    IMailboxAccessPolicy Policy,
    IMailOperations Operations,
    IUndoHistory Undo,
    ISnoozeService Snooze,
    IDraftService Drafts,
    IComposeLauncher Compose,
    IIdentityDirectory Identities,
    IMailOperationFacts Facts,
    AiProposalMemory Memory,
    ToastService Toasts,
    TimeProvider Time,
    Func<DraftFormat> DraftFormat,
    Action<Exception> ReportFailure);

/// <summary>
/// 提案的執行者：**唯一**能讓提案產生副作用的型別，只由使用者的確認（提案卡片的「採用」）與「在本次對話內記住」的自動採用呼叫。
/// 工具、代理迴圈與 MCP 只能經由 <see cref="IAiProposalSink"/> 建立提案，不參考這個型別。
/// </summary>
/// <remarks>
/// <para>
/// 採用的步驟：檢查確認的參數 → 以 <see cref="IAiProposalStore.BeginApplyAsync"/> 原子地改為處理中（同一個提案只有一次成功）→
/// 以存取政策再次檢查等級與每個作用對象（不允許時整個提案失敗，訊息不說明是哪一項）→ 執行 → 記錄結果或失敗。
/// 改為處理中之後的步驟不受取消影響，一定記錄結果。
/// </para>
/// <para>
/// 整理類以 <see cref="IMailOperations.PerformAsync"/> 執行，來源是使用者，在作用帳號的「所有郵件」檢視上執行：
/// 提案作用在模型指定的討論串，不依使用者目前看的檢視，所以封存是離開收件匣、搬移是搬離收件匣以外的位置（標籤帳號是加上目的地、
/// 去掉收件匣標籤）、標籤只加上或去掉而不搬動，與在搜尋結果中執行相同；完成後加入復原堆疊並顯示帶「復原」的短暫通知。
/// 稍後處理以 <see cref="ISnoozeService"/> 執行，短暫通知可以復原。草稿類以草稿服務建立草稿再開啟撰寫視窗；
/// 寄送要求同樣只建立並開啟草稿，焦點放在「傳送」，**沒有任何程式路徑自動寄出**。
/// </para>
/// <para>只能在介面執行緒上呼叫。</para>
/// </remarks>
public sealed class AiProposalExecutor
{
    private readonly AiProposalExecutionServices _services;

    public AiProposalExecutor(AiProposalExecutionServices services)
    {
        ArgumentNullException.ThrowIfNull(services);
        _services = services;
    }

    /// <summary>使用者按下「採用」：以確認的參數執行提案。</summary>
    /// <param name="id">提案。</param>
    /// <param name="decision">確認的參數與選擇。</param>
    /// <param name="cancellationToken">改為處理中之前取消時什麼都不做；之後不再取消。</param>
    public async Task<AiProposalApplyResult> AcceptAsync(AiProposalId id, AiProposalDecision decision, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(decision);
        AiProposal? current = await _services.Store.GetAsync(id, cancellationToken).ConfigureAwait(true);
        if (current is not { IsOpen: true })
        {
            return new AiProposalApplyResult(AiProposalApplyStatus.Unavailable, current);
        }

        IReadOnlyList<SendingIdentity> identities = current.Level >= MailboxAccessLevel.Draft
            ? await _services.Identities.ListAsync(cancellationToken).ConfigureAwait(true)
            : [];
        if (AiProposalChecks.Find(current, decision, _services.Facts, identities, _services.Time.GetUtcNow()) is { } problem)
        {
            return new AiProposalApplyResult(AiProposalApplyStatus.Invalid, current) { Problem = problem };
        }

        AiProposal? claimed = await _services.Store.BeginApplyAsync(id, decision.Parameters, cancellationToken).ConfigureAwait(true);
        if (claimed is null)
        {
            return new AiProposalApplyResult(AiProposalApplyStatus.Unavailable, await _services.Store.GetAsync(id, CancellationToken.None).ConfigureAwait(true));
        }

        return await RunAsync(claimed, decision, automatic: false).ConfigureAwait(true);
    }

    /// <summary>使用者按下「拒絕」；提案已不是待確認時傳回 <see langword="false"/>。不執行任何動作。</summary>
    public Task<bool> RejectAsync(AiProposalId id, CancellationToken cancellationToken) => _services.Store.RejectAsync(id, cancellationToken);

    /// <summary>
    /// 新的提案落在「在本次對話內記住」的範圍內時，以原本的參數經同一個執行路徑採用（仍記錄、可以復原）；
    /// 不在範圍內（含所有草稿與寄送類）時不做任何事，傳回 <see langword="null"/>。
    /// </summary>
    public async Task<AiProposalApplyResult?> ApplyRememberedAsync(AiProposal proposal, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(proposal);
        if (!_services.Memory.Covers(proposal))
        {
            return null;
        }

        var decision = new AiProposalDecision(proposal.Parameters);
        if (AiProposalChecks.Find(proposal, decision, _services.Facts, [], _services.Time.GetUtcNow()) is not null)
        {
            // 參數不能執行（例如目的地已不存在）：留給使用者在清單中確認或拒絕
            return null;
        }

        AiProposal? claimed = await _services.Store.BeginApplyAsync(proposal.Id, proposal.Parameters, cancellationToken).ConfigureAwait(true);
        return claimed is null ? null : await RunAsync(claimed, decision, automatic: true).ConfigureAwait(true);
    }

    private async Task<AiProposalApplyResult> RunAsync(AiProposal claimed, AiProposalDecision decision, bool automatic)
    {
        AiProposalId id = claimed.Id;
        try
        {
            if (!await AllowedAsync(claimed).ConfigureAwait(true))
            {
                return await FailAsync(id, AiProposalFailure.NotAllowed).ConfigureAwait(true);
            }

            if (decision.RememberForSession && claimed.IsOrganize)
            {
                _services.Memory.Remember(claimed.Origin, claimed.Account, claimed.Kind);
            }

            (AiProposalResult? result, AiProposalFailure? failure) = claimed.Kind switch
            {
                AiProposalKind.Snooze => await SnoozeAsync(claimed, automatic).ConfigureAwait(true),
                AiProposalKind.CreateDraft or AiProposalKind.RequestSend => await NewDraftAsync(claimed, decision.Identity).ConfigureAwait(true),
                AiProposalKind.CreateReplyDraft => await ReplyDraftAsync(claimed).ConfigureAwait(true),
                _ => (await OrganizeAsync(claimed, automatic).ConfigureAwait(true), null),
            };
            if (failure is { } reason)
            {
                return await FailAsync(id, reason).ConfigureAwait(true);
            }

            await _services.Store.CompleteAsync(id, result ?? AiProposalResult.None, CancellationToken.None).ConfigureAwait(true);
            return new AiProposalApplyResult(AiProposalApplyStatus.Applied, await _services.Store.GetAsync(id, CancellationToken.None).ConfigureAwait(true));
        }
#pragma warning disable CA1031 // 執行的任何失敗都記錄為執行失敗並說明，不讓提案停在處理中
        catch (Exception exception)
#pragma warning restore CA1031
        {
            _services.ReportFailure(exception);
            return await FailAsync(id, AiProposalFailure.Error).ConfigureAwait(true);
        }
    }

    /// <summary>以存取政策再次檢查等級與每個作用對象；任一項不成立就整個不允許。</summary>
    private async Task<bool> AllowedAsync(AiProposal proposal)
    {
        AiClientKind client = proposal.Origin.Client;
        MailboxAccessLevel level = proposal.Level;
        switch (proposal.Parameters)
        {
            case DraftParameters draft:
                return await _services.Policy.CheckAccountAsync(client, level, draft.Account, CancellationToken.None).ConfigureAwait(true) == MailboxAccessResult.Allowed;

            case ReplyDraftParameters reply:
                // 回覆的郵件目前所在的討論串：郵件之後被搬到排除的位置時，它的討論串就不能存取
                return await _services.Store.FindThreadOfMessageAsync(reply.Message, CancellationToken.None).ConfigureAwait(true) is { } thread
                    && await _services.Policy.CheckThreadsAsync(client, level, [thread], CancellationToken.None).ConfigureAwait(true) == MailboxAccessResult.Allowed;

            default:
                return proposal.Targets.Count > 0
                    && await _services.Policy.CheckThreadsAsync(client, level, proposal.Targets, CancellationToken.None).ConfigureAwait(true) == MailboxAccessResult.Allowed;
        }
    }

    private async Task<AiProposalResult> OrganizeAsync(AiProposal proposal, bool automatic)
    {
        var view = new MailboxView(MailboxViewKind.AllMail, proposal.Account);
        List<MailAction> actions = Actions(proposal);
        var batches = new List<long>();
        var undoable = new List<UndoEntry>();
        OperationOutcome? last = null;
        foreach (MailAction action in actions)
        {
            last = await _services.Operations.PerformAsync(action, view, proposal.Targets, OperationSource.User, CancellationToken.None).ConfigureAwait(true);
            if (last.Batch is { } batch)
            {
                batches.Add(batch);
            }

            if (_services.Undo.Push(action.Kind, last) is { } entry)
            {
                undoable.Add(entry);
            }
        }

        string message = actions.Count == 1 && last is not null
            ? MailOperationText.Completed(actions[0].Kind, last)
            : AiProposalStrings.Format("Toast.LabelsChanged", proposal.Targets.Count);
        FeedbackAction? undo = undoable.Count > 0
            ? new FeedbackAction(AiProposalStrings.Get("Undo"), () => UndoOperationsAsync(undoable), _services.ReportFailure)
            : null;
        _services.Toasts.Show(new Toast(Announce(message, automatic), undo));
        return new AiProposalResult(batches, null);
    }

    /// <summary>
    /// 種類對應的動作：搬移依目的地是標籤還是資料夾；標籤的每個加上與去掉各是一個動作（各自一個批次，復原時一起復原）。
    /// </summary>
    private List<MailAction> Actions(AiProposal proposal) => proposal.Parameters switch
    {
        MoveParameters move => [new MailAction(IsLabel(proposal.Account, move.Destination) ? MailActionKind.MoveToLabel : MailActionKind.MoveToFolder, move.Destination)],
        LabelParameters label =>
        [
            .. label.Add.Select(folder => new MailAction(MailActionKind.AddLabel, folder)),
            .. label.Remove.Select(folder => new MailAction(MailActionKind.RemoveLabel, folder)),
        ],
        _ => [new MailAction(proposal.Kind switch
        {
            AiProposalKind.Archive => MailActionKind.Archive,
            AiProposalKind.MarkRead => MailActionKind.MarkRead,
            AiProposalKind.MarkUnread => MailActionKind.MarkUnread,
            AiProposalKind.Star => MailActionKind.Star,
            AiProposalKind.Unstar => MailActionKind.Unstar,
            _ => throw new ArgumentOutOfRangeException(nameof(proposal), proposal.Kind, "Not a mail operation."),
        })],
    };

    private bool IsLabel(AccountId account, FolderId folder) =>
        AiProposalChecks.MoveTargetsOf(account, _services.Facts).FirstOrDefault(target => target.Id == folder)?.IsLabel == true;

    /// <summary>依相反的順序復原每個批次；已不在堆疊中的略過。</summary>
    private async Task UndoOperationsAsync(IReadOnlyList<UndoEntry> entries)
    {
        UndoOutcome? undone = null;
        foreach (UndoEntry entry in entries.Reverse())
        {
            undone = await _services.Undo.UndoAsync(entry.Batch, CancellationToken.None).ConfigureAwait(true) ?? undone;
        }

        _services.Toasts.Show(new Toast(undone is null ? MailOperationText.NothingToUndo() : MailOperationText.Undone(undone)));
    }

    private async Task<(AiProposalResult?, AiProposalFailure?)> SnoozeAsync(AiProposal proposal, bool automatic)
    {
        var parameters = (SnoozeParameters)proposal.Parameters;
        if (parameters.Until <= _services.Time.GetUtcNow())
        {
            return (null, AiProposalFailure.InvalidParameters);
        }

        SnoozeChange change = await _services.Snooze.SnoozeAsync(proposal.Targets, parameters.Until, CancellationToken.None).ConfigureAwait(true);
        if (change.Changed.Count == 0)
        {
            _services.Toasts.Show(new Toast(Announce(AiProposalStrings.Get("Toast.NothingChanged"), automatic)));
            return (AiProposalResult.None, null);
        }

        string time = TimeZoneInfo.ConvertTime(parameters.Until, _services.Time.LocalTimeZone).DateTime.ToString("g", CultureInfo.CurrentCulture);
        _services.Toasts.Show(new Toast(
            Announce(AiProposalStrings.Format("Toast.Snoozed", change.Changed.Count, time), automatic),
            new FeedbackAction(
                AiProposalStrings.Get("Undo"),
                async () =>
                {
                    await _services.Snooze.UndoAsync(change, CancellationToken.None).ConfigureAwait(true);
                    _services.Toasts.Show(new Toast(AiProposalStrings.Get("Toast.SnoozeUndone")));
                },
                _services.ReportFailure)));
        return (AiProposalResult.None, null);
    }

    /// <summary>
    /// 新的草稿或寄送要求：以 <c>mailto:</c> 的做法建立新信，需要時改為選擇的寄件身分，再開啟撰寫視窗。不寄出。
    /// 撰寫視窗在編輯器載入文件之後保存一次，使用者沒有修改就按下傳送時，寄出的也是完整的內文。
    /// </summary>
    private async Task<(AiProposalResult?, AiProposalFailure?)> NewDraftAsync(AiProposal proposal, IdentityId? identity)
    {
        var parameters = (DraftParameters)proposal.Parameters;
        DraftCreateResult created = await _services.Drafts.CreateAsync(
            new DraftCreateRequest(DraftKind.New, _services.DraftFormat())
            {
                ViewAccount = parameters.Account,
                Mailto = AiProposalDrafts.ToMailto(parameters.To, parameters.Cc, parameters.Bcc, parameters.Subject, parameters.Body),
            },
            CancellationToken.None).ConfigureAwait(true);
        if (created.Draft is not { } draft)
        {
            return (null, AiProposalFailure.NotAllowed);
        }

        // 建立新信時寄件身分依帳號決定（帳號身分）；選擇了別名時改用它。改不成時沿用建立時的身分，撰寫視窗中仍可以選擇
        if (identity is { } chosen && await _services.Drafts.GetAsync(draft, CancellationToken.None).ConfigureAwait(true) is { } state && state.Identity != chosen)
        {
            await _services.Drafts.SaveAsync(
                new DraftSaveRequest(draft, state.Revision, chosen, state.Addresses, state.Subject, state.Format, state.Document ?? string.Empty, state.BodyHtml ?? string.Empty, state.BodyText ?? string.Empty, UserModified: false),
                CancellationToken.None).ConfigureAwait(true);
        }

        bool send = proposal.Kind == AiProposalKind.RequestSend;
        await _services.Compose.OpenDraftAsync(draft, new ComposeOpenOptions { FocusSend = send, SaveWhenLoaded = true }, CancellationToken.None).ConfigureAwait(true);
        _services.Toasts.Show(new Toast(AiProposalStrings.Get(send ? "Toast.SendDraftOpened" : "Toast.DraftOpened")));
        return (new AiProposalResult([], draft), null);
    }

    /// <summary>
    /// 回覆草稿：這封郵件已經有編輯中的回覆草稿時不建立、也不改動它；否則建立回覆草稿，把開頭的空段落換成內文，再開啟撰寫視窗。
    /// </summary>
    private async Task<(AiProposalResult?, AiProposalFailure?)> ReplyDraftAsync(AiProposal proposal)
    {
        var parameters = (ReplyDraftParameters)proposal.Parameters;
        if (await _services.Drafts.FindReplyDraftAsync(parameters.Message, CancellationToken.None).ConfigureAwait(true) is not null)
        {
            return (null, AiProposalFailure.ReplyDraftExists);
        }

        DraftCreateResult created = await _services.Drafts.CreateAsync(
            new DraftCreateRequest(parameters.ReplyAll ? DraftKind.ReplyAll : DraftKind.Reply, _services.DraftFormat()) { Source = parameters.Message },
            CancellationToken.None).ConfigureAwait(true);
        switch (created)
        {
            case { Status: DraftCreateStatus.Reused }:
                return (null, AiProposalFailure.ReplyDraftExists);
            case { Status: DraftCreateStatus.Created, Draft: { } draft }:
                await WriteBodyAsync(draft, parameters.Body).ConfigureAwait(true);
                await _services.Compose.OpenDraftAsync(draft, new ComposeOpenOptions { SaveWhenLoaded = true }, CancellationToken.None).ConfigureAwait(true);
                _services.Toasts.Show(new Toast(AiProposalStrings.Get("Toast.DraftOpened")));
                return (new AiProposalResult([], draft), null);
            default:
                return (null, AiProposalFailure.NotAllowed);
        }
    }

    /// <summary>
    /// 把內文寫進新建立的回覆草稿的文件（不算使用者的修改）。HTML 與純文字由撰寫檢視在編輯器載入文件之後保存一次而跟上。
    /// 內文是空的、或文件不是新建立的形式時不寫入。
    /// </summary>
    private async Task WriteBodyAsync(DraftId draft, string body)
    {
        IReadOnlyList<string> lines = AiProposalDrafts.Lines(body);
        if (lines.Count == 0
            || await _services.Drafts.GetAsync(draft, CancellationToken.None).ConfigureAwait(true) is not { Document: { } document } state
            || AiProposalDrafts.WithLeadLines(document, lines) is not { } updated)
        {
            return;
        }

        await _services.Drafts.SaveAsync(
            new DraftSaveRequest(draft, state.Revision, state.Identity, state.Addresses, state.Subject, state.Format, updated, state.BodyHtml ?? string.Empty, state.BodyText ?? string.Empty, UserModified: false),
            CancellationToken.None).ConfigureAwait(true);
    }

    private async Task<AiProposalApplyResult> FailAsync(AiProposalId id, AiProposalFailure failure)
    {
        await _services.Store.FailAsync(id, failure, CancellationToken.None).ConfigureAwait(true);
        _services.Toasts.Show(new Toast(AiProposalStrings.Format("Toast.Failed", AiProposalText.Failure(failure))));
        return new AiProposalApplyResult(AiProposalApplyStatus.Failed, await _services.Store.GetAsync(id, CancellationToken.None).ConfigureAwait(true))
        {
            Failure = failure,
        };
    }

    private static string Announce(string message, bool automatic) =>
        automatic ? AiProposalStrings.Format("Toast.Automatic", message) : message;
}
