using System.Globalization;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using MailDesk.Core.Ai.Proposals;
using MailDesk.Core.Compose;
using MailDesk.Core.Mailbox;
using MailDesk.Core.Snooze;
using MailDesk.Presentation.Localization;
using MailDesk.Presentation.Operations;

namespace MailDesk.Presentation.Ai.Proposals;

/// <summary>提案卡片需要的服務。</summary>
/// <param name="Executor">執行者；「採用」與「拒絕」只經由它。</param>
/// <param name="Facts">帳號的資料夾與標籤（目的地與標籤的選項）。</param>
/// <param name="Time">現在與本機時區（日期的顯示、喚回時間）。</param>
/// <param name="ReportFailure">非預期的例外（記錄用）；使用者看到的是卡片上的「無法完成」。</param>
public sealed record AiProposalCardServices(AiProposalExecutor Executor, IMailOperationFacts Facts, TimeProvider Time, Action<Exception> ReportFailure);

/// <summary>卡片中受影響的一個討論串：建立時的寄件者、主旨與日期（不可信的郵件資料，只當文字顯示）。</summary>
/// <param name="Thread">討論串。</param>
/// <param name="Sender">寄件者；沒有時是說明文字。</param>
/// <param name="Subject">主旨；沒有時是說明文字。</param>
/// <param name="DateText">本機時間的日期；沒有時是空字串。</param>
public sealed record AiProposalThreadRow(ThreadId Thread, string Sender, string Subject, string DateText)
{
    /// <summary>輔助技術朗讀的名稱：寄件者、主旨與日期。</summary>
    public string AutomationName => AiProposalStrings.Format("Thread.AutomationName", Sender, Subject, DateText);
}

/// <summary>新草稿可以選擇的一個寄件身分。</summary>
/// <param name="Id">身分。</param>
/// <param name="Text">顯示的文字：名稱加角括號的位址，沒有名稱時只有位址。</param>
public sealed record AiProposalIdentityOption(IdentityId Id, string Text);

/// <summary>標籤提案中的一個標籤：加上、去掉或不變（加上與去掉互斥）。</summary>
public sealed class AiProposalLabelOption : ObservableObject
{
    private bool _add;
    private bool _remove;

    /// <param name="id">標籤。</param>
    /// <param name="name">顯示名稱。</param>
    /// <param name="add">提案要加上。</param>
    /// <param name="remove">提案要去掉。</param>
    public AiProposalLabelOption(FolderId id, string name, bool add, bool remove)
    {
        Id = id;
        Name = name;
        _add = add;
        _remove = remove && !add;
    }

    public FolderId Id { get; }

    public string Name { get; }

    /// <summary>加上這個標籤；選取時取消「去掉」。</summary>
    public bool Add
    {
        get => _add;
        set
        {
            if (SetProperty(ref _add, value) && value)
            {
                Remove = false;
            }
        }
    }

    /// <summary>去掉這個標籤；選取時取消「加上」。</summary>
    public bool Remove
    {
        get => _remove;
        set
        {
            if (SetProperty(ref _remove, value) && value)
            {
                Add = false;
            }
        }
    }

    public string AddName => AiProposalStrings.Format("Label.AddName", Name);

    public string RemoveName => AiProposalStrings.Format("Label.RemoveName", Name);
}

/// <summary>
/// 提案卡片（助手的對話與提案清單共用）：來源、種類、受影響的討論串（超過 10 個時可以展開）、可以修改的參數、
/// 模型的說明（引文，純文字）、狀態，以及「採用」「拒絕」；整理類另有「這次對話中同類的動作不再詢問」，草稿類註明不會自動寄出。
/// </summary>
/// <remarks>
/// 「採用」先檢查修改後的參數（有問題時就地說明，提案仍待確認），再交給 <see cref="AiProposalExecutor"/>；結果與之後的狀態改變以
/// <see cref="Update"/> 反映。只能在介面執行緒上使用。
/// </remarks>
public sealed class AiProposalCardViewModel : ObservableObject
{
    /// <summary>收起時顯示的討論串數；更多的以「顯示其餘」展開。</summary>
    public const int CollapsedThreadCount = 10;

