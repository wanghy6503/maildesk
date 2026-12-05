using System.Globalization;
using MailDesk.Core.Accounts;
using MailDesk.Core.Mailbox;
using MailDesk.Core.Operations;
using MailDesk.Infrastructure.Storage;
using MailDesk.Infrastructure.Storage.Mail;
using MailDesk.Infrastructure.Storage.Operations;
using MailDesk.Infrastructure.Tests.Storage.Mail;
using Microsoft.Extensions.Logging.Abstractions;

namespace MailDesk.Infrastructure.Tests.Storage.Operations;

/// <summary>
/// 隨機的動作、模擬執行者的狀態轉換與復原交錯之後：日誌的不變條件都成立（對照從頭計算的結果），
/// 而且沒有任何目標被略過時，投影回到動作之前的旗標、成員關係與標籤。
/// 種子固定；失敗時訊息中有種子與到失敗為止的每一步。
/// </summary>
public sealed class UndoPropertyTests
{
    private const int RoundsPerSeed = 20;

    private static readonly OperationFailure Refused = OperationFailure.Of(MailErrorCategory.Data, OperationReasons.FolderReadOnly);

    private static readonly MailActionKind[] Actions =
    [
        MailActionKind.MarkRead,
        MailActionKind.MarkUnread,
        MailActionKind.Star,
        MailActionKind.Unstar,
        MailActionKind.Archive,
        MailActionKind.Delete,
        MailActionKind.MarkJunk,
        MailActionKind.MarkNotJunk,
        MailActionKind.MoveToFolder,
        MailActionKind.AddLabel,
        MailActionKind.RemoveLabel,
    ];

    public static TheoryData<int> Seeds() => [0, 1, 2, 3, 4, 5, 6, 7];

    [Theory]
    [MemberData(nameof(Seeds))]
    public async Task Undoing_a_batch_puts_the_projection_back_when_nothing_was_skipped(int seed)
    {
        for (int offset = 0; offset < 4; offset++)
        {
            await new Scenario((seed * 4) + offset).RunAsync();
        }
    }

    private static CancellationToken Token => TestContext.Current.CancellationToken;

    /// <summary>一次執行：兩個帳號、幾封郵件，接著反覆「動作、推進、復原」。</summary>
    private sealed class Scenario(int seed)
    {
        private readonly Random _random = new(seed);
        private readonly List<string> _log = [];
        private readonly List<ThreadId> _threads = [];
        private readonly List<(AccountId Account, bool UsesLabels, FolderId[] Destinations, FolderId[] Labels)> _accounts = [];
        private long _uids = 1000;

        public async Task RunAsync()
        {
            using var fixture = new MailFixture();
            var undo = new UndoHistory(fixture.Storage, fixture.Operations, NullLogger<UndoHistory>.Instance);
            var operations = new MailOperations(fixture.Storage, fixture.Operations, new MailActionPlanner());
            try
            {
                await SeedAsync(fixture);
                for (int round = 0; round < RoundsPerSeed; round++)
                {
                    _log.Add($"round {round}:");
                    await RoundAsync(fixture, operations, undo);
                    fixture.AssertConsistent();
                }
            }
            catch (Exception error)
            {
                throw new InvalidOperationException($"seed {seed} failed:{Environment.NewLine}{string.Join(Environment.NewLine, _log)}", error);
            }
        }

        private static string Snapshot(MailFixture fixture) =>
            string.Join(
                ";",
                fixture.Query<(long, long, long, long?)>("SELECT id, is_unread, is_starred, orphaned_at FROM message ORDER BY id")
                    .Select(row => string.Create(CultureInfo.InvariantCulture, $"m{row.Item1}:{row.Item2}{row.Item3}{row.Item4 is null}")))
            + "|"
            + string.Join(
                ";",
                fixture.Query<(long, long, long, long)>(
                        "SELECT thread_id, folder_id, message_count, unread_count FROM thread_folder ORDER BY thread_id, folder_id")
                    .Select(row => string.Create(CultureInfo.InvariantCulture, $"t{row.Item1}@{row.Item2}:{row.Item3}/{row.Item4}")));

