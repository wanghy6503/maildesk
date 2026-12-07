using MailDesk.Core.Compose;
using MailDesk.Core.Compose.Identities;
using MailDesk.Core.Mailbox;
using MailDesk.Presentation.Ai;
using MailDesk.Presentation.Ai.Compose;
using MailDesk.Presentation.Commands;
using MailDesk.Presentation.Feedback;
using MailDesk.Presentation.Localization;
using MailDesk.Presentation.Workspace;

namespace MailDesk.Presentation.Compose;

/// <summary>選擇檔案的對話框，由桌面程式實作；對話框顯示在撰寫檢視所在的視窗上。</summary>
public interface IComposeFilePicker
{
    /// <summary>附加檔案（多選）；取消時是空的清單。</summary>
    IReadOnlyList<string> PickAttachments(ComposeViewModel compose);

    /// <summary>插入圖片（單選）；取消時為 <see langword="null"/>。</summary>
    string? PickImage(ComposeViewModel compose);
}

/// <summary>
/// 撰寫相關命令的執行者與可用性：建立草稿的命令（<c>mail.compose</c>、回覆、轉寄、再次寄送）經由 <see cref="ComposeLauncher"/>，
/// 撰寫檢視中的命令（<c>compose.*</c>、<c>format.*</c>）作用在 <see cref="ComposeLauncher.Active"/>。
/// </summary>
/// <remarks>
/// 全部回覆與再次寄送的可用性要知道郵件的收件者與寄件者：第一次詢問某封郵件時在背景讀取，讀到之前視為可用，
/// 讀到之後引發 <see cref="Changed"/>；執行時一律再檢查一次。只能在介面執行緒上使用。
/// </remarks>
public sealed class ComposeCommands
{
    private static readonly Dictionary<string, DraftKind> StartKinds = new(StringComparer.Ordinal)
    {
        [CommandIds.Reply] = DraftKind.Reply,
        [CommandIds.ReplyAll] = DraftKind.ReplyAll,
        [CommandIds.Forward] = DraftKind.Forward,
        [CommandIds.MessageReply] = DraftKind.Reply,
        [CommandIds.MessageReplyAll] = DraftKind.ReplyAll,
        [CommandIds.MessageForward] = DraftKind.Forward,
        [CommandIds.ForwardAsAttachment] = DraftKind.ForwardAsAttachment,
        [CommandIds.MessageResend] = DraftKind.Resend,
    };

    private static readonly string[] ComposeScoped =
    [
        CommandIds.ComposeSend, CommandIds.ComposeSendLater, CommandIds.ComposeDiscard, CommandIds.ComposeAttach,
        CommandIds.ComposeFocusTo, CommandIds.ComposeShowCc, CommandIds.ComposeShowBcc, CommandIds.ComposePopOut,
        CommandIds.ComposeInsertTemplate, CommandIds.ComposeAiAssistant, CommandIds.ComposeAiDraft, CommandIds.ComposeAiRewrite,
        CommandIds.ComposeAiSubject,
    ];

    private readonly ComposeLauncher _launcher;
    private readonly WorkspaceContext _workspace;
    private readonly IThreadReader? _threads;
    private readonly IIdentityDirectory? _identities;
    private readonly IComposeSendHandler? _send;
    private readonly IComposeFilePicker? _files;
    private readonly ToastService? _toasts;
    private readonly Action<Exception> _reportFailure;
    private readonly StringTable _text = ComposeStrings.Table;
    // 每封郵件各自記住讀到的事實：閱讀區的每張卡片都會詢問自己那封郵件，只記一封會讓卡片之間互相擠掉、
    // 讀完就通知、通知又讓每張卡片重新詢問，形成不停的讀取。讀取中的郵件不重複讀；記住的數量有上限。
    private const int FactsCapacity = 256;
    private readonly Dictionary<MessageTarget, MessageFacts> _facts = [];
    private readonly HashSet<MessageTarget> _loading = [];