    private readonly AiProposalCardServices _services;
    private readonly StringTable _text = AiProposalStrings.Table;
    private AiProposal _proposal;
    private bool _isExpanded;
    private bool _isBusy;
    private bool _remember;
    private string? _message;
    private MoveTarget? _destination;
    private DateTime? _snoozeDate;
    private string _snoozeTime = string.Empty;
    private AiProposalIdentityOption? _identity;
    private string _to = string.Empty;
    private string _cc = string.Empty;
    private string _bcc = string.Empty;
    private string _subject = string.Empty;
    private string _body = string.Empty;
    private bool _replyAll;

    /// <param name="proposal">提案。</param>
    /// <param name="identities">所有啟用中帳號的寄件身分（新草稿的身分選項取草稿帳號的部分）。</param>
    /// <param name="services">服務。</param>
    public AiProposalCardViewModel(AiProposal proposal, IReadOnlyList<SendingIdentity> identities, AiProposalCardServices services)
    {
        ArgumentNullException.ThrowIfNull(proposal);
        ArgumentNullException.ThrowIfNull(identities);
        ArgumentNullException.ThrowIfNull(services);
        _proposal = proposal;
        _services = services;
        Threads = [.. proposal.Threads.Select(Row)];
        Destinations = proposal.Kind == AiProposalKind.Move ? AiProposalChecks.MoveTargetsOf(proposal.Account, services.Facts) : [];
        Labels = proposal.Parameters is LabelParameters label ? LabelOptions(proposal.Account, label, services.Facts) : [];
        Identities = proposal.Parameters is DraftParameters ? IdentityOptions(proposal.Account, identities) : [];
        ExpandCommand = new RelayCommand(() => IsExpanded = true, () => CanExpand);
        AcceptCommand = new AsyncRelayCommand(AcceptAsync, () => IsOpen);
        RejectCommand = new AsyncRelayCommand(RejectAsync, () => IsOpen);
        LoadParameters(proposal.Parameters);
    }

    public AiProposalId Id => _proposal.Id;

    /// <summary>最近一次讀取的提案。</summary>
    public AiProposal Proposal => _proposal;

    // ── 標頭 ─────────────────────────────────────────────────────────

    /// <summary>來源：「詢問信箱」的助手，或外部代理「名稱」。</summary>
    public string SourceText => AiProposalText.Source(_proposal.Origin);

    public string KindText => AiProposalText.Kind(_proposal.Kind);

    /// <summary>卡片的標題：整理類是「動作 N 個討論串」，草稿類是種類。</summary>
    public string Title => _proposal.IsOrganize
        ? AiProposalStrings.Format("Title.Organize", KindText, Threads.Count)
        : KindText;

    /// <summary>建立的時間（本機時間）。</summary>
    public string CreatedText => AiProposalStrings.Format("Created", Format(_proposal.CreatedAt));

    public string StatusText => AiProposalText.Status(_proposal);

    /// <summary>還可以修改並採用或拒絕：待確認、不在處理中，而且這張卡片沒有正在進行的動作。</summary>
    public bool IsOpen => _proposal.IsOpen && !_isBusy;

    /// <summary>採用或拒絕進行中。</summary>
    public bool IsBusy
    {
        get => _isBusy;
        private set
        {
            if (SetProperty(ref _isBusy, value))
            {
                RaiseStateChanged();
            }
        }
    }

    /// <summary>輔助技術朗讀的卡片名稱：來源、標題與狀態。</summary>
    public string AutomationName => AiProposalStrings.Format("Card.AutomationName", SourceText, Title, StatusText);

    // ── 受影響的討論串 ─────────────────────────────────────────────────

    /// <summary>受影響的討論串（回覆草稿是回覆的郵件所在的討論串）；新的草稿是空的。</summary>
    public IReadOnlyList<AiProposalThreadRow> Threads { get; }

    public bool HasThreads => Threads.Count > 0;

    /// <summary>顯示的討論串：收起時最多 <see cref="CollapsedThreadCount"/> 個。</summary>
    public IReadOnlyList<AiProposalThreadRow> VisibleThreads => _isExpanded ? Threads : [.. Threads.Take(CollapsedThreadCount)];

