using System.Text;
using Dapper;
using MailDesk.Core.Mailbox;
using MailDesk.Core.Operations;
using MailDesk.Core.Rules;
using MailDesk.Infrastructure.Mime;
using MailDesk.Infrastructure.Protocols.Imap;
using MailDesk.Infrastructure.Rules;
using MailDesk.Infrastructure.Storage;
using MailDesk.Infrastructure.Storage.Content;
using MailDesk.Infrastructure.Storage.Mail;
using MailDesk.Infrastructure.Storage.Operations;
using MailDesk.Infrastructure.Sync;
using MailDesk.Infrastructure.Tests.Mime;
using MailDesk.Infrastructure.Tests.Storage;
using MailDesk.Infrastructure.Tests.Storage.Core;
using Microsoft.Data.Sqlite;
using Microsoft.Extensions.Logging.Abstractions;
using MimeKit;

namespace MailDesk.Infrastructure.Tests.Rules;

/// <summary>一個帳號與它的集合：收件匣、封存、垃圾桶、垃圾郵件、寄件備份、草稿與兩個一般的集合。</summary>
/// <param name="Account">帳號。</param>
/// <param name="UsesLabels">帳號使用標籤。</param>
/// <param name="Inbox">收件匣（使用標籤的帳號是收件匣標籤）。</param>
/// <param name="Arrival">新郵件寫入的資料夾：收件匣，使用標籤的帳號是所有郵件。</param>
/// <param name="Archive">封存（使用標籤的帳號是所有郵件）。</param>
/// <param name="Trash">垃圾桶。</param>
/// <param name="Projects">一般的資料夾（使用標籤的帳號是一般的標籤）。</param>
/// <param name="Work">另一個一般的資料夾或標籤。</param>
/// <param name="Sent">寄件備份。</param>
internal sealed record TestMailbox(
    AccountId Account,
    bool UsesLabels,
    FolderId Inbox,
    FolderId Arrival,
    FolderId Archive,
    FolderId Trash,
    FolderId Projects,
    FolderId Work,
    FolderId Sent);

/// <summary>
/// 規則的測試環境：記憶體中的資料庫（郵件儲存與記錄新到達郵件的參與者依桌面程式的順序登錄）、操作日誌、
/// 規則的儲存與執行、暫存目錄中的內容檔案區，以及只在測試推進時前進的時間。
/// </summary>
internal sealed class RuleFixture : IDisposable
{
    public static readonly DateTimeOffset Start = new(2026, 12, 1, 8, 0, 0, TimeSpan.Zero);

    private readonly StorageScratch _scratch = new();
    private uint _nextUid = 100;
    private ulong _nextGmailId = 1_000;

    /// <param name="regexTimeout">正規表示式的上限；測試逾時時傳入極短的上限。</param>
    /// <param name="participants">登錄在規則之後的其他交易參與者（例如讓交易失敗的參與者）。</param>
    public RuleFixture(TimeSpan? regexTimeout = null, params ITransactionParticipant[] participants)
    {
        Time = new ManualTimeProvider(Start);
        Store = new MailStore(Time);
        Recorder = new RuleArrivalRecorder(Time);
        Storage = new TestStorage([Store, Recorder, .. participants]);
        Log = new OperationLog(Time);
        Operations = new MailOperations(Storage, Log, new MailActionPlanner());
        Rules = new RuleStore(Storage, Storage, Time);
        Content = new ContentStore(Path.Combine(_scratch.Root, "content"), NullLogger<ContentStore>.Instance);
        RegexTimeout = regexTimeout;
        Engine = NewEngine();
    }

    public ManualTimeProvider Time { get; }

    public MailStore Store { get; }

    public RuleArrivalRecorder Recorder { get; }

    public TestStorage Storage { get; }

    public OperationLog Log { get; }

    public MailOperations Operations { get; }

    public RuleStore Rules { get; }

    public ContentStore Content { get; }

    public TimeSpan? RegexTimeout { get; }

    public RuleEngine Engine { get; }

    public SqliteConnection Connection => Storage.Connection;

    private static CancellationToken Token => TestContext.Current.CancellationToken;

    /// <summary>新的規則執行，與 <see cref="Engine"/> 共用儲存（模擬重新啟動）。</summary>
    public RuleEngine NewEngine() =>
        new(Storage, Storage, Storage, Rules, Operations, Recorder, Content, new BodyTextDecoder(NullLogger<BodyTextDecoder>.Instance), Time, NullLogger<RuleEngine>.Instance, RegexTimeout);

    public Task<T> WriteAsync<T>(Func<IWriteTransaction, T> work, ChangeOrigin origin = ChangeOrigin.Sync) =>
        Storage.ExecuteAsync(WritePriority.Sync, origin, work, Token);

