using MailDesk.Core.Mailbox;
using MailDesk.Infrastructure.Storage;
using MailDesk.Infrastructure.Storage.Mail;

namespace MailDesk.Infrastructure.Tests.Storage.Lists;

/// <summary>
/// 隨機操作的性質測試：寫入、搬移、改旗標、移動收件匣角色、載入更多與時間的推進任意交錯，
/// 每次去抖動結束後，呼叫端依序套用載入結果與變動得到的範圍，都等於重新開啟的查詢讀出的清單開頭。
/// 種子固定；失敗時訊息中有種子、檢視與到失敗為止的每一步。
/// </summary>
public sealed class LiveQueryPropertyTests
{
    private const int StepsPerSeed = 40;

    public static TheoryData<int> SeedBlocks() => [0, 1, 2, 3];

    /// <summary>每個區塊 25 個種子，共 100 個種子。</summary>
    [Theory]
    [MemberData(nameof(SeedBlocks))]
    public async Task The_applied_range_equals_a_fresh_query_after_every_settled_random_step(int block)
    {
        for (int seed = block * 25; seed < (block + 1) * 25; seed++)
        {
            await new Scenario(seed).RunAsync(StepsPerSeed);
        }
    }

    private sealed class Scenario(int seed)
    {
        private static readonly ThreadFilter[] Filters = [ThreadFilter.All, ThreadFilter.All, ThreadFilter.Unread, ThreadFilter.Starred];

        private readonly Random _random = new(seed);
        private readonly List<string> _log = [];
        private readonly List<(StoredMessage Message, string Name, int Account)> _messages = [];
        private readonly HashSet<(MessageId Message, FolderId Folder)> _placements = [];
        private readonly List<(AccountId Id, List<FolderId> Folders)> _accounts = [];
        private int _names;

        public async Task RunAsync(int steps)
        {
            using var fixture = new ListFixture();
            MailboxView view = default!;
            try
            {
                await SetUpAsync(fixture);
                view = PickView();
                _log.Add($"view {view.Kind} account={view.Account?.Value} folder={view.Folder?.Value} filter={view.Filter}");
                (IThreadListQuery query, _, ListMirror mirror) = await fixture.OpenAsync(view, _random.Next(1, 4));
                using (query)
                {
                    for (int step = 0; step < steps; step++)
                    {
                        await StepAsync(fixture, query, mirror);
                        if (_random.Next(3) == 0)
                        {
                            _log.Add("settle");
                            fixture.Settle();
                            await Summaries.AssertMatchesFreshAsync(fixture, view, mirror);
                        }
                    }

                    _log.Add("settle");
                    fixture.Settle();
                    await Summaries.AssertMatchesFreshAsync(fixture, view, mirror);
                }
            }
            catch (Exception exception)
            {
                throw new InvalidOperationException(
                    $"Seed {seed} failed:{Environment.NewLine}{string.Join(Environment.NewLine, _log)}{Environment.NewLine}{exception.Message}",
                    exception);
            }
        }

        private async Task SetUpAsync(ListFixture fixture)
        {
            AccountId a = await fixture.Mail.AddAccountAsync("a@example.com");
            AccountId b = await fixture.Mail.AddAccountAsync("b@example.com");
            _accounts.Add((a,
            [
                await fixture.Mail.CollectionAsync(a, "INBOX", CollectionRole.Inbox),
                await fixture.Mail.CollectionAsync(a, "Archive", CollectionRole.Archive),
                await fixture.Mail.CollectionAsync(a, "Trash", CollectionRole.Trash),
                await fixture.Mail.CollectionAsync(a, "Mail"),
            ]));
            _accounts.Add((b,
            [
                await fixture.Mail.CollectionAsync(b, "INBOX", CollectionRole.Inbox),
                await fixture.Mail.CollectionAsync(b, "Archive", CollectionRole.Archive),
            ]));
            for (int i = 0; i < 6; i++)
            {
                await DeliverAsync(fixture, ChangeOrigin.Sync);
            }
        }

        private MailboxView PickView()
        {
            ThreadFilter filter = Filters[_random.Next(Filters.Length)];
            return _random.Next(5) switch
            {
                0 => new MailboxView(MailboxViewKind.UnifiedInbox) { Filter = filter },
                1 => new MailboxView(MailboxViewKind.UnifiedInbox, _accounts[0].Id) { Filter = filter },
                2 => new MailboxView(MailboxViewKind.Folder, _accounts[0].Id, _accounts[0].Folders[1]) { Filter = filter },
                3 => new MailboxView(MailboxViewKind.Starred) { Filter = filter },
                _ => new MailboxView(MailboxViewKind.AllMail) { Filter = filter },
            };
        }