        /// <summary>一回合：一個隨機動作、隨機推進它的操作，然後復原它。</summary>
        private async Task RoundAsync(MailFixture fixture, MailOperations operations, UndoHistory undo)
        {
            await SettleAsync(fixture);
            string before = Snapshot(fixture);
            MailActionKind kind = Actions[_random.Next(Actions.Length)];
            (AccountId account, bool usesLabels, FolderId[] destinations, FolderId[] labels) = _accounts[_random.Next(_accounts.Count)];

            // 標籤選擇器只列出標籤，不使用標籤的帳號也不提供它，所以不送出介面不會送出的作用對象
            if (!usesLabels && kind is MailActionKind.AddLabel or MailActionKind.RemoveLabel)
            {
                kind = MailActionKind.MoveToFolder;
            }

            FolderId? target = kind switch
            {
                MailActionKind.MoveToFolder => destinations[_random.Next(destinations.Length)],
                MailActionKind.AddLabel or MailActionKind.RemoveLabel => labels[_random.Next(labels.Length)],
                _ => null,
            };
            MailboxView view = View(account, usesLabels, labels);
            ThreadId[] acted = [.. _threads.Where(_ => _random.Next(3) > 0)];
            _log.Add($"  {kind} on {acted.Length} thread(s) in {view.Kind} of account {account.Value}");
            if (acted.Length == 0)
            {
                return;
            }

            OperationOutcome outcome = await operations.PerformAsync(new MailAction(kind, target), view, acted, OperationSource.User, Token);
            UndoEntry? entry = undo.Push(kind, outcome);
            await AdvanceAsync(fixture, outcome.Batch);
            if (entry is null)
            {
                return;
            }

            // 送出中與等待目的地的搬移要等它們繫結，反向操作那時才有目標，所以投影還沒有回到原狀
            int unbound = fixture.Query<long>(
                "SELECT id FROM operation WHERE batch_id = @batch AND state IN ('sending', 'awaiting_destination')",
                new { batch = entry.Batch }).Count;
            UndoOutcome? undone = await undo.UndoAsync(entry.Batch, Token);
            Assert.NotNull(undone);
            _log.Add($"  undid batch {entry.Batch}, {undone.NotRestored} message(s) not restored, {unbound} not bound");
            if (undone.NotRestored == 0 && unbound == 0)
            {
                Assert.Equal(before, Snapshot(fixture));
            }
        }

        /// <summary>
        /// 把日誌清空：能完成的完成、能繫結的繫結，其餘取消。這一回合因此從投影等於已確認狀態開始，
        /// 復原之後才能直接和回合開始時的快照比較。
        /// </summary>
        private async Task SettleAsync(MailFixture fixture)
        {
            for (int guard = 0; guard < 8; guard++)
            {
                List<(long Id, string Kind, long? Epoch)> open = fixture.Query<(long, string, long?)>(
                    "SELECT id, kind, uid_validity FROM operation WHERE state = 'pending' AND uid_validity IS NOT NULL ORDER BY id");
                if (open.Count == 0)
                {
                    break;
                }

                foreach ((long id, string kind, _) in open)
                {
                    if (fixture.State(id) != "pending")
                    {
                        continue;
                    }

                    if (kind == "move")
                    {
                        await MoveAsync(fixture, id, bind: true);
                    }
                    else
                    {
                        await fixture.WriteAsync(t => fixture.Operations.Complete(t, id), ChangeOrigin.LocalAction);
                    }
                }
            }

            foreach (long id in fixture.Query<long>(
                "SELECT id FROM operation WHERE state IN ('pending', 'sending', 'awaiting_destination', 'failed') ORDER BY id DESC"))
            {
                await fixture.WriteAsync(t => fixture.Operations.Cancel(t, id), ChangeOrigin.LocalAction);
            }
        }

        /// <summary>模擬執行者：隨機讓批次中的操作完成、送出中、繫結或失敗。</summary>
        private async Task AdvanceAsync(MailFixture fixture, long? batch)
        {
            if (batch is not { } id)
            {
                return;
            }

            foreach ((long operation, string kind, long? epoch) in fixture.Query<(long, string, long?)>(
                "SELECT id, kind, uid_validity FROM operation WHERE batch_id = @batch AND state = 'pending' ORDER BY id",
                new { batch = id }))
            {
                // 目標是待定副本的操作要等產生它的搬移繫結，這裡不推進它
                if (epoch is null)
                {
                    continue;
                }

                int choice = _random.Next(5);
                _log.Add($"  advance {kind} operation {operation} with {choice}");
                if (choice == 0)
                {
                    await fixture.WriteAsync(t => fixture.Operations.Fail(t, operation, Refused), ChangeOrigin.LocalAction);
                }
                else if (choice == 1)
                {
                    continue;
                }
                else if (kind == "move")
                {
                    await MoveAsync(fixture, operation, bind: choice > 2);
                }
                else
                {
                    await fixture.WriteAsync(t => fixture.Operations.Complete(t, operation), ChangeOrigin.LocalAction);
                }
            }
        }

