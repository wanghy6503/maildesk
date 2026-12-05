using System.Diagnostics;
using System.Globalization;
using MailDesk.Core.Mailbox;
using MailDesk.Core.Operations;
using MailDesk.Core.Sync;
using MailDesk.Infrastructure.Folders;
using MailDesk.Infrastructure.Protocols.Imap;
using MailDesk.Infrastructure.Storage.Mail;
using MailDesk.Infrastructure.Storage.Operations;
using MailDesk.Infrastructure.Tests.Storage.Mail;
using Microsoft.Extensions.Logging.Abstractions;

namespace MailDesk.Infrastructure.Tests.Folders;

/// <summary>
/// 粗略的量測：一萬封的合成資料中有 2,000 個未讀的討論串，全部標為已讀（讀出未讀的討論串、讀取事實、
/// 以策略產生操作、在一個交易中寫入批次與操作、重算被動到的郵件與討論串）所花的時間。
/// 只在明確要求時執行，結果寫在測試輸出；直接執行測試組件才看得到輸出：
/// <c>MailDesk.Infrastructure.Tests.exe --filter-class "*MarkAllReadBenchmark" --explicit only --show-live-output on</c>。
/// </summary>
public sealed class MarkAllReadBenchmark
{
    private const int MessageCount = 10_000;
    private const int UnreadThreads = 2_000;
    private const int BatchSize = 50;

    /// <summary>預算：一次涵蓋整個資料夾的動作，使用者等一下可以接受，但不能讓介面停住好幾秒。</summary>
    private static readonly TimeSpan Budget = TimeSpan.FromSeconds(2);

    [Fact(Explicit = true)]
    public async Task Marking_two_thousand_unread_threads_read_commits_within_the_budget_on_ten_thousand_messages()
    {
        using var fixture = new MailFixture();
        AccountId account = await fixture.AddAccountAsync();
        FolderId inbox = await fixture.CollectionAsync(account, "INBOX", CollectionRole.Inbox);
        await SeedAsync(fixture, account, inbox);
        Assert.Equal(UnreadThreads, fixture.Counts(inbox).Unread);
        var folders = new FolderManagement(
            fixture.Storage,
            fixture.Storage,
            fixture.Store,
            new MailOperations(fixture.Storage, fixture.Operations, new MailActionPlanner()),
            fixture.Operations,
            new NoSync(),
            new NoRunner(),
            NullLogger<FolderManagement>.Instance);

        var stopwatch = Stopwatch.StartNew();
        OperationOutcome outcome = await folders.MarkAllReadAsync(FolderTarget.ForCollection(account, inbox), TestContext.Current.CancellationToken);
        TimeSpan elapsed = stopwatch.Elapsed;

        Assert.Equal(UnreadThreads, outcome.Changed.Count);
        Assert.Equal(0, fixture.Counts(inbox).Unread);
        TestContext.Current.TestOutputHelper?.WriteLine(string.Create(
            CultureInfo.InvariantCulture,
            $"marking {UnreadThreads} unread thread(s) read over {MessageCount} messages committed in {elapsed.TotalMilliseconds:F1} ms"));
        Assert.True(elapsed < Budget, $"marking everything read took {elapsed.TotalMilliseconds:F1} ms, over the {Budget.TotalMilliseconds:F0} ms budget");
        fixture.AssertConsistent();
    }

    /// <summary>每三封一串、每封一份在收件匣的副本；前 2,000 個討論串的第一封未讀，其他都已讀。</summary>
    private static async Task SeedAsync(MailFixture fixture, AccountId account, FolderId inbox)
    {
        for (int start = 0; start < MessageCount; start += BatchSize)
        {
            int first = start;
            await fixture.WriteAsync(t =>
            {
                for (int i = first; i < first + BatchSize; i++)
                {
                    IncomingMessage message = TestMail.Message(
                        $"<m{i}@bench>",
                        subject: $"Subject {i / 3}",
                        from: $"sender{i % 50}@example.com",
                        received: MailFixture.Start.AddMinutes(-i),
                        inReplyTo: i % 3 == 0 ? null : [$"<m{i - 1}@bench>"],
                        references: i % 3 == 0 ? null : [$"<m{i - (i % 3)}@bench>", $"<m{i - 1}@bench>"],
                        parts: [new MessagePart("1", "text/plain", PartRole.Body)]);
                    StoredMessage stored = fixture.Store.WriteMessage(t, account, message);
                    bool unread = i % 3 == 0 && i / 3 < UnreadThreads;
                    fixture.Store.UpsertPlacement(t, stored.Id, inbox, 1, i + 1, unread ? PlacementFlagSet.None : PlacementFlagSet.Seen);
                }
            });
        }
    }

    private sealed class NoSync : IMailSyncService
    {
        public IReadOnlyList<AccountSyncStatus> Statuses => [];

        public AccountSyncStatus? StatusOf(AccountId account) => null;

        public IDisposable Subscribe(Action<AccountSyncStatus> handler) => throw new NotSupportedException();

        public Task StartAccountAsync(AccountId account, CancellationToken cancellationToken = default) => throw new NotSupportedException();

        public Task StopAccountAsync(AccountId account, AccountStopReason reason, CancellationToken cancellationToken = default) => throw new NotSupportedException();

        public void SyncNow(AccountId account) => throw new NotSupportedException();

        public void Retry(AccountId account) => throw new NotSupportedException();

        public void SettingsChanged(AccountId account) => throw new NotSupportedException();

        public void SystemResumed() => throw new NotSupportedException();
    }

    private sealed class NoRunner : FolderCommandRunner
    {
        public override Task<T> RunAsync<T>(AccountId account, Func<ImapSession, CancellationToken, Task<T>> command, CancellationToken cancellationToken) =>
            throw new NotSupportedException();
    }
}
