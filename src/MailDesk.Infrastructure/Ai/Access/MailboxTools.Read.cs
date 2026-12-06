using System.Globalization;
using System.Text;
using Dapper;
using MailDesk.Core.Ai;
using MailDesk.Core.Ai.Access;
using MailDesk.Core.Ai.Proposals;
using MailDesk.Core.Compose;
using MailDesk.Core.Compose.Recipients;
using MailDesk.Core.Mailbox;
using MailDesk.Core.Reading;
using MailDesk.Infrastructure.Storage.Content;
using MailDesk.Infrastructure.Storage.Mail;
using ThreadMessage = MailDesk.Core.Mailbox.ThreadMessage;

namespace MailDesk.Infrastructure.Ai.Access;

// 唯讀的工具：帳號、資料夾、討論串與郵件的內容、附件、寄件身分、聯絡人與提案的狀態
public sealed partial class MailboxTools
{
    /// <summary>文字附件最多讀取的位元組數；超過的部分不讀，結果標示截斷。</summary>
    private const int MaxAttachmentBytes = 2 * 1024 * 1024;

    private async ValueTask<ToolRun> ListAccountsAsync(Call call, CancellationToken cancellationToken)
    {
        if (!MailboxToolArguments.TryParse(call.Arguments, out NoArguments? _, out string? error))
        {
            return Invalid(error);
        }

        string accounts = MailSql.JsonArray(MailboxAccessRules.Accounts(call.Grant));
        List<(long Id, string Name, string Address, long UsesLabels)> rows = await _reader.ReadAsync(
            (connection, transaction) => connection.Query<(long, string, string, long)>(
                "SELECT id, display_name, address, uses_labels FROM account WHERE id IN (SELECT value FROM json_each(@accounts)) ORDER BY sort_order, id",
                new { accounts },
                transaction).AsList(),
            cancellationToken).ConfigureAwait(false);

        var output = new MailboxToolOutput();
        output.Line(rows.Count == 0
            ? "No account is open to you."
            : string.Create(CultureInfo.InvariantCulture, $"Accounts you may access ({rows.Count}):"));
        foreach ((long id, string name, string address, long usesLabels) in rows)
        {
            string account = MailboxToolIds.Format(new AccountId(id));
            output.Line($"- {account} (uses labels: {(usesLabels != 0 ? "yes" : "no")})");
            output.Fence(AiDataFence.Data, account, $"Name: {MailboxToolOutput.OneLine(name)}\nAddress: {MailboxToolOutput.OneLine(address)}");
        }

        return Allowed(output, rows.Count, string.Empty);
    }

    private async ValueTask<ToolRun> ListFoldersAsync(Call call, CancellationToken cancellationToken)
    {
        if (!MailboxToolArguments.TryParse(call.Arguments, out AccountArguments? arguments, out string? error))
        {
            return Invalid(error);
        }

        if (!MailboxToolIds.TryParseAccount(arguments.Account, out AccountId account))
        {
            return Denied("account=<malformed>");
        }

        string summary = "account=" + MailboxToolIds.Format(account);
        HashSet<long> excluded = MailboxAccessRules.Excluded(call.Grant);
        List<(long Id, string Kind, string Role, string Path)>? folders = await _reader.ReadAsync(
            (connection, transaction) => MailboxAccessRules.AccountAllowed(connection, transaction, call.Grant, account)
                ? connection.Query<(long, string, string, string)>(
                    "SELECT id, kind, role, path FROM folder WHERE account_id = @account AND kind IN ('folder', 'label') ORDER BY kind, path, id",
                    new { account = account.Value },
                    transaction).Where(row => !excluded.Contains(row.Item1)).ToList()
                : null,
            cancellationToken).ConfigureAwait(false);
        if (folders is null)
        {
            return Denied(summary);
        }

        var output = new MailboxToolOutput();
        output.Line(string.Create(CultureInfo.InvariantCulture, $"Folders and labels of {MailboxToolIds.Format(account)} that you may access ({folders.Count}):"));
        foreach ((long id, string kind, string role, string path) in folders)
        {
            string folder = MailboxToolIds.Format(new FolderId(id));
            output.Line($"- {folder} ({kind}{(role == MailSql.GeneralRole ? string.Empty : ", role: " + role)})");
            output.Fence(AiDataFence.Data, folder, MailboxToolOutput.OneLine(path));
        }

        return Allowed(output, folders.Count, summary);
    }