        /// <summary>把一個搬移送出，並視情況在目的地繫結；繫結的副本沿用來源副本的旗標。</summary>
        private async Task MoveAsync(MailFixture fixture, long operation, bool bind)
        {
            await fixture.WriteAsync(t => fixture.Operations.BeginSending(t, operation, destinationUidNext: 900), ChangeOrigin.LocalAction);
            if (!bind)
            {
                return;
            }

            (long folder, long epoch, long destination) = fixture.Query<(long, long, long)>(
                "SELECT folder_id, uid_validity, destination_id FROM operation WHERE id = @id", new { id = operation }).Single();
            // 每個目標在目的地各出現一份副本，與伺服器搬移同一封郵件的多份副本時相同
            List<(long Message, long Flags)> flags = fixture.Query<(long, long)>(
                "SELECT t.message_id, coalesce(p.flags, 0) FROM operation_target t"
                + " LEFT JOIN placement p ON p.message_id = t.message_id AND p.folder_id = @folder AND p.uid_validity = @epoch AND p.uid = t.uid"
                + " WHERE t.operation_id = @id ORDER BY t.uid",
                new { id = operation, folder, epoch });

            await fixture.WriteAsync(t => fixture.Operations.MoveLeftSource(t, operation), ChangeOrigin.LocalAction);
            var bound = new Dictionary<MessageId, IReadOnlyList<BoundCopy>>();
            foreach ((long message, long set) in flags)
            {
                long uid = ++_uids;
                bound[new MessageId(message)] = [.. bound.GetValueOrDefault(new MessageId(message)) ?? [], new BoundCopy(1, uid)];
                await fixture.WriteAsync(t => fixture.Store.UpsertPlacement(
                    t, new MessageId(message), new FolderId(destination), 1, uid, (PlacementFlagSet)set));
            }

            await fixture.WriteAsync(t => fixture.Operations.BindMove(t, operation, bound), ChangeOrigin.LocalAction);
        }

        private MailboxView View(AccountId account, bool usesLabels, FolderId[] collections) => _random.Next(4) switch
        {
            0 => new MailboxView(MailboxViewKind.UnifiedInbox),
            1 => new MailboxView(MailboxViewKind.AllMail),
            2 => new MailboxView(MailboxViewKind.Starred),
            _ => new MailboxView(usesLabels ? MailboxViewKind.Label : MailboxViewKind.Folder, account, collections[_random.Next(collections.Length)]),
        };

        private async Task SeedAsync(MailFixture fixture)
        {
            foreach (bool usesLabels in (bool[])[false, true])
            {
                AccountId account = await fixture.AddAccountAsync(usesLabels ? "gmail@example.com" : "me@example.com", usesLabels);
                CollectionKind kind = usesLabels ? CollectionKind.Label : CollectionKind.Folder;
                FolderId inbox = await fixture.CollectionAsync(account, "INBOX", CollectionRole.Inbox, kind);
                FolderId archive = await fixture.CollectionAsync(
                    account, usesLabels ? "[Gmail]/All Mail" : "Archive", usesLabels ? CollectionRole.All : CollectionRole.Archive);
                FolderId junk = await fixture.CollectionAsync(account, "Junk", CollectionRole.Junk);
                FolderId trash = await fixture.CollectionAsync(account, "Trash", CollectionRole.Trash);
                FolderId work = await fixture.CollectionAsync(account, "Work", CollectionRole.General, kind);
                _accounts.Add((account, usesLabels, [work, archive, junk, trash], [inbox, work]));

                for (int i = 0; i < 3; i++)
                {
                    IncomingMessage message = usesLabels
                        ? TestMail.Message($"<{account.Value}-{i}@test>", providerMessageId: $"{i}", providerThreadId: $"{i}")
                        : TestMail.Message($"<{account.Value}-{i}@test>");
                    // 使用標籤的帳號的郵件都在所有郵件，收件匣是標籤
                    StoredMessage stored = await fixture.DeliverAsync(
                        account,
                        usesLabels || i == 0 ? archive : inbox,
                        message,
                        uid: ++_uids,
                        flags: i == 2 ? PlacementFlagSet.Seen : PlacementFlagSet.None);
                    if (usesLabels)
                    {
                        await fixture.WriteAsync(t => fixture.Store.SetLabels(t, stored.Id, i == 0 ? [work] : [inbox]));
                    }

                    _threads.Add(stored.Thread);
                }
            }
        }
    }
}
