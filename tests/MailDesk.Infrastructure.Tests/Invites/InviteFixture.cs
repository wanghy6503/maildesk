using System.Text;
using Dapper;
using MailDesk.Core.Compose;
using MailDesk.Core.Mailbox;
using MailDesk.Core.Sending;
using MailDesk.Infrastructure.Invites;
using MailDesk.Infrastructure.Invites.Calendar;
using MailDesk.Infrastructure.Storage.Identities;
using MailDesk.Infrastructure.Storage.Mail;
using MailDesk.Infrastructure.Tests.Compose;
using MailDesk.Infrastructure.Tests.Sending.Freezing;
using Microsoft.Extensions.Logging.Abstractions;
using MimeKit;
using MessagePart = MailDesk.Infrastructure.Storage.Mail.MessagePart;

namespace MailDesk.Infrastructure.Tests.Invites;

/// <summary>
/// 邀請服務的測試環境：凍結的測試環境（記憶體中的資料庫、暫存的內容檔案區、可以切換離線的假伺服器、真正的草稿儲存、
/// MIME 組裝、寄送的狀態機與凍結），加上以資料庫的身分表實作的寄件身分。帳號是 me@example.com。
/// </summary>
internal sealed class InviteFixture : IAsyncDisposable
{
    private byte _random = 50;
    private long _uid;

    private InviteFixture(FreezeFixture freeze, ComposeAccount account, Func<TimeProvider, InviteCalendarPlanner>? calendar)
    {
        Freeze = freeze;
        Account = account;
        Invites = new StorageMessageInvites(
            Compose.Storage,
            Compose.Storage,
            Compose.Server,
            new StorageIdentityDirectory(Compose.Storage),
            Compose.Drafts,
            freeze.Freezer,
            Compose.Content,
            Compose.Time,
            Fill,
            NullLogger<StorageMessageInvites>.Instance,
            calendar?.Invoke(Compose.Time));
    }

    public FreezeFixture Freeze { get; }

    public ComposeFixture Compose => Freeze.Compose;

    public ComposeAccount Account { get; }

    public StorageMessageInvites Invites { get; }

    public static CancellationToken Token => TestContext.Current.CancellationToken;

    /// <param name="calendar">建立行事曆的部分（以測試環境的時間）；沒有時邀請服務沒有行事曆的部分。</param>
    public static async Task<InviteFixture> CreateAsync(Func<TimeProvider, InviteCalendarPlanner>? calendar = null)
    {
        var freeze = new FreezeFixture();
        ComposeAccount account = await freeze.Compose.AccountAsync("me@example.com", "林雨晴");
        return new InviteFixture(freeze, account, calendar);
    }

    /// <summary>
    /// 一封收到的邀請郵件：純文字內文（部分 1）與 <c>multipart/alternative</c> 中的行事曆（部分 2，角色是其他）；
    /// <paramref name="attachment"/> 為真時另有同一份內容的 <c>invite.ics</c> 附件（部分 3）。內容在假伺服器上，還沒有下載。
    /// </summary>
    public async Task<StoredMessage> ReceiveAsync(
        string calendar,
        string from = "organizer@example.org",
        string? inReplyTo = null,
        bool attachment = false,
        bool inline = true,
        string subject = "邀請：產品週會")
    {
        long uid = ++_uid;
        string messageId = $"<invite{uid}@example.org>";
        List<MessagePart> parts = [new MessagePart("1", "text/plain", PartRole.Body) { Charset = "utf-8" }];
        if (inline)
        {
            parts.Add(new MessagePart("2", "text/calendar", PartRole.Other) { Charset = "utf-8" });
        }

        if (attachment)
        {
            parts.Add(new MessagePart("3", "application/ics", PartRole.Attachment) { FileName = "invite.ics" });
        }

        StoredMessage stored = await Compose.WriteAsync(t =>
        {
            StoredMessage written = Compose.Store.WriteMessage(t, Account.Id, new IncomingMessage
            {
                MessageIdHeader = messageId,
                InReplyTo = inReplyTo is null ? [] : [inReplyTo],
                References = inReplyTo is null ? [] : [inReplyTo],
                Subject = subject,
                Addresses = new MessageAddresses
                {
                    From = [new EmailAddress("王主辦", from)],
                    To = [new EmailAddress("林雨晴", Account.Address)],
                },
                Date = ComposeFixture.Start.AddMinutes(uid),
                ReceivedAt = ComposeFixture.Start.AddMinutes(uid),
                Parts = parts,
            });
            Compose.Store.UpsertPlacement(t, written.Id, Account.Inbox, 1, uid, PlacementFlagSet.None);
            return written;
        });
        byte[] bytes = Encoding.UTF8.GetBytes(calendar);
        Compose.Server.Put(stored.Id, "1", Encoding.UTF8.GetBytes("請參加產品週會。"));
        Compose.Server.Put(stored.Id, "2", bytes);
        Compose.Server.Put(stored.Id, "3", bytes);
        return stored;
    }

    /// <summary>帳號的另一個身分（別名）。</summary>
    public Task<IdentityId> AliasAsync(string address, string displayName = "業務窗口") =>
        Compose.WriteAsync(t => new IdentityId(t.Connection.ExecuteScalar<long>(
            "INSERT INTO identity (account_id, address, display_name, sort_order, created_at) VALUES (@account, @address, @displayName, 1, 0) RETURNING id",
            new { account = Account.Id.Value, address, displayName },
            t.Transaction)));

    /// <summary>一筆寄送的快照解析成的郵件。</summary>
    public MimeMessage Snapshot(SubmissionId submission) => Freeze.Snapshot(Freeze.Submission(submission).ContentHash);

    /// <summary>邀請郵件在本機記錄的答案；沒有時為 <see langword="null"/>。</summary>
    public (string Response, string Uid, long Sequence, long? Submission)? Response(MessageId message) =>
        Compose.Query<(string, string, long, long?)>(
            "SELECT response, uid, sequence, submission_id FROM invite_response WHERE message_id = @id",
            new { id = message.Value }).Cast<(string, string, long, long?)?>().SingleOrDefault();

    public async ValueTask DisposeAsync()
    {
        Invites.Dispose();
        await Freeze.DisposeAsync();
    }

    private void Fill(Span<byte> buffer)
    {
        for (int i = 0; i < buffer.Length; i++)
        {
            buffer[i] = _random++;
        }
    }
}