    public T Scalar<T>(string sql, object? parameters = null) => Connection.ExecuteScalar<T>(sql, parameters)!;

    public List<T> Query<T>(string sql, object? parameters = null) => Connection.Query<T>(sql, parameters).AsList();

    /// <summary>建立帳號與它的集合；<paramref name="address"/> 是帳號本身的位址。</summary>
    public Task<TestMailbox> MailboxAsync(bool usesLabels = false, string address = "me@example.com") =>
        WriteAsync(t =>
        {
            AccountId account = Store.AddAccount(t, new NewAccount(address, "Me", usesLabels ? AccountProvider.Gmail : AccountProvider.Imap));
            Store.SetUsesLabels(t, account, usesLabels);
            FolderId Folder(string path, CollectionRole role) => Store.UpsertCollection(t, account, CollectionKind.Folder, path, "/", role);
            FolderId Label(string path, CollectionRole role) => Store.UpsertCollection(t, account, CollectionKind.Label, path, "/", role);
            if (!usesLabels)
            {
                FolderId inbox = Folder("INBOX", CollectionRole.Inbox);
                Folder("Junk", CollectionRole.Junk);
                Folder("Drafts", CollectionRole.Drafts);
                return new TestMailbox(
                    account,
                    false,
                    inbox,
                    inbox,
                    Folder("Archive", CollectionRole.Archive),
                    Folder("Trash", CollectionRole.Trash),
                    Folder("Projects", CollectionRole.General),
                    Folder("Work", CollectionRole.General),
                    Folder("Sent", CollectionRole.Sent));
            }

            FolderId all = Folder("[Gmail]/All Mail", CollectionRole.All);
            Folder("[Gmail]/Spam", CollectionRole.Junk);
            Label("[Gmail]/Drafts", CollectionRole.Drafts);
            return new TestMailbox(
                account,
                true,
                Label("INBOX", CollectionRole.Inbox),
                all,
                all,
                Folder("[Gmail]/Trash", CollectionRole.Trash),
                Label("Projects", CollectionRole.General),
                Label("Work", CollectionRole.General),
                Label("[Gmail]/Sent Mail", CollectionRole.Sent));
        });

    /// <summary>
    /// 以同步的寫入路徑寫入一封郵件：<paramref name="arrivals"/> 時是新郵件步驟在初次同步已完成的資料夾寫入的（新到達），
    /// 否則像回補。使用標籤的帳號寫入所有郵件，<paramref name="labels"/> 預設是收件匣標籤。
    /// </summary>
    public Task<StoredMessage> ArriveAsync(
        TestMailbox mailbox,
        MimeMessage mime,
        bool arrivals = true,
        FolderId? folder = null,
        ImapFlagSet flags = ImapFlagSet.None,
        string[]? labels = null)
    {
        uint uid = _nextUid++;
        FullMessageSummary summary = MimeTesting.Summary(mime, uid) with { Flags = flags };
        LabelDirectory? directory = null;
        if (mailbox.UsesLabels)
        {
            directory = Labels(mailbox);
            summary = summary with
            {
                GmailMessageId = _nextGmailId++,
                GmailThreadId = _nextGmailId++,
                Labels = [.. (labels ?? ["\\Inbox"]).Select(GmailLabel.Classify)],
            };
        }

        var writer = new FolderSyncWriter(Store, mailbox.Account, folder ?? mailbox.Arrival, uidValidity: 1, directory, arrivals);
        return WriteAsync(t => writer.WriteMessage(t, summary, IncomingMessageMapper.Map(summary)));
    }

    /// <summary>以同一份摘要再寫入一次（例如同步重送同一封郵件）。</summary>
    public Task<StoredMessage> ArriveAgainAsync(TestMailbox mailbox, MimeMessage mime, uint uid, FolderId? folder = null)
    {
        FullMessageSummary summary = MimeTesting.Summary(mime, uid);
        var writer = new FolderSyncWriter(Store, mailbox.Account, folder ?? mailbox.Arrival, uidValidity: 1, null, arrivals: true);
        return WriteAsync(t => writer.WriteMessage(t, summary, IncomingMessageMapper.Map(summary)));
    }

    /// <summary>寫入郵件每個內文部分的內容（UTF-8 的文字），與下載完成時相同。</summary>
    public async Task WriteBodyAsync(MessageId message, string text)
    {
        StoredContent stored = await Content.WriteAsync(Encoding.UTF8.GetBytes(text), Token);
        List<string> sections = Query<string>("SELECT section FROM message_part WHERE message_id = @id AND role = 'body'", new { id = message.Value });
        Assert.NotEmpty(sections);
        await WriteAsync(t =>
        {
            foreach (string section in sections)
            {
                Store.WritePartContent(t, message, section, stored.Hash.Value, stored.Length);
            }

            return true;
        });
    }