    public bool IsExpanded
    {
        get => _isExpanded;
        set
        {
            if (SetProperty(ref _isExpanded, value))
            {
                OnPropertyChanged(nameof(VisibleThreads));
                OnPropertyChanged(nameof(CanExpand));
                ExpandCommand.NotifyCanExecuteChanged();
            }
        }
    }

    /// <summary>還有收起的討論串。</summary>
    public bool CanExpand => !_isExpanded && Threads.Count > CollapsedThreadCount;

    public string ExpandText => AiProposalStrings.Format("Threads.ShowMore", Math.Max(0, Threads.Count - CollapsedThreadCount));

    public IRelayCommand ExpandCommand { get; }

    public string ThreadsLabel => AiProposalStrings.Get(IsReply ? "Threads.ReplyLabel" : "Threads.Label");

    // ── 模型的說明 ─────────────────────────────────────────────────────

    /// <summary>模型的說明（不可信，以引文的樣式顯示為純文字）；沒有時為 <see langword="null"/>。</summary>
    public string? Explanation => string.IsNullOrWhiteSpace(_proposal.Explanation) ? null : _proposal.Explanation.Trim();

    public bool HasExplanation => Explanation is not null;

    public string ExplanationLabel => _text["Explanation.Label"];

    // ── 種類 ─────────────────────────────────────────────────────────

    public bool IsMove => _proposal.Kind == AiProposalKind.Move;

    public bool IsLabel => _proposal.Kind == AiProposalKind.Label;

    public bool IsSnooze => _proposal.Kind == AiProposalKind.Snooze;

    /// <summary>新的草稿或寄送要求（收件者、主旨、內文與寄件身分）。</summary>
    public bool IsNewDraft => _proposal.Parameters is DraftParameters;

    public bool IsReply => _proposal.Kind == AiProposalKind.CreateReplyDraft;

    /// <summary>草稿類（建立草稿、回覆草稿、寄送要求）：卡片註明不會自動寄出。</summary>
    public bool IsDraftKind => !_proposal.IsOrganize;

    /// <summary>草稿類的註明：不會自動寄出；寄送要求另說明由使用者按下傳送。</summary>
    public string NoAutoSendText => AiProposalStrings.Get(_proposal.Kind == AiProposalKind.RequestSend ? "Draft.SendNote" : "Draft.NoAutoSend");

    // ── 參數：搬移 ─────────────────────────────────────────────────────

    /// <summary>可以搬移到的資料夾與標籤（與移動選擇器相同）。</summary>
    public IReadOnlyList<MoveTarget> Destinations { get; }

    public MoveTarget? SelectedDestination
    {
        get => _destination;
        set => SetEdited(ref _destination, value);
    }

    public string DestinationLabel => _text["Move.Destination"];

    // ── 參數：標籤 ─────────────────────────────────────────────────────

    /// <summary>帳號的一般標籤與提案中的標籤，每個可以加上或去掉。</summary>
    public IReadOnlyList<AiProposalLabelOption> Labels { get; }

    public string LabelsLabel => _text["Label.Heading"];

    public string AddLabelText => _text["Label.Add"];

    public string RemoveLabelText => _text["Label.Remove"];

    // ── 參數：稍後處理 ─────────────────────────────────────────────────

    /// <summary>喚回的日期（本機）。</summary>
    public DateTime? SnoozeDate
    {
        get => _snoozeDate;
        set => SetEdited(ref _snoozeDate, value);
    }

    /// <summary>喚回的時間（本機，24 小時制的「時:分」）。</summary>
    public string SnoozeTime
    {
        get => _snoozeTime;
        set => SetEdited(ref _snoozeTime, value ?? string.Empty);
    }

    public string SnoozeDateLabel => _text["Snooze.Date"];

    public string SnoozeTimeLabel => _text["Snooze.Time"];

    public string SnoozeTimeHint => _text["Snooze.TimeHint"];

    // ── 參數：草稿 ─────────────────────────────────────────────────────

    /// <summary>草稿帳號的寄件身分。</summary>
    public IReadOnlyList<AiProposalIdentityOption> Identities { get; }

