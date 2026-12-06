using MailDesk.Core.Invites;
using MailDesk.Core.Mailbox;
using MailDesk.Core.Reading;
using MailDesk.Presentation.Feedback;
using MailDesk.Presentation.Localization;

namespace MailDesk.Presentation.Reading;

/// <summary>閱讀區的會議邀請卡片：讀取每封郵件的邀請、回覆、匯出、地點的連結與前往較新的版本。</summary>
public sealed partial class ReadingViewModel
{
    private readonly StringTable _inviteText = InviteStrings.Table;
    private readonly IMessageInvites? _invites;
    private ReadingInviteCardBuilder? _inviteCardBuilder;
    private Action<ThreadId>? _openThread;

    /// <summary>較新的版本在同一個討論串時，要求閱讀頁捲到那張卡片（卡片已展開）。</summary>
    public event EventHandler<ReadingCardEventArgs>? ScrollToCardRequested;

    /// <summary>
    /// 開啟另一個討論串（例如在獨立閱讀視窗中）；邀請較新的版本在其他討論串時以它前往。設定後重新產生邀請卡片。
    /// 沒有設定時，較新的版本在其他討論串的提示沒有「前往」。
    /// </summary>
    public Action<ThreadId>? OpenThread
    {
        get => _openThread;
        set
        {
            _openThread = value;
            foreach (ReadingMessageState state in Displayed().Where(state => state.Invite is not null).ToList())
            {
                UpdateInviteCard(state);
            }
        }
    }

    private ReadingInviteCardBuilder InviteCards => _inviteCardBuilder ??= new ReadingInviteCardBuilder(_timeProvider);

    /// <summary>
    /// 一封郵件的邀請地點的網址（地點整段是 <c>http</c> 或 <c>https</c> 的網址時）；沒有時為 <see langword="null"/>。
    /// 外觀層以它經連結的確認開啟：網址取自閱讀區自己的資料，不採用頁面送來的值。
    /// </summary>
    public string? InviteLink(MessageId message) =>
        Find(message)?.Invite?.Invite.Location is { Length: > 0 } location && ReadingInviteCardBuilder.IsWebLink(location) ? location.Trim() : null;

    /// <summary>
    /// 執行邀請卡片上的一個動作。回覆先以確認對話框說明會以哪個位址寄給誰，確認後經寄送的管線送出，卡片顯示結果；
    /// 匯出把行事曆檔存到開啟用的暫存資料夾（加上網際網路區域的來源標記）再交給系統的預設程式；
    /// 前往較新的版本時，同一個討論串的就地展開並捲到它，其他討論串以 <see cref="OpenThread"/> 開啟。
    /// 地點的連結由外觀層經連結的確認開啟（<see cref="InviteLink"/>），這裡不處理。郵件沒有邀請時不做任何事。
    /// </summary>
    public async Task InviteActionAsync(MessageId message, ReadingInviteAction action, CancellationToken cancellationToken)
    {
        if (Find(message) is not { Invite: { } invite } state || _invites is null || state.InviteBusy)
        {
            return;
        }

        switch (action)
        {
            case ReadingInviteAction.Accept:
                await ReplyToInviteAsync(state, invite, InviteAnswer.Accepted, cancellationToken);
                break;
            case ReadingInviteAction.Tentative:
                await ReplyToInviteAsync(state, invite, InviteAnswer.Tentative, cancellationToken);
                break;
            case ReadingInviteAction.Decline:
                await ReplyToInviteAsync(state, invite, InviteAnswer.Declined, cancellationToken);
                break;
            case ReadingInviteAction.Export:
                await ExportInviteAsync(state, invite, cancellationToken);
                break;
            case ReadingInviteAction.ShowNewer when invite.Newer is { } newer:
                await ShowNewerAsync(newer, cancellationToken);
                break;
            default:
                break;
        }
    }

    /// <summary>
    /// 讀取討論串中每一封郵件（草稿除外）的邀請，更新有變化的卡片。每次讀取討論串都重新讀取：
    /// 同一個討論串或主辦人的新郵件可能讓舊的邀請有了較新的版本，或答案在別處改變了。
    /// </summary>
    private async Task LoadInvitesAsync(CancellationToken cancellationToken)
    {
        if (_invites is null)
        {
            return;
        }

        foreach (MessageId message in Displayed().Where(state => !state.Message.IsDraft).Select(state => state.Id).ToList())
        {
            MessageInvite? invite = await _invites.GetAsync(message, cancellationToken);
            if (Find(message) is not { } state || (invite is null && state.Invite is null))
            {
                continue;
            }

            state.Invite = invite;
            UpdateInviteCard(state);
        }
    }