    private async ValueTask<ToolRun> GetThreadAsync(Call call, CancellationToken cancellationToken)
    {
        if (!MailboxToolArguments.TryParse(call.Arguments, out ThreadArguments? arguments, out string? error))
        {
            return Invalid(error);
        }

        int start = arguments.Start ?? 0;
        int limit = arguments.Limit ?? MailboxToolCatalog.DefaultThreadLimit;
        if (start is < 0 or > MailboxToolCatalog.MaxThreadStart)
        {
            return Invalid(string.Create(CultureInfo.InvariantCulture, $"start must be between 0 and {MailboxToolCatalog.MaxThreadStart}"));
        }

        if (limit is < 1 or > MailboxToolCatalog.MaxThreadLimit)
        {
            return Invalid(string.Create(CultureInfo.InvariantCulture, $"limit must be between 1 and {MailboxToolCatalog.MaxThreadLimit}"));
        }

        if (!MailboxToolIds.TryParseThread(arguments.Thread, out ThreadId thread))
        {
            return Denied("thread=<malformed>");
        }

        string summary = string.Create(CultureInfo.InvariantCulture, $"thread={MailboxToolIds.Format(thread)} start={start} limit={limit}");
        ThreadContent? content = await ReadAllowedThreadAsync(call.Grant, thread, cancellationToken).ConfigureAwait(false);
        if (content is null)
        {
            return Denied(summary);
        }

        if (start >= content.Messages.Count)
        {
            return Invalid(string.Create(CultureInfo.InvariantCulture, $"start must be less than the number of messages in the thread ({content.Messages.Count})"));
        }

        List<ThreadMessage> page = [.. content.Messages.Skip(start).Take(limit)];
        var output = new MailboxToolOutput();
        output.Cite(content.Id);
        AppendThreadHeader(output, content, string.Create(
            CultureInfo.InvariantCulture,
            $"messages {start + 1}-{start + page.Count} of {content.Messages.Count}, oldest first"));
        Dictionary<long, string> subjects = await ReadSubjectsAsync(page, cancellationToken).ConfigureAwait(false);
        foreach (ThreadMessage message in page)
        {
            await AppendMessageAsync(output, content, message, subjects, cancellationToken).ConfigureAwait(false);
        }

        if (start + page.Count < content.Messages.Count)
        {
            output.Line(string.Create(CultureInfo.InvariantCulture, $"More messages follow; call get_thread with start={start + page.Count}."));
        }

        return Allowed(output, page.Count, summary);
    }

    private async ValueTask<ToolRun> GetMessageAsync(Call call, CancellationToken cancellationToken)
    {
        if (!MailboxToolArguments.TryParse(call.Arguments, out MessageArguments? arguments, out string? error))
        {
            return Invalid(error);
        }

        if (!MailboxToolIds.TryParseMessage(arguments.Message, out MessageId message))
        {
            return Denied("message=<malformed>");
        }

        string summary = "message=" + MailboxToolIds.Format(message);
        (ThreadContent Thread, ThreadMessage Message)? found = await ReadAllowedMessageAsync(call.Grant, message, cancellationToken).ConfigureAwait(false);
        if (found is not { } item)
        {
            return Denied(summary);
        }

        var output = new MailboxToolOutput();
        output.Cite(item.Thread.Id);
        AppendThreadHeader(output, item.Thread, "one message");
        Dictionary<long, string> subjects = await ReadSubjectsAsync([item.Message], cancellationToken).ConfigureAwait(false);
        await AppendMessageAsync(output, item.Thread, item.Message, subjects, cancellationToken).ConfigureAwait(false);
        return Allowed(output, 1, summary);
    }

    private async ValueTask<ToolRun> ListAttachmentsAsync(Call call, CancellationToken cancellationToken)
    {
        if (!MailboxToolArguments.TryParse(call.Arguments, out MessageArguments? arguments, out string? error))
        {
            return Invalid(error);
        }

        if (!MailboxToolIds.TryParseMessage(arguments.Message, out MessageId message))
        {
            return Denied("message=<malformed>");
        }

        string summary = "message=" + MailboxToolIds.Format(message);
        (ThreadContent Thread, ThreadMessage Message)? found = await ReadAllowedMessageAsync(call.Grant, message, cancellationToken).ConfigureAwait(false);
        if (found is not { } item)
        {
            return Denied(summary);
        }

        IReadOnlyList<AttachmentInfo> attachments = item.Message.Attachments;
        var output = new MailboxToolOutput();
        output.Cite(item.Thread.Id);
        output.Cite(message);
        output.Line(string.Create(
            CultureInfo.InvariantCulture,
            $"Attachments of {MailboxToolIds.Format(message)} in thread {MailboxToolIds.Format(item.Thread.Id)} ({attachments.Count}):"));
        for (int index = 0; index < attachments.Count; index++)
        {
            AttachmentInfo attachment = attachments[index];
            string id = MailboxToolIds.Format(new MailboxAttachmentId(message, index + 1));
            output.Line(string.Create(
                CultureInfo.InvariantCulture,
                $"- {id} ({MailboxToolOutput.MediaType(attachment.ContentType)}, {attachment.Size} bytes, {(attachment.IsDownloaded ? "downloaded" : "not downloaded")})"));
            output.Fence(AiDataFence.Email, id, MailboxToolOutput.OneLine(attachment.FileName));
        }

        return Allowed(output, attachments.Count, summary);
    }