    public AiProposalIdentityOption? SelectedIdentity
    {
        get => _identity;
        set => SetEdited(ref _identity, value);
    }

    /// <summary>收件者（逗號分隔）。</summary>
    public string To
    {
        get => _to;
        set => SetEdited(ref _to, value ?? string.Empty);
    }

    public string Cc
    {
        get => _cc;
        set => SetEdited(ref _cc, value ?? string.Empty);
    }

    public string Bcc
    {
        get => _bcc;
        set => SetEdited(ref _bcc, value ?? string.Empty);
    }

    public string Subject
    {
        get => _subject;
        set => SetEdited(ref _subject, value ?? string.Empty);
    }

    /// <summary>純文字內文（新的草稿與回覆草稿）。</summary>
    public string Body
    {
        get => _body;
        set => SetEdited(ref _body, value ?? string.Empty);
    }

    /// <summary>回覆草稿：全部回覆。</summary>
    public bool ReplyAll
    {
        get => _replyAll;
        set => SetEdited(ref _replyAll, value);
    }

    public string IdentityLabel => _text["Draft.Identity"];

    public string ToLabel => _text["Draft.To"];

    public string CcLabel => _text["Draft.Cc"];

    public string BccLabel => _text["Draft.Bcc"];

    public string SubjectLabel => _text["Draft.Subject"];

    public string BodyLabel => _text["Draft.Body"];

    public string ReplyAllLabel => _text["Draft.ReplyAll"];

    // ── 這次對話中不再詢問 ─────────────────────────────────────────────

    /// <summary>可以勾選「這次對話中同類的動作不再詢問」：整理類而且還可以採用。</summary>
    public bool CanRemember => _proposal.IsOrganize && IsOpen;

    /// <summary>只顯示在整理類的卡片。</summary>
    public bool ShowsRemember => _proposal.IsOrganize;

    public bool RememberForSession
    {
        get => _remember;
        set => SetProperty(ref _remember, value);
    }

    public string RememberLabel => _text["Remember"];

    // ── 動作與結果 ─────────────────────────────────────────────────────

    /// <summary>參數的問題或動作的結果；沒有時為 <see langword="null"/>。</summary>
    public string? Message
    {
        get => _message;
        private set
        {
            if (SetProperty(ref _message, value))
            {
                OnPropertyChanged(nameof(HasMessage));
            }
        }
    }

    public bool HasMessage => _message is not null;

    public string AcceptLabel => _text["Accept"];

    public string RejectLabel => _text["Reject"];

    public IAsyncRelayCommand AcceptCommand { get; }

    public IAsyncRelayCommand RejectCommand { get; }

    /// <summary>
    /// 「採用」：以目前的參數交給執行者。參數有問題時以 <see cref="Message"/> 說明，不執行；提案已處理過時說明並更新狀態。
    /// </summary>
    /// <returns>執行者的結果；參數在卡片上就不成立、或動作非預期地失敗時為 <see langword="null"/>。</returns>
    public async Task<AiProposalApplyResult?> AcceptAsync()
    {
        if (!IsOpen)
        {
            return null;
        }

        if (BuildDecision() is not { } decision)
        {
            return null;
        }

        IsBusy = true;
        try
        {
            AiProposalApplyResult result = await _services.Executor.AcceptAsync(Id, decision, CancellationToken.None).ConfigureAwait(true);
            if (result.Proposal is { } latest)
            {
                Update(latest);
            }

            Message = result.Status switch
            {
                AiProposalApplyStatus.Invalid => AiProposalStrings.Get(result.Problem ?? "Invalid.Parameters"),
                AiProposalApplyStatus.Unavailable => AiProposalStrings.Get("Message.Unavailable"),
                _ => null,
            };
            return result;
        }
#pragma warning disable CA1031 // 非預期的失敗只記錄，卡片說明無法完成，提案維持原狀
        catch (Exception exception)
#pragma warning restore CA1031
        {
            _services.ReportFailure(exception);
            Message = AiProposalStrings.Get("Message.Error");
            return null;
        }
        finally
        {
            IsBusy = false;
        }
    }

