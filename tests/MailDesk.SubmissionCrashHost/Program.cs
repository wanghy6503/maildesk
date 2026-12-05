using Dapper;
using MailDesk.Core.Compose;
using MailDesk.Core.Mailbox;
using MailDesk.Core.Sending;
using MailDesk.Infrastructure.Sending;
using MailDesk.Infrastructure.Storage;
using MailDesk.Infrastructure.Storage.Content;
using MailDesk.Infrastructure.Storage.Mail;
using Microsoft.Extensions.Logging.Abstractions;

namespace MailDesk.SubmissionCrashHost;

/// <summary>
/// 以產品的寫入者、郵件儲存與寄送狀態機在一個新的設定檔目錄中凍結一筆寄送並開始提交，停在情境指定的位置後
/// 在標準輸出寫一行 <see cref="Protocol.Paused"/> 並無限期等待，讓測試在那個位置強制終止程序，再以產品的程式碼檢查重啟後的狀態。
/// 不連線任何伺服器：提交中的那一段就是寄送工作者建立 SMTP 連線與傳送的位置。
/// 用法：<c>MailDesk.SubmissionCrashHost &lt;情境&gt; &lt;設定檔目錄&gt;</c>。
/// </summary>
internal static class Program
{
    private static readonly byte[] Snapshot =
        "From: me@example.com\r\nTo: bob@example.org\r\nSubject: Crash\r\nMessage-ID: <crash@example.com>\r\n\r\nBody\r\n"u8.ToArray();

    public static async Task<int> Main(string[] args)
    {
        if (args.Length != 2)
        {
            await Console.Error.WriteLineAsync("Usage: MailDesk.SubmissionCrashHost <scenario> <profile directory>");
            return 2;
        }

        string scenario = args[0];
        if (scenario is not (Protocol.PauseInBegin or Protocol.PauseWhileSubmitting))
        {
            await Console.Error.WriteLineAsync($"Unknown scenario {scenario}");
            return 2;
        }

        string root = args[1];
        Directory.CreateDirectory(root);
        var connections = new StorageConnectionFactory(Path.Combine(root, Protocol.DatabaseFile));
        new MigrationRunner(connections, Path.Combine(root, "backups"), StorageSchema.Migrations, TimeProvider.System, NullLogger<MigrationRunner>.Instance).Migrate();

        var mail = new MailStore(TimeProvider.System);
        using var writer = new StorageWriter(connections, [mail], TimeProvider.System, NullLogger<StorageWriter>.Instance);
        using var reader = new StorageReader(connections);
        using var notifier = new SubmissionChangeNotifier(writer, writer);
        var store = new SubmissionStore(new HostDraftParticipant(), notifier, TimeProvider.System, NullLogger<SubmissionStore>.Instance);
        var service = new SubmissionService(writer, reader, store, TimeProvider.System);

        // 與產品的凍結相同：快照先寫入內容檔案區，之後的交易才參照它
        var content = new ContentStore(Path.Combine(root, Protocol.ContentDirectory), NullLogger<ContentStore>.Instance);
        StoredContent snapshot = await content.WriteAsync(Snapshot, CancellationToken.None);
        SubmissionId submission = await writer.ExecuteAsync(
            WritePriority.Interactive,
            ChangeOrigin.LocalAction,
            t => store.Create(t, Freeze(t, mail, snapshot)),
            CancellationToken.None);

        if (scenario == Protocol.PauseInBegin)
        {
            await writer.ExecuteAsync(
                WritePriority.Interactive,
                ChangeOrigin.LocalAction,
                t =>
                {
                    store.Begin(t, submission);
                    Signal(Protocol.Paused);
                    Thread.Sleep(Timeout.Infinite);
                },
                CancellationToken.None);
        }
        else
        {
            if (await service.BeginAsync(submission, CancellationToken.None) is not SubmissionStarted)
            {
                await Console.Error.WriteLineAsync("The submission did not start.");
                return 3;
            }

            // 提交中已經寫入；寄送工作者在這裡建立連線並傳送內容，程序在這段期間被強制終止
            Signal(Protocol.Paused);
            await Task.Delay(Timeout.Infinite, CancellationToken.None);
        }

        // 每個情境都在暫停的位置被終止，不會走到這裡
        await Console.Error.WriteLineAsync("The scenario finished without being killed.");
        return 3;
    }

    /// <summary>新增帳號與一份編輯中的草稿，傳回凍結它們的寄送請求。</summary>
    private static NewSubmission Freeze(IWriteTransaction transaction, MailStore mail, StoredContent snapshot)
    {
        AccountId account = mail.AddAccount(transaction, new NewAccount("me@example.com", "Crash", AccountProvider.Imap));
        long identity = transaction.Connection.ExecuteScalar<long>(
            "SELECT id FROM identity WHERE account_id = @account",
            new { account = account.Value },
            transaction.Transaction);
        long draft = transaction.Connection.ExecuteScalar<long>(
            "INSERT INTO draft (account_id, identity_id, kind, header_message_id, created_at, updated_at) VALUES (@account, @identity, 'new', '<crash@example.com>', 0, 0) RETURNING id",
            new { account = account.Value, identity },
            transaction.Transaction);
        return new NewSubmission
        {
            Draft = new DraftId(draft),
            Account = account,
            Identity = new IdentityId(identity),
            Content = snapshot.Hash,
            Size = snapshot.Length,
            Envelope = new SubmissionEnvelope("me@example.com", ["bob@example.org"]),
            MessageId = "<crash@example.com>",
            Subject = "Crash",
            Recipients = [new EmailAddress(null, "bob@example.org")],
        };
    }

    private static void Signal(string line)
    {
        Console.Out.WriteLine(line);
        Console.Out.Flush();
    }

    /// <summary>草稿參與者的最小實作：只轉換草稿的狀態，足以讓凍結與開始提交照產品的路徑執行。</summary>
    private sealed class HostDraftParticipant : IDraftSubmissionParticipant
    {
        public void MarkSubmitted(IWriteTransaction transaction, DraftId draft) => Transition(transaction, draft, "editing", "submitted");

        public void ReturnToEditing(IWriteTransaction transaction, DraftId draft) => Transition(transaction, draft, "submitted", "editing");

        public void CompleteSent(IWriteTransaction transaction, DraftId draft) =>
            transaction.Connection.Execute("DELETE FROM draft WHERE id = @id", new { id = draft.Value }, transaction.Transaction);

        private static void Transition(IWriteTransaction transaction, DraftId draft, string from, string to)
        {
            if (transaction.Connection.Execute(
                    "UPDATE draft SET state = @to WHERE id = @id AND state = @from",
                    new { id = draft.Value, from, to },
                    transaction.Transaction) != 1)
            {
                throw new InvalidOperationException($"The draft is not {from}.");
            }
        }
    }
}