    /// <summary>以目前的邀請與進行狀態重新產生卡片並通知外觀層。</summary>
    private void UpdateInviteCard(ReadingMessageState state)
    {
        state.InviteCard = state.Invite is { } invite
            ? InviteCards.Build(invite, new ReadingInviteContext(_thread, _openThread is not null, state.InviteBusy, state.InviteNote))
            : null;
        RaiseCardChanged(state);
    }

    private async Task ReplyToInviteAsync(ReadingMessageState state, MessageInvite invite, InviteAnswer answer, CancellationToken cancellationToken)
    {
        if (invite.ReplyTarget is not { } target || !await ConfirmReplyAsync(target, answer))
        {
            return;
        }

        // 說明文字以我在與會者中的名稱稱呼自己；沒有名稱時用回覆的位址
        string who = invite.Invite.Attendees
            .FirstOrDefault(attendee => string.Equals(attendee.Person.Address, target.IdentityAddress, StringComparison.OrdinalIgnoreCase))?.Person.Name
            ?? target.IdentityAddress;
        var request = new InviteReplyRequest(state.Id, answer, InviteCards.Subject(answer, invite.Invite), InviteCards.Body(answer, who, invite.Invite));
        state.InviteBusy = true;
        state.InviteNote = null;
        UpdateInviteCard(state);
        try
        {
            InviteReplyResult result = await _invites!.ReplyAsync(request, cancellationToken);
            state.InviteNote = result.Status switch
            {
                InviteReplyStatus.Queued => _inviteText.Format("NoteReplyQueued", target.Organizer.Address),
                InviteReplyStatus.IdentityUnavailable => _inviteText["NoteReplyIdentityUnavailable"],
                InviteReplyStatus.NoInvite => _inviteText["NoteReplyNoInvite"],
                _ => _inviteText["NoteReplyFailed"],
            };
            if (result.Status == InviteReplyStatus.Queued && await _invites.GetAsync(state.Id, cancellationToken) is { } updated)
            {
                state.Invite = updated;
            }
        }
        finally
        {
            state.InviteBusy = false;
            UpdateInviteCard(state);
        }
    }

    /// <summary>寄出之前一律確認：說明以哪個位址把什麼答案寄給誰；不是與會者時另外說明。預設是取消。</summary>
    private async Task<bool> ConfirmReplyAsync(InviteReplyTarget target, InviteAnswer answer)
    {
        string message = _inviteText.Format("ConfirmMessage", target.IdentityAddress, InviteCards.AnswerLabel(answer), target.Organizer.Address);
        if (!target.IsAttendee)
        {
            message = _inviteText.Format("ConfirmNotAttendee", message);
        }

        ConfirmationResult result = await _confirmations.ConfirmAsync(new ConfirmationRequest(_inviteText["ConfirmTitle"], message, _inviteText["ConfirmSend"]));
        return result.Choice == ConfirmationChoice.Primary;
    }

    private async Task ExportInviteAsync(ReadingMessageState state, MessageInvite invite, CancellationToken cancellationToken)
    {
        string fileName = AttachmentFileNames.ForDisk(invite.Invite.Summary.Length > 0 ? invite.Invite.Summary + ".ics" : null, _inviteText["ExportDefaultName"]);
        state.InviteNote = null;
        try
        {
            string path = await _files.WriteAsync(
                _files.CreateOpenFolder(),
                fileName,
                async (stream, token) =>
                {
                    // 讀不到行事曆檔時中止寫入：檔案系統的實作在失敗時刪除寫了一半的檔案
                    if (!await _invites!.ExportAsync(state.Id, stream, token))
                    {
                        throw new IOException("The calendar file is not available.");
                    }
                },
                cancellationToken);
            if (!_files.Open(path))
            {
                state.InviteNote = _inviteText["NoteExportFailed"];
            }
        }
        catch (IOException)
        {
            state.InviteNote = _inviteText["NoteExportFailed"];
        }
        catch (UnauthorizedAccessException)
        {
            state.InviteNote = _inviteText["NoteExportFailed"];
        }

        UpdateInviteCard(state);
    }

    private async Task ShowNewerAsync(InviteNewerVersion newer, CancellationToken cancellationToken)
    {
        if (newer.Thread == _thread)
        {
            if (Find(newer.Message) is { } target && Displayed().Contains(target))
            {
                await SetExpandedAsync(newer.Message, expanded: true, cancellationToken);
                ScrollToCardRequested?.Invoke(this, new ReadingCardEventArgs(newer.Message));
            }

            return;
        }

        _openThread?.Invoke(newer.Thread);
    }
}