    /// <param name="launcher">開啟撰寫檢視的入口與開啟中的檢視。</param>
    /// <param name="workspace">工作脈絡：新信的檢視帳號。</param>
    /// <param name="threads">討論串的讀取（回覆的目標與郵件的收件者）；以範例資料啟動時為 <see langword="null"/>。</param>
    /// <param name="identities">寄件身分（我的位址）；以範例資料啟動時為 <see langword="null"/>。</param>
    /// <param name="send">寄送處理；還沒有實作時為 <see langword="null"/>，寄送命令不可用。</param>
    /// <param name="files">檔案對話框；沒有時附加檔案不可用。</param>
    /// <param name="toasts">以短暫通知說明執行時才發現的原因。</param>
    /// <param name="reportFailure">背景工作的非預期失敗。</param>
    public ComposeCommands(
        ComposeLauncher launcher,
        WorkspaceContext workspace,
        IThreadReader? threads,
        IIdentityDirectory? identities,
        IComposeSendHandler? send,
        IComposeFilePicker? files,
        ToastService? toasts,
        Action<Exception> reportFailure)
    {
        ArgumentNullException.ThrowIfNull(launcher);
        ArgumentNullException.ThrowIfNull(workspace);
        ArgumentNullException.ThrowIfNull(reportFailure);
        _launcher = launcher;
        _workspace = workspace;
        _threads = threads;
        _identities = identities;
        _send = send;
        _files = files;
        _toasts = toasts;
        _reportFailure = reportFailure;
        _launcher.Changed += (_, _) => Changed?.Invoke(this, EventArgs.Empty);
    }

    /// <summary>命令的可用性可能已經改變（撰寫檢視開啟、關閉或取得焦點，郵件的收件者讀到了）。</summary>
    public event EventHandler? Changed;

    /// <summary>
    /// 討論串的回覆目標：依收信時間最後一封可見、不是草稿的郵件。所有副本都在垃圾郵件或垃圾桶的郵件不可見，
    /// 但所有郵件都是這樣時全部視為可見（與閱讀區相同）。沒有任何候選時為 <see langword="null"/>。
    /// </summary>
    public static MessageId? ReplyTarget(ThreadContent thread)
    {
        ArgumentNullException.ThrowIfNull(thread);
        bool allHidden = thread.Messages.Count > 0 && thread.Messages.All(message => message.OnlyInJunkOrTrash);
        return DraftDerivation.SelectReplyTarget(thread.Messages.Select(message => new ReplyCandidate(
            message.Id,
            message.Date,
            message.IsDraft || message.Draft is not null,
            allHidden || !message.OnlyInJunkOrTrash)));
    }

    /// <summary>綁定所有撰寫相關命令的執行者。</summary>
    public void Bind(CommandRegistry registry)
    {
        ArgumentNullException.ThrowIfNull(registry);
        registry.Bind(CommandIds.Compose, _ => Run(_launcher.NewMessageAsync(_workspace.CurrentView.Account)));
        foreach ((string commandId, DraftKind kind) in StartKinds)
        {
            registry.Bind(commandId, target => Run(StartAsync(target, kind)));
        }

        registry.Bind(CommandIds.ComposeSend, _ => WithActive(compose => Run(SendAsync(compose, ComposeSendAction.Send))));
        registry.Bind(CommandIds.ComposeSendLater, _ => WithActive(compose => Run(SendAsync(compose, ComposeSendAction.SendLater))));
        registry.Bind(CommandIds.ComposeDiscard, _ => WithActive(compose => Run(_launcher.DiscardAsync(compose))));
        registry.Bind(CommandIds.ComposeAttach, _ => WithActive(compose => Run(AttachAsync(compose))));
        registry.Bind(CommandIds.ComposeFocusTo, _ => WithActive(compose => compose.FocusTo()));
        registry.Bind(CommandIds.ComposeShowCc, _ => WithActive(compose => compose.Recipients.ShowCc()));
        registry.Bind(CommandIds.ComposeShowBcc, _ => WithActive(compose => compose.Recipients.ShowBcc()));
        registry.Bind(CommandIds.ComposePopOut, _ => WithActive(compose => Run(_launcher.PopOutAsync(compose))));

        // 範本的選單由承載檢視顯示；沒有範本的來源時可用性說明原因
        registry.Bind(CommandIds.ComposeInsertTemplate, _ => WithActive(compose => compose.RequestTemplateMenu()));

        // AI 撰寫助手：只開啟面板或產生建議，採用一律由使用者在面板中按下
        registry.Bind(CommandIds.ComposeAiAssistant, _ => WithActive(compose => compose.Assistant?.Toggle()));
        registry.Bind(CommandIds.ComposeAiDraft, _ => WithActive(compose => compose.Assistant?.Open(AiComposeMode.Draft)));
        registry.Bind(CommandIds.ComposeAiRewrite, _ => WithActive(compose => compose.Assistant?.Open(AiComposeMode.Rewrite)));
        registry.Bind(CommandIds.ComposeAiSubject, _ => WithActive(compose =>
        {
            if (compose.Assistant is { } assistant)
            {
                Run(assistant.SuggestSubjectAsync());
            }
        }));
        foreach (CommandDefinition definition in registry.All.Where(definition => ComposeToolbarViewModel.IsFormatCommand(definition.Id)))
        {
            string commandId = definition.Id;
            registry.Bind(commandId, _ => WithActive(compose => Run(compose.RunFormatAsync(commandId))));
        }
    }