    private async ValueTask<ToolRun> GetAttachmentTextAsync(Call call, CancellationToken cancellationToken)
    {
        if (!MailboxToolArguments.TryParse(call.Arguments, out AttachmentArguments? arguments, out string? error))
        {
            return Invalid(error);
        }

        if (!MailboxToolIds.TryParseAttachment(arguments.Attachment, out MailboxAttachmentId attachmentId))
        {
            return Denied("attachment=<malformed>");
        }

        string id = MailboxToolIds.Format(attachmentId);
        string summary = "attachment=" + id;
        (ThreadContent Thread, ThreadMessage Message)? found = await ReadAllowedMessageAsync(call.Grant, attachmentId.Message, cancellationToken).ConfigureAwait(false);
        if (found is not { } item || attachmentId.Ordinal > item.Message.Attachments.Count)
        {
            return Denied(summary);
        }

        AttachmentInfo attachment = item.Message.Attachments[attachmentId.Ordinal - 1];
        string mediaType = MailboxToolOutput.MediaType(attachment.ContentType);
        if (attachment.IsMessage || !mediaType.StartsWith("text/", StringComparison.Ordinal))
        {
            return new ToolRun(
                MailboxToolOutcome.Error,
                $"The attachment {id} is not a text attachment ({mediaType}); only text/* attachments can be read.",
                0,
                [],
                [],
                null,
                summary);
        }

        var output = new MailboxToolOutput();
        output.Cite(item.Thread.Id);
        output.Cite(attachmentId.Message);
        string heading = string.Create(
            CultureInfo.InvariantCulture,
            $"Attachment {id} ({mediaType}, {attachment.Size} bytes) of message {MailboxToolIds.Format(attachmentId.Message)} in thread {MailboxToolIds.Format(item.Thread.Id)}:");
        (string? text, bool truncatedBytes) = attachment.IsDownloaded
            ? await ReadAttachmentTextAsync(item.Thread, item.Message, attachment, mediaType, cancellationToken).ConfigureAwait(false)
            : (null, false);
        if (text is null)
        {
            output.Line(heading);
            output.Fence(AiDataFence.Email, id, "File name: " + MailboxToolOutput.OneLine(attachment.FileName));
            output.Line($"The attachment {id} is not downloaded, so its text is not available. MailDesk does not download it for this request.");
            return Allowed(output, 0, summary);
        }

        (string shown, bool truncated) = MailboxToolOutput.Truncate(text, MailboxToolCatalog.MaxAttachmentCharacters);
        output.Line(heading);
        output.Fence(AiDataFence.Email, id, "File name: " + MailboxToolOutput.OneLine(attachment.FileName) + "\n\n" + shown);
        if (truncated || truncatedBytes)
        {
            output.Line(string.Create(
                CultureInfo.InvariantCulture,
                $"[The text of {id} was truncated: only the first {shown.Length} characters are shown.]"));
        }

        return Allowed(output, 1, summary);
    }