    /// <summary>「拒絕」：不執行任何動作。提案已處理過時說明。</summary>
    public async Task<bool> RejectAsync()
    {
        if (!IsOpen)
        {
            return false;
        }

        IsBusy = true;
        try
        {
            bool rejected = await _services.Executor.RejectAsync(Id, CancellationToken.None).ConfigureAwait(true);
            Message = rejected ? null : AiProposalStrings.Get("Message.Unavailable");
            if (rejected)
            {
                Update(_proposal with { Status = AiProposalStatus.Rejected, DecidedAt = _services.Time.GetUtcNow() });
            }

            return rejected;
        }
#pragma warning disable CA1031 // 非預期的失敗只記錄，卡片說明無法完成，提案維持原狀
        catch (Exception exception)
#pragma warning restore CA1031
        {
            _services.ReportFailure(exception);
            Message = AiProposalStrings.Get("Message.Error");
            return false;
        }
        finally
        {
            IsBusy = false;
        }
    }

    /// <summary>以重新讀取的提案更新狀態（不改變使用者正在修改的參數）。</summary>
    public void Update(AiProposal proposal)
    {
        ArgumentNullException.ThrowIfNull(proposal);
        if (proposal.Id != _proposal.Id)
        {
            throw new ArgumentException("The card shows another proposal.", nameof(proposal));
        }

        _proposal = proposal;
        RaiseStateChanged();
    }

    /// <summary>以卡片上的參數組成確認；參數在卡片上就不成立時以 <see cref="Message"/> 說明並傳回 <see langword="null"/>。</summary>
    internal AiProposalDecision? BuildDecision()
    {
        (AiProposalParameters? parameters, string? problem) = _proposal.Parameters switch
        {
            MoveParameters => _destination is { } destination ? (new MoveParameters(destination.Id), null) : ((AiProposalParameters?)null, "Invalid.Destination"),
            LabelParameters => BuildLabel(),
            SnoozeParameters => BuildSnooze(),
            DraftParameters draft => BuildDraft(draft),
            ReplyDraftParameters reply => (new ReplyDraftParameters(reply.Message, _replyAll, _body), null),
            _ => (NoProposalParameters.Instance, null),
        };
        if (parameters is null)
        {
            Message = AiProposalStrings.Get(problem ?? "Invalid.Parameters");
            return null;
        }

        Message = null;
        return new AiProposalDecision(parameters)
        {
            Identity = _identity?.Id,
            RememberForSession = _remember && _proposal.IsOrganize,
        };
    }

    private (AiProposalParameters?, string?) BuildLabel()
    {
        List<FolderId> add = [.. Labels.Where(option => option.Add).Select(option => option.Id)];
        List<FolderId> remove = [.. Labels.Where(option => option.Remove).Select(option => option.Id)];
        return add.Count + remove.Count == 0 ? (null, "Invalid.NoLabel") : (new LabelParameters(add, remove), null);
    }

    private (AiProposalParameters?, string?) BuildSnooze()
    {
        if (_snoozeDate is not { } date)
        {
            return (null, "Invalid.SnoozeDate");
        }

        if (!TimeSpan.TryParseExact(_snoozeTime.Trim(), ["h\\:mm", "hh\\:mm"], CultureInfo.InvariantCulture, out TimeSpan time) || time >= TimeSpan.FromDays(1))
        {
            return (null, "Invalid.SnoozeTimeFormat");
        }

        DateTimeOffset until = SnoozeTimes.ToInstant(date.Date + time, _services.Time.LocalTimeZone);
        return until <= _services.Time.GetUtcNow() ? (null, "Invalid.SnoozeTime") : (new SnoozeParameters(until), null);
    }

    private (AiProposalParameters?, string?) BuildDraft(DraftParameters original)
    {
        if (!AiProposalDrafts.TryParseRecipients(_to, out IReadOnlyList<string> to)
            || !AiProposalDrafts.TryParseRecipients(_cc, out IReadOnlyList<string> cc)
            || !AiProposalDrafts.TryParseRecipients(_bcc, out IReadOnlyList<string> bcc))
        {
            return (null, "Invalid.Recipients");
        }

        if (_proposal.Kind == AiProposalKind.RequestSend && to.Count == 0)
        {
            return (null, "Invalid.NoRecipient");
        }

        return (new DraftParameters(original.Account, to, cc, bcc, _subject.Trim(), _body), null);
    }