    /// <summary>寄送不可用的原因（還沒有寄送處理）；可以寄送時為 <see langword="null"/>。</summary>
    public string? FindSendUnavailableReason() => _send is null ? _text["Unavailable.SendNotProvided"] : null;

    /// <summary>
    /// 寄送按鈕與寄送選單：先保存，再交給寄送處理，完成時關閉撰寫檢視。不可用時以短暫通知說明原因。
    /// </summary>
    public void Send(ComposeViewModel compose, ComposeSendAction action)
    {
        ArgumentNullException.ThrowIfNull(compose);
        if (FindSendUnavailableReason() is { } reason)
        {
            ShowToast(reason);
            return;
        }

        Run(SendAsync(compose, action));
    }

    /// <summary>命令此刻的額外不可用原因；可用或不是撰寫相關的命令時為 <see langword="null"/>。</summary>
    public string? FindUnavailableReason(string commandId, CommandTarget? target)
    {
        ArgumentNullException.ThrowIfNull(commandId);
        bool composeScoped = ComposeScoped.Contains(commandId, StringComparer.Ordinal);
        bool format = ComposeToolbarViewModel.IsFormatCommand(commandId);
        if (composeScoped || format)
        {
            return ComposeReason(commandId, format);
        }

        if (StartKinds.ContainsKey(commandId)
            && target is { Items: [MessageTarget message, ..] }
            && FactsFor(message) is { } facts)
        {
            // 本機封存沒有寄件身分，草稿不能屬於它
            if (facts.IsLocalArchive)
            {
                return _text["Unavailable.LocalArchive"];
            }

            return commandId switch
            {
                CommandIds.MessageResend => facts.SentByMe ? null : _text["Unavailable.NotSentByMe"],
                CommandIds.ReplyAll or CommandIds.MessageReplyAll => facts.CanReplyAll ? null : _text["Unavailable.NoOtherRecipients"],
                _ => null,
            };
        }

        return null;
    }

    private string? ComposeReason(string commandId, bool format)
    {
        if (_launcher.Active is not { } compose)
        {
            return _text["Unavailable.NoCompose"];
        }

        return commandId switch
        {
            _ when format && compose.IsPlainText => _text["Unavailable.PlainText"],
            CommandIds.ComposePopOut when !compose.IsInline => _text["Unavailable.NotInline"],
            CommandIds.ComposeSend or CommandIds.ComposeSendLater when _send is null => _text["Unavailable.SendNotProvided"],
            CommandIds.ComposeAttach when _files is null => _text["Unavailable.FilesNotProvided"],
            CommandIds.ComposeInsertTemplate when !compose.CanInsertTemplate => _text["Unavailable.TemplatesNotProvided"],
            CommandIds.ComposeAiAssistant or CommandIds.ComposeAiDraft or CommandIds.ComposeAiRewrite or CommandIds.ComposeAiSubject
                when compose.Assistant?.UnavailableReason is { } reason => reason,
            CommandIds.ComposeAiAssistant or CommandIds.ComposeAiDraft or CommandIds.ComposeAiRewrite or CommandIds.ComposeAiSubject
                when compose.Assistant is null => AiStrings.Get("NotConfigured"),
            _ => null,
        };
    }

    private void WithActive(Action<ComposeViewModel> run)
    {
        if (_launcher.Active is { IsClosed: false } compose)
        {
            run(compose);
        }
    }