    private async ValueTask<ToolRun> GetIdentitiesAsync(Call call, CancellationToken cancellationToken)
    {
        if (!MailboxToolArguments.TryParse(call.Arguments, out NoArguments? _, out string? error))
        {
            return Invalid(error);
        }

        HashSet<long> accounts = MailboxAccessRules.Accounts(call.Grant);
        List<SendingIdentity> identities = accounts.Count == 0
            ? []
            : [.. (await _identities.ListAsync(cancellationToken).ConfigureAwait(false)).Where(identity => accounts.Contains(identity.Account.Value))];
        var output = new MailboxToolOutput();
        output.Line(string.Create(CultureInfo.InvariantCulture, $"Sending identities of the accounts you may access ({identities.Count}):"));
        foreach (SendingIdentity identity in identities)
        {
            string account = MailboxToolIds.Format(identity.Account);
            output.Line($"- identity of {account}{(identity.IsAccountIdentity ? " (the account's own address)" : " (alias)")}");
            output.Fence(
                AiDataFence.Data,
                account,
                $"Name: {MailboxToolOutput.OneLine(identity.DisplayName)}\nAddress: {MailboxToolOutput.OneLine(identity.Address)}");
        }

        return Allowed(output, identities.Count, string.Empty);
    }

    private async ValueTask<ToolRun> SearchContactsAsync(Call call, CancellationToken cancellationToken)
    {
        if (!MailboxToolArguments.TryParse(call.Arguments, out ContactArguments? arguments, out string? error))
        {
            return Invalid(error);
        }

        string text = arguments.Text.Trim();
        int limit = arguments.Limit ?? MailboxToolCatalog.DefaultContactLimit;
        if (text.Length is 0 or > MailboxToolCatalog.MaxContactTextLength)
        {
            return Invalid(string.Create(CultureInfo.InvariantCulture, $"text must contain 1 to {MailboxToolCatalog.MaxContactTextLength} characters"));
        }

        if (limit is < 1 or > MailboxToolCatalog.MaxContactLimit)
        {
            return Invalid(string.Create(CultureInfo.InvariantCulture, $"limit must be between 1 and {MailboxToolCatalog.MaxContactLimit}"));
        }

        string summary = string.Create(CultureInfo.InvariantCulture, $"limit={limit} text={Clip(text, 200)}");
        List<AccountId> accounts = [.. call.Grant.Accounts.Select(grant => grant.Account)];
        IReadOnlyList<RecipientSuggestion> found = accounts.Count == 0
            ? []
            : await _contacts.FindAsync(accounts, text, limit, cancellationToken).ConfigureAwait(false);
        var output = new MailboxToolOutput();
        output.Line(string.Create(CultureInfo.InvariantCulture, $"Contacts and addresses from correspondence ({found.Count}):"));
        foreach (RecipientSuggestion contact in found)
        {
            output.Line(contact.IsContact ? "- saved contact" : "- address from correspondence");
            output.Fence(
                AiDataFence.Data,
                null,
                $"Name: {MailboxToolOutput.OneLine(contact.DisplayName)}\nAddress: {MailboxToolOutput.OneLine(contact.Address)}");
        }

        return Allowed(output, found.Count, summary);
    }

    private async ValueTask<ToolRun> GetProposalStatusAsync(Call call, CancellationToken cancellationToken)
    {
        if (!MailboxToolArguments.TryParse(call.Arguments, out ProposalStatusArguments? arguments, out string? error))
        {
            return Invalid(error);
        }

        if (!MailboxToolIds.TryParseProposal(arguments.Proposal, out AiProposalId proposal))
        {
            return Denied("proposal=<malformed>");
        }

        string id = MailboxToolIds.Format(proposal);
        AiProposalStatus? status = await _proposals.GetStatusAsync(proposal, call.Origin, cancellationToken).ConfigureAwait(false);
        if (status is not { } known)
        {
            return Denied("proposal=" + id);
        }

        var output = new MailboxToolOutput();
        output.Line($"Proposal {id}: {StatusName(known)}.");
        return Allowed(output, 1, "proposal=" + id);
    }

    /// <summary>
    /// 討論串可以存取時讀出它的內容，並以讀出的資料再確認一次（帳號仍在授權中、沒有郵件位於排除的位置）；
    /// 任何一項不成立時為 <see langword="null"/>。
    /// </summary>
    private async Task<ThreadContent?> ReadAllowedThreadAsync(MailboxGrant grant, ThreadId thread, CancellationToken cancellationToken)
    {
        bool allowed = await _reader.ReadAsync(
            (connection, transaction) => MailboxAccessRules.AllThreadsAllowed(connection, transaction, grant, [thread.Value]),
            cancellationToken).ConfigureAwait(false);
        if (!allowed)
        {
            return null;
        }

        ThreadContent? content = await _threads.GetThreadAsync(thread, cancellationToken).ConfigureAwait(false);
        HashSet<long> excluded = MailboxAccessRules.Excluded(grant);
        return content is not null
            && content.Messages.Count > 0
            && MailboxAccessRules.Accounts(grant).Contains(content.Account.Value)
            && !content.Messages.Any(message => message.Collections.Any(collection => excluded.Contains(collection.Value)))
            ? content
            : null;
    }

    /// <summary>郵件存在、所屬的討論串可以存取時，傳回討論串的內容與那封郵件；否則為 <see langword="null"/>。</summary>
    private async Task<(ThreadContent Thread, ThreadMessage Message)?> ReadAllowedMessageAsync(MailboxGrant grant, MessageId message, CancellationToken cancellationToken)
    {
        ThreadId? thread = await _reader.ReadAsync(
            (connection, transaction) => MailboxAccessRules.ThreadOf(connection, transaction, message),
            cancellationToken).ConfigureAwait(false);
        if (thread is not { } owner || await ReadAllowedThreadAsync(grant, owner, cancellationToken).ConfigureAwait(false) is not { } content)
        {
            return null;
        }

        ThreadMessage? found = content.Messages.FirstOrDefault(m => m.Id == message);
        return found is null ? null : (content, found);
    }

    private static void AppendThreadHeader(MailboxToolOutput output, ThreadContent thread, string range)
    {
        string id = MailboxToolIds.Format(thread.Id);
        output.Line($"Thread {id} in account {MailboxToolIds.Format(thread.Account)} ({range}):");
        output.Fence(AiDataFence.Email, id, "Subject: " + MailboxToolOutput.OneLine(thread.Subject));
    }

    private async Task<Dictionary<long, string>> ReadSubjectsAsync(IReadOnlyList<ThreadMessage> messages, CancellationToken cancellationToken)
    {
        string ids = MailSql.JsonArray(messages.Select(m => m.Id.Value));
        return await _reader.ReadAsync(
            (connection, transaction) => connection.Query<(long, string)>(
                "SELECT id, subject FROM message WHERE id IN (SELECT value FROM json_each(@ids))",
                new { ids },
                transaction).ToDictionary(row => row.Item1, row => row.Item2),
            cancellationToken).ConfigureAwait(false);
    }

    /// <summary>一封郵件：工具產生的說明行，以及圍欄中的標頭、附件檔名與內文；內文的狀態（未下載、截斷）寫在圍欄之後。</summary>
    private async Task AppendMessageAsync(
        MailboxToolOutput output,
        ThreadContent thread,
        ThreadMessage message,
        Dictionary<long, string> subjects,
        CancellationToken cancellationToken)
    {
        string id = MailboxToolIds.Format(message.Id);
        output.Cite(message.Id);
        var flags = new StringBuilder(MailboxToolOutput.Date(message.Date, _time.LocalTimeZone));
        if (message.IsUnread)
        {
            flags.Append(", unread");
        }

        if (message.IsDraft)
        {
            flags.Append(", unsent draft");
        }

        output.Line($"Message {id} ({flags}):");
        var content = new StringBuilder();
        content.Append("From: ").Append(MailboxToolOutput.Address(message.From)).Append('\n');
        if (message.To.Count > 0)
        {
            content.Append("To: ").Append(MailboxToolOutput.Addresses(message.To)).Append('\n');
        }

        if (message.Cc.Count > 0)
        {
            content.Append("Cc: ").Append(MailboxToolOutput.Addresses(message.Cc)).Append('\n');
        }

        content.Append("Subject: ").Append(MailboxToolOutput.OneLine(subjects.GetValueOrDefault(message.Id.Value, thread.Subject))).Append('\n');
        for (int index = 0; index < message.Attachments.Count; index++)
        {
            content.Append("Attachment ")
                .Append(MailboxToolIds.Format(new MailboxAttachmentId(message.Id, index + 1)))
                .Append(": ")
                .Append(MailboxToolOutput.OneLine(message.Attachments[index].FileName))
                .Append('\n');
        }

        string? body = message.Draft is null ? await ReadBodyTextAsync(thread.Account, message, cancellationToken).ConfigureAwait(false) : null;
        (string shown, bool truncated) = MailboxToolOutput.Truncate(body ?? string.Empty, MailboxToolCatalog.MaxBodyCharacters);
        if (shown.Length > 0)
        {
            content.Append('\n').Append(shown);
        }

        output.Fence(AiDataFence.Email, id, content.ToString());
        if (body is null)
        {
            output.Line(message.Draft is null
                ? $"[The body of {id} is not downloaded, so it is not shown.]"
                : $"[{id} is a draft being edited in MailDesk; its text is not shown.]");
        }
        else if (truncated)
        {
            output.Line(string.Create(
                CultureInfo.InvariantCulture,
                $"[The body of {id} was truncated: {shown.Length} of {body.Length} characters are shown.]"));
        }
    }

    /// <summary>
    /// 內文的原文純文字（閱讀的文字服務，不經過台灣繁體的轉換）；內文尚未下載或郵件已不存在時為 <see langword="null"/>。不觸發下載。
    /// </summary>
    private async Task<string?> ReadBodyTextAsync(AccountId account, ThreadMessage message, CancellationToken cancellationToken)
    {
        if (message.Body != BodyAvailability.Available)
        {
            return null;
        }

        BodyReadResult bodies = await _bodies.ReadBodiesAsync(message.Id, cancellationToken).ConfigureAwait(false);
        if (bodies.State != BodyReadState.Available)
        {
            return null;
        }

        var request = new MessageRenderRequest(message.Id, bodies.Bodies, bodies.InlineParts, Context(account, message)) { PlainTextReading = true };
        MessageText text = await _text.GetTextAsync(request, cancellationToken).ConfigureAwait(false);
        return text.Original;
    }

    /// <summary>
    /// 已下載的文字附件的原文純文字：從內容檔案區讀取（最多 <see cref="MaxAttachmentBytes"/> 個位元組）、依字元集解碼，
    /// 再經閱讀的文字服務取得純文字（HTML 轉成文字）。內容不在本機時文字為 <see langword="null"/>。
    /// </summary>
    private async Task<(string? Text, bool TruncatedBytes)> ReadAttachmentTextAsync(
        ThreadContent thread,
        ThreadMessage message,
        AttachmentInfo attachment,
        string mediaType,
        CancellationToken cancellationToken)
    {
        (string? Hash, string? Charset)? part = await _reader.ReadAsync(
            (connection, transaction) => connection.Query<(string?, string?)>(
                "SELECT content_hash, charset FROM message_part WHERE message_id = @message AND section = @section AND role = 'attachment'",
                new { message = message.Id.Value, section = attachment.Section },
                transaction).Select(row => ((string?, string?)?)row).FirstOrDefault(),
            cancellationToken).ConfigureAwait(false);
        if (part is not { } row || !ContentHash.TryParse(row.Hash, out ContentHash hash) || !_content.TryOpenRead(hash, out Stream? stream))
        {
            return (null, false);
        }

        byte[] bytes;
        bool truncated;
        await using (stream.ConfigureAwait(false))
        {
            var buffer = new byte[MaxAttachmentBytes + 1];
            int total = 0;
            int read;
            while (total < buffer.Length && (read = await stream.ReadAsync(buffer.AsMemory(total), cancellationToken).ConfigureAwait(false)) > 0)
            {
                total += read;
            }

            truncated = total > MaxAttachmentBytes;
            bytes = buffer[..Math.Min(total, MaxAttachmentBytes)];
        }

        string decoded = _decoder.Decode(bytes, row.Charset, message.Id, attachment.Section).Text;
        BodyTextFormat format = mediaType == "text/html" ? BodyTextFormat.Html : BodyTextFormat.PlainText;
        var request = new MessageRenderRequest(message.Id, [new BodyText(attachment.Section, format, decoded)], [], Context(thread.Account, message))
        {
            PlainTextReading = true,
        };
        MessageText text = await _text.GetTextAsync(request, cancellationToken).ConfigureAwait(false);
        return (text.Original, truncated);
    }

    /// <summary>取得文字的情境：不取得任何遠端內容，配色不影響文字。</summary>
    private static MessageRenderContext Context(AccountId account, ThreadMessage message) => new(
        account,
        string.IsNullOrEmpty(message.From.Address) ? null : message.From.Address.ToLowerInvariant(),
        message.HasJunkPlacement,
        RemoteContentAllowed: false,
        ShowOriginalColors: false,
        ReaderColorScheme.Light);

    private static string StatusName(AiProposalStatus status) => status switch
    {
        AiProposalStatus.Pending => "pending (waiting for the user to confirm)",
        AiProposalStatus.Accepted => "accepted by the user",
        AiProposalStatus.Rejected => "rejected by the user",
        AiProposalStatus.Expired => "expired without a decision",
        AiProposalStatus.Failed => "accepted, but it could not be carried out",
        _ => "unknown",
    };

    /// <summary>稽核摘要中的文字：單行，最多 <paramref name="limit"/> 個字元。</summary>
    private static string Clip(string text, int limit) => MailboxToolOutput.Truncate(MailboxToolOutput.OneLine(text), limit).Text;
}
