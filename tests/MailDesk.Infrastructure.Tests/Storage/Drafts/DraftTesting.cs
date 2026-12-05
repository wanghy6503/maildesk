using Dapper;
using MailDesk.Core.Compose;
using MailDesk.Core.Mailbox;
using MailDesk.Infrastructure.Storage;
using MailDesk.Infrastructure.Storage.Drafts;
using MailDesk.Infrastructure.Storage.Mail;
using MailDesk.Infrastructure.Tests.Storage.Mail;

namespace MailDesk.Infrastructure.Tests.Storage.Drafts;

/// <summary>一個帳號與它的集合。</summary>
internal sealed record TestAccount(AccountId Id, string Address, FolderId Inbox, FolderId? Drafts, FolderId? Sent, FolderId? All, FolderId AllMailView);

/// <summary>草稿儲存測試的輔助方法：帳號、草稿與伺服器上的副本。</summary>
internal static class DraftTesting
{
    private static int _messages;

    /// <summary>不使用標籤的帳號：收件匣、寄件備份與（預設有）草稿資料夾。</summary>
    public static async Task<TestAccount> ImapAsync(this MailFixture fixture, string address = "me@example.com", bool withDrafts = true)
    {
        AccountId account = await fixture.AddAccountAsync(address);
        FolderId inbox = await fixture.CollectionAsync(account, "INBOX", CollectionRole.Inbox);
        FolderId sent = await fixture.CollectionAsync(account, "Sent", CollectionRole.Sent);
        FolderId? drafts = withDrafts ? await fixture.CollectionAsync(account, "Drafts", CollectionRole.Drafts) : null;
        return new TestAccount(account, address, inbox, drafts, sent, null, fixture.Views(account).AllMail);
    }

    /// <summary>使用標籤的帳號：所有郵件資料夾，收件匣與草稿是標籤。</summary>
    public static async Task<TestAccount> GmailAsync(this MailFixture fixture, string address = "gmail@example.com")
    {
        AccountId account = await fixture.AddAccountAsync(address, usesLabels: true);
        FolderId all = await fixture.CollectionAsync(account, "[Gmail]/All Mail", CollectionRole.All);
        FolderId inbox = await fixture.CollectionAsync(account, "INBOX", CollectionRole.Inbox, CollectionKind.Label);
        FolderId drafts = await fixture.CollectionAsync(account, "[Gmail]/Drafts", CollectionRole.Drafts, CollectionKind.Label);
        return new TestAccount(account, address, inbox, drafts, null, all, fixture.Views(account).AllMail);
    }

    /// <summary>帳號身分的識別碼。</summary>
    public static IdentityId AccountIdentity(this MailFixture fixture, AccountId account) =>
        new(fixture.Scalar<long>("SELECT id FROM identity WHERE account_id = @id AND is_account = 1", new { id = account.Value }));

    /// <summary>寫入一份新的編輯中草稿。</summary>
    public static Task<DraftId> CreateDraftAsync(this MailFixture fixture, NewDraft draft) =>
        fixture.WriteAsync(t => fixture.Drafts.Create(t, draft), ChangeOrigin.LocalAction);

    /// <summary>新信：帳號身分、一位收件者、主旨 Hello。</summary>
    public static NewDraft NewMessage(this MailFixture fixture, TestAccount account, string? messageId = null) =>
        new(account.Id, DraftKind.New, messageId ?? $"<draft{Interlocked.Increment(ref _messages)}@example.com>", DraftFormat.Html)
        {
            Identity = fixture.AccountIdentity(account.Id),
            Addresses = new DraftAddresses([new EmailAddress("Alice", "alice@example.com")], [], []),
            Subject = "Hello",
            Document = "{}",
        };

    /// <summary>回覆一封郵件：本機草稿郵件在來源的討論串。</summary>
    public static NewDraft Reply(this MailFixture fixture, TestAccount account, StoredMessage source, string sourceMessageId) =>
        fixture.NewMessage(account) with
        {
            Kind = DraftKind.Reply,
            Subject = "Re: Subject",
            Source = new SourceMessage(
                source.Id,
                source.Thread,
                account.Id,
                sourceMessageId,
                [],
                new EmailAddress(null, "alice@example.com"),
                [new EmailAddress(null, account.Address)],
                [],
                [],
                "Subject",
                MailFixture.Start),
            Thread = source.Thread,
            InReplyTo = sourceMessageId,
            References = [sourceMessageId],
        };