        private async Task StepAsync(ListFixture fixture, IThreadListQuery query, ListMirror mirror)
        {
            ChangeOrigin origin = _random.Next(2) == 0 ? ChangeOrigin.LocalAction : ChangeOrigin.Sync;
            switch (_random.Next(9))
            {
                case 0:
                case 1:
                    await DeliverAsync(fixture, origin);
                    break;
                case 2:
                    await ReplyAsync(fixture, origin);
                    break;
                case 3:
                    await CopyAsync(fixture, origin);
                    break;
                case 4:
                case 5:
                    await RemoveAsync(fixture, origin);
                    break;
                case 6:
                    await FlagAsync(fixture, origin);
                    break;
                case 7:
                    await MoveInboxRoleAsync(fixture);
                    break;
                default:
                    int count = _random.Next(1, 4);
                    _log.Add($"load more {count}");
                    mirror.Append(await query.LoadMoreAsync(count, TestContext.Current.CancellationToken));
                    break;
            }

            int elapsed = _random.Next(0, 80);
            _log.Add($"advance {elapsed} ms");
            fixture.Time.Advance(TimeSpan.FromMilliseconds(elapsed));
        }

        private async Task DeliverAsync(ListFixture fixture, ChangeOrigin origin)
        {
            int account = _random.Next(_accounts.Count);
            FolderId folder = RandomFolder(account);
            string name = $"m{++_names}";
            int minute = _random.Next(0, 120);
            PlacementFlagSet flags = RandomFlags();
            _log.Add($"deliver {name} to account {account} folder {folder.Value} at {minute} with {flags} ({origin})");
            StoredMessage stored = await fixture.DeliverAsync(_accounts[account].Id, folder, name, minute, flags, origin: origin);
            _messages.Add((stored, name, account));
            _placements.Add((stored.Id, folder));
        }

        private async Task ReplyAsync(ListFixture fixture, ChangeOrigin origin)
        {
            (_, string original, int account) = _messages[_random.Next(_messages.Count)];
            FolderId folder = RandomFolder(account);
            string name = $"m{++_names}";
            int minute = _random.Next(0, 120);
            PlacementFlagSet flags = RandomFlags();
            _log.Add($"reply {name} to {original} in folder {folder.Value} at {minute} with {flags} ({origin})");
            StoredMessage stored = await fixture.DeliverAsync(_accounts[account].Id, folder, name, minute, flags, replyTo: original, origin: origin);
            _messages.Add((stored, name, account));
            _placements.Add((stored.Id, folder));
        }

        private async Task CopyAsync(ListFixture fixture, ChangeOrigin origin)
        {
            (StoredMessage message, string name, int account) = _messages[_random.Next(_messages.Count)];
            FolderId folder = RandomFolder(account);
            if (!_placements.Add((message.Id, folder)))
            {
                return;
            }

            PlacementFlagSet flags = RandomFlags();
            _log.Add($"copy {name} to folder {folder.Value} with {flags} ({origin})");
            await fixture.CopyAsync(message, folder, flags, origin);
        }

        private async Task RemoveAsync(ListFixture fixture, ChangeOrigin origin)
        {
            if (_placements.Count == 0)
            {
                return;
            }

            (MessageId message, FolderId folder) = _placements.ElementAt(_random.Next(_placements.Count));
            _placements.Remove((message, folder));
            (StoredMessage stored, string name, _) = _messages.Single(m => m.Message.Id == message);
            _log.Add($"remove {name} from folder {folder.Value} ({origin})");
            await fixture.RemoveAsync(stored, folder, origin);
        }

        private async Task FlagAsync(ListFixture fixture, ChangeOrigin origin)
        {
            if (_placements.Count == 0)
            {
                return;
            }

            (MessageId message, FolderId folder) = _placements.ElementAt(_random.Next(_placements.Count));
            (StoredMessage stored, string name, _) = _messages.Single(m => m.Message.Id == message);
            PlacementFlagSet flags = RandomFlags();
            _log.Add($"flag {name} in folder {folder.Value} as {flags} ({origin})");
            await fixture.FlagAsync(stored, folder, flags, origin);
        }

        /// <summary>使用者把第一個帳號的收件匣角色指定給收件匣或另一個一般資料夾。</summary>
        private async Task MoveInboxRoleAsync(ListFixture fixture)
        {
            FolderId target = _accounts[0].Folders[_random.Next(2) == 0 ? 0 : 3];
            _log.Add($"assign the inbox role to folder {target.Value}");
            await fixture.Mail.WriteAsync(t => fixture.Store.AssignRole(t, target, CollectionRole.Inbox), ChangeOrigin.LocalAction);
        }

        private FolderId RandomFolder(int account) => _accounts[account].Folders[_random.Next(_accounts[account].Folders.Count)];

        private PlacementFlagSet RandomFlags() =>
            (_random.Next(2) == 0 ? PlacementFlagSet.Seen : PlacementFlagSet.None) | (_random.Next(4) == 0 ? PlacementFlagSet.Flagged : PlacementFlagSet.None);
    }
}