    /// <summary>新增一條規則。</summary>
    public Task<MailRule> RuleAsync(
        TestMailbox mailbox,
        string name,
        RuleCondition[] conditions,
        RuleAction[] actions,
        bool stop = false,
        RuleMatchMode mode = RuleMatchMode.All) =>
        Rules.CreateAsync(
            mailbox.Account,
            new RuleDefinition { Name = name, Conditions = conditions, Actions = actions, StopProcessing = stop, MatchMode = mode },
            Token);

    /// <summary>郵件的評估狀態：(狀態, 等待內文, 規則版本, 符合的規則 JSON)；沒有紀錄時為 <see langword="null"/>。</summary>
    public (string State, long AwaitingBody, long? Version, string? Matched)? Evaluation(MessageId message) =>
        Query<(string, long, long?, string?)>(
                "SELECT state, awaiting_body, rules_version, matched_rules FROM rule_evaluation WHERE message_id = @id",
                new { id = message.Value })
            .Select(row => ((string, long, long?, string?)?)row)
            .SingleOrDefault();

    /// <summary>所有批次：(動作, 討論串數, 來源, 規則名稱)，依建立的順序。</summary>
    public List<(string Action, long Threads, string Source, string? Rule)> Batches() =>
        Query<(string, long, string, string?)>("SELECT action, thread_count, source, rule_name FROM operation_batch ORDER BY id");

    /// <summary>郵件投影後所在的集合（副本的資料夾與標籤）。</summary>
    public HashSet<long> Locations(MessageId message)
    {
        HashSet<long> folders = [.. Query<long>(
            "SELECT folder_id FROM thread_folder WHERE thread_id = (SELECT thread_id FROM message WHERE id = @id)",
            new { id = message.Value })];
        return folders;
    }

    /// <summary>討論串投影後是否在集合中。</summary>
    public bool InCollection(ThreadId thread, FolderId collection) =>
        Scalar<long>("SELECT count(*) FROM thread_folder WHERE thread_id = @thread AND folder_id = @folder", new { thread = thread.Value, folder = collection.Value }) > 0;

    /// <summary>郵件投影後的旗標：(未讀, 星號)。</summary>
    public (bool Unread, bool Starred) Flags(MessageId message) =>
        Query<(long, long)>("SELECT is_unread, is_starred FROM message WHERE id = @id", new { id = message.Value })
            .Select(row => (row.Item1 != 0, row.Item2 != 0))
            .Single();

    public long Version(AccountId account) => Scalar<long>("SELECT rules_version FROM account WHERE id = @id", new { id = account.Value });

    public void Dispose()
    {
        Engine.Dispose();
        Storage.Dispose();
        _scratch.Dispose();
    }

    /// <summary>一封測試郵件。</summary>
    public static MimeMessage Mail(
        string subject,
        string from = "alice@example.com",
        string fromName = "Alice",
        string to = "me@example.com",
        string? text = "Hello",
        string? html = null,
        string? attachment = null,
        string? replyTo = null)
    {
        var message = new MimeMessage();
        message.From.Add(new MailboxAddress(fromName, from));
        message.To.Add(MailboxAddress.Parse(to));
        if (replyTo is not null)
        {
            message.ReplyTo.Add(MailboxAddress.Parse(replyTo));
        }

        message.Subject = subject;
        message.MessageId = Guid.NewGuid().ToString("N") + "@example.com";
        message.Date = Start;
        var builder = new BodyBuilder { TextBody = html is null ? text : null, HtmlBody = html };
        if (attachment is not null)
        {
            builder.Attachments.Add(attachment, Encoding.UTF8.GetBytes("attachment"));
        }

        message.Body = builder.ToMessageBody();
        return message;
    }

    private LabelDirectory Labels(TestMailbox mailbox)
    {
        Dictionary<string, FolderId> byPath = Query<(string, long)>(
                "SELECT path, id FROM folder WHERE account_id = @account AND kind = 'label'", new { account = mailbox.Account.Value })
            .ToDictionary(row => row.Item1, row => new FolderId(row.Item2));
        return new LabelDirectory(byPath, new Dictionary<GmailSystemLabel, FolderId> { [GmailSystemLabel.Inbox] = mailbox.Inbox }, "/");
    }
}

/// <summary>可以讓下一個交易在提交前失敗的交易參與者。</summary>
internal sealed class FailingParticipant : ITransactionParticipant
{
    public bool FailNext { get; set; }

    public void BeforeCommit(IWriteTransaction transaction)
    {
        if (FailNext)
        {
            FailNext = false;
            throw new InvalidOperationException("The transaction fails on purpose.");
        }
    }
}