    private async Task StartAsync(CommandTarget? target, DraftKind kind)
    {
        if (target is not { Items: [MessageTarget message, ..] } || await ResolveSourceAsync(message).ConfigureAwait(true) is not { } source)
        {
            ShowToast(_text["Start.SourceNotFound"]);
            return;
        }

        // 可用性在讀到郵件之前一律視為可用，所以執行時再檢查一次
        if (await LoadFactsAsync(message).ConfigureAwait(true) is { } facts)
        {
            if (facts.IsLocalArchive)
            {
                ShowToast(_text["Unavailable.LocalArchive"]);
                return;
            }

            if (kind == DraftKind.ReplyAll && !facts.CanReplyAll)
            {
                ShowToast(_text["Unavailable.NoOtherRecipients"]);
                return;
            }

            if (kind == DraftKind.Resend && !facts.SentByMe)
            {
                ShowToast(_text["Unavailable.NotSentByMe"]);
                return;
            }
        }

        await _launcher.StartFromMessageAsync(source, kind).ConfigureAwait(true);
    }

    private async Task<MessageId?> ResolveSourceAsync(MessageTarget target)
    {
        if (target.Message is { } message)
        {
            return message;
        }

        return _threads is not null && await _threads.GetThreadAsync(target.Thread, CancellationToken.None).ConfigureAwait(true) is { } thread
            ? ReplyTarget(thread)
            : null;
    }

    private async Task SendAsync(ComposeViewModel compose, ComposeSendAction action)
    {
        if (_send is null || !await compose.SaveNowAsync().ConfigureAwait(true))
        {
            return;
        }

        if (await _send.SendAsync(compose, action, CancellationToken.None).ConfigureAwait(true))
        {
            await compose.CloseAsync().ConfigureAwait(true);
        }
    }

    private async Task AttachAsync(ComposeViewModel compose)
    {
        if (_files?.PickAttachments(compose) is { Count: > 0 } paths)
        {
            await compose.AddFilesAsync(paths).ConfigureAwait(true);
        }
    }

    private MessageFacts? FactsFor(MessageTarget target)
    {
        if (_facts.TryGetValue(target, out MessageFacts? known))
        {
            return known;
        }

        if (_threads is not null && _identities is not null && _loading.Add(target))
        {
            Run(LoadAndNotifyAsync(target));
        }

        return null;
    }

    private async Task LoadAndNotifyAsync(MessageTarget target)
    {
        MessageFacts? facts;
        try
        {
            facts = await LoadFactsAsync(target).ConfigureAwait(true);
        }
        finally
        {
            _loading.Remove(target);
        }

        if (facts is not null)
        {
            Changed?.Invoke(this, EventArgs.Empty);
        }
    }

    /// <summary>讀取郵件的收件者與寄件者，計算能不能全部回覆、是不是由我寄出；讀不到時為 <see langword="null"/>。</summary>
    private async Task<MessageFacts?> LoadFactsAsync(MessageTarget target)
    {
        if (_facts.TryGetValue(target, out MessageFacts? known))
        {
            return known;
        }

        if (_threads is null || _identities is null
            || await _threads.GetThreadAsync(target.Thread, CancellationToken.None).ConfigureAwait(true) is not { } thread)
        {
            return null;
        }

        MessageId? id = target.Message ?? ReplyTarget(thread);
        if (thread.Messages.FirstOrDefault(message => message.Id == id) is not { } found)
        {
            return null;
        }

        MyAddresses me = MyAddresses.From(await _identities.ListAsync().ConfigureAwait(true));
        var source = new SourceMessage(found.Id, thread.Id, thread.Account, found.MessageIdHeader, [], found.From, found.To, found.Cc, found.ReplyTo, thread.Subject, found.Date);
        var facts = new MessageFacts(ReplyRecipients.CanReplyAll(source, me), me.IsMe(found.From), thread.IsLocalArchive);
        if (_facts.Count >= FactsCapacity)
        {
            _facts.Clear();
        }

        _facts[target] = facts;
        return facts;
    }

    private void ShowToast(string message) => _toasts?.Show(new Toast(message));

    private void Run(Task work) => _ = ObserveAsync(work);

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
#pragma warning disable CA1031 // 命令的背景工作失敗不得讓應用程式結束；交給記錄
        catch (Exception exception)
        {
            _reportFailure(exception);
        }
#pragma warning restore CA1031
    }

    private sealed record MessageFacts(bool CanReplyAll, bool SentByMe, bool IsLocalArchive);
}