    /// <summary>
    /// 同步看到伺服器上一封郵件：<paramref name="asDraft"/> 時是草稿（不使用標籤的帳號在草稿資料夾、有草稿旗標；使用標籤的帳號在所有郵件、帶草稿標籤），
    /// 否則是寄件備份中的一般郵件。
    /// </summary>
    public static Task<StoredMessage> ServerCopyAsync(this MailFixture fixture, TestAccount account, string messageId, bool asDraft = true, long uid = 0) =>
        fixture.WriteAsync(t =>
        {
            int n = Interlocked.Increment(ref _messages);
            IncomingMessage message = TestMail.Message(
                messageId,
                subject: $"Server copy {n}",
                from: account.Address,
                to: ["alice@example.com"],
                providerMessageId: account.All is null ? null : (900 + n).ToString(System.Globalization.CultureInfo.InvariantCulture));
            StoredMessage stored = fixture.Store.WriteMessage(t, account.Id, message);
            long copy = uid > 0 ? uid : 5000 + n;
            if (account.All is { } all)
            {
                fixture.Store.UpsertPlacement(t, stored.Id, all, 1, copy, PlacementFlagSet.Seen | (asDraft ? PlacementFlagSet.Draft : PlacementFlagSet.None));
                fixture.Store.SetLabels(t, stored.Id, asDraft ? [account.Drafts!.Value] : []);
            }
            else
            {
                FolderId folder = asDraft ? account.Drafts ?? account.Inbox : account.Sent!.Value;
                fixture.Store.UpsertPlacement(t, stored.Id, folder, 1, copy, PlacementFlagSet.Seen | (asDraft ? PlacementFlagSet.Draft : PlacementFlagSet.None));
            }

            return stored;
        });

    /// <summary>草稿的狀態欄位。</summary>
    public static DraftFacts Facts(this MailFixture fixture, DraftId draft) =>
        fixture.Connection.QuerySingle<DraftFacts>(
            """
            SELECT id AS Id, account_id AS Account, state AS State, message_id AS Message, thread_id AS Thread, revision AS Revision,
                   pristine AS Pristine, is_open AS IsOpen, header_message_id AS Header, kind AS Kind, import_html AS ImportHtml,
                   discarded_at AS DiscardedAt, remote_uid AS RemoteUid, remote_state AS RemoteState, identity_id AS Identity
            FROM draft WHERE id = @id
            """,
            new { id = draft.Value });

    public static bool DraftExists(this MailFixture fixture, DraftId draft) =>
        fixture.Scalar<long>("SELECT count(*) FROM draft WHERE id = @id", new { id = draft.Value }) > 0;

    /// <summary>郵件的旗標與是否被取代：(可見, 未讀, 草稿, 被取代, 孤兒)。</summary>
    public static (bool Visible, bool Unread, bool Draft, bool Superseded, bool Orphan) MessageState(this MailFixture fixture, MessageId message)
    {
        (long visible, long unread, long draft, long superseded, long? orphanedAt) = fixture.Connection.QuerySingle<(long, long, long, long, long?)>(
            "SELECT is_visible, is_unread, is_draft, is_superseded, orphaned_at FROM message WHERE id = @id",
            new { id = message.Value });
        return (visible != 0, unread != 0, draft != 0, superseded != 0, orphanedAt is not null);
    }

    /// <summary>討論串的 (郵件數, 草稿數)。</summary>
    public static (long Messages, long Drafts) ThreadCounts(this MailFixture fixture, long thread) =>
        fixture.Connection.QuerySingle<(long, long)>("SELECT message_count, draft_count FROM thread WHERE id = @id", new { id = thread });

    /// <summary>以草稿同步的方式記下一份伺服器副本（草稿同步在之後的工作才實作，這裡直接寫入資料表）。</summary>
    public static Task RecordServerCopyAsync(this MailFixture fixture, DraftId draft, FolderId folder, long uid) =>
        fixture.WriteAsync(t => t.Connection.Execute(
            """
            UPDATE draft SET remote_folder_id = @folder, remote_uid_validity = 1, remote_uid = @uid, remote_state = 'synced', synced_revision = revision
            WHERE id = @id
            """,
            new { folder = folder.Value, uid, id = draft.Value },
            t.Transaction));
}

/// <summary>草稿的狀態欄位。</summary>
#pragma warning disable CA1812 // 由 Dapper 以反射建立
internal sealed class DraftFacts
#pragma warning restore CA1812
{
    public long Id { get; init; }

    public long Account { get; init; }

    public string State { get; init; } = string.Empty;

    public long? Message { get; init; }

    public long? Thread { get; init; }

    public long Revision { get; init; }

    public long Pristine { get; init; }

    public long IsOpen { get; init; }

    public string Header { get; init; } = string.Empty;

    public string Kind { get; init; } = string.Empty;

    public string? ImportHtml { get; init; }

    public long? DiscardedAt { get; init; }

    public long? RemoteUid { get; init; }

    public string RemoteState { get; init; } = string.Empty;

    public long? Identity { get; init; }
}