    private void LoadParameters(AiProposalParameters parameters)
    {
        switch (parameters)
        {
            case MoveParameters move:
                _destination = Destinations.FirstOrDefault(target => target.Id == move.Destination);
                break;
            case SnoozeParameters snooze:
                DateTime local = TimeZoneInfo.ConvertTime(snooze.Until, _services.Time.LocalTimeZone).DateTime;
                _snoozeDate = local.Date;
                _snoozeTime = local.ToString("HH:mm", CultureInfo.InvariantCulture);
                break;
            case DraftParameters draft:
                _to = AiProposalDrafts.RecipientText(draft.To);
                _cc = AiProposalDrafts.RecipientText(draft.Cc);
                _bcc = AiProposalDrafts.RecipientText(draft.Bcc);
                _subject = draft.Subject;
                _body = draft.Body;
                _identity = Identities.Count > 0 ? Identities[0] : null;
                break;
            case ReplyDraftParameters reply:
                _replyAll = reply.ReplyAll;
                _body = reply.Body;
                break;
        }
    }

    private AiProposalThreadRow Row(AiProposalThread thread) => new(
        thread.Thread,
        string.IsNullOrWhiteSpace(thread.Sender) ? AiProposalStrings.Get("Thread.NoSender") : thread.Sender,
        string.IsNullOrWhiteSpace(thread.Subject) ? AiProposalStrings.Get("Thread.NoSubject") : thread.Subject,
        thread.LastActivity is { } at ? Format(at) : string.Empty);

    private string Format(DateTimeOffset value) =>
        TimeZoneInfo.ConvertTime(value, _services.Time.LocalTimeZone).DateTime.ToString("g", CultureInfo.CurrentCulture);

    private static List<AiProposalLabelOption> LabelOptions(AccountId account, LabelParameters label, IMailOperationFacts facts)
    {
        List<AiProposalLabelOption> options =
        [
            .. AiProposalChecks.LabelsOf(account, facts).Select(folder => new AiProposalLabelOption(folder.Id, folder.Name, label.Add.Contains(folder.Id), label.Remove.Contains(folder.Id))),
        ];

        // 提案中、帳號已沒有的標籤仍列出，讓使用者看到並取消；採用時檢查會擋下
        foreach (FolderId missing in label.Add.Concat(label.Remove).Where(id => !options.Exists(option => option.Id == id)))
        {
            options.Add(new AiProposalLabelOption(missing, AiProposalStrings.Get("Label.Unknown"), label.Add.Contains(missing), label.Remove.Contains(missing)));
        }

        return options;
    }

    /// <summary>草稿帳號的寄件身分，帳號身分在最前面（預設選擇它，與新信依帳號決定身分相同）。</summary>
    private static List<AiProposalIdentityOption> IdentityOptions(AccountId account, IReadOnlyList<SendingIdentity> identities) =>
    [
        .. identities
            .Where(identity => identity.Account == account)
            .OrderByDescending(identity => identity.IsAccountIdentity)
            .ThenBy(identity => identity.SortOrder)
            .Select(identity => new AiProposalIdentityOption(identity.Id, DraftDerivation.FormatAddress(new EmailAddress(identity.DisplayName, identity.Address)))),
    ];

    private void SetEdited<T>(ref T field, T value, [System.Runtime.CompilerServices.CallerMemberName] string? name = null)
    {
        if (SetProperty(ref field, value, name))
        {
            Message = null;
        }
    }

    private void RaiseStateChanged()
    {
        OnPropertyChanged(nameof(Proposal));
        OnPropertyChanged(nameof(StatusText));
        OnPropertyChanged(nameof(IsOpen));
        OnPropertyChanged(nameof(CanRemember));
        OnPropertyChanged(nameof(AutomationName));
        AcceptCommand.NotifyCanExecuteChanged();
        RejectCommand.NotifyCanExecuteChanged();
    }
}
