using System.Globalization;
using Dapper;
using MailDesk.Core.Accounts;
using MailDesk.Core.Compose;
using MailDesk.Core.Compose.Identities;
using MailDesk.Core.Mailbox;
using MailDesk.Core.Operations;
using MailDesk.Infrastructure.Storage;
using MailDesk.Infrastructure.Storage.Drafts;
using MailDesk.Infrastructure.Storage.Identities;
using MailDesk.Infrastructure.Storage.Mail;
using MailDesk.Infrastructure.Storage.Operations;
using Microsoft.Data.Sqlite;

namespace MailDesk.Infrastructure.Tests.Storage.Mail;

/// <summary>
/// 隨機操作的性質測試：每一步之後，增量維護的郵件旗標、討論串彙總、成員關係與計數都等於從頭計算的結果，
/// 資料不變條件成立，而且變更集正確記錄了改變的帳號、集合、討論串（含前後所屬的集合）與郵件。
/// 種子固定；失敗時訊息中有種子與到失敗為止的每一步。
/// </summary>
public sealed class MailStorePropertyTests
{
    private const int StepsPerSeed = 40;

    public static TheoryData<int> SeedBlocks() => [0, 1, 2, 3, 4, 5, 6, 7];

    /// <summary>
    /// 每個區塊 25 個種子，共 200 個種子。每個區塊都要真的遇到草稿的各種情形（本機副本在草稿集合與所有郵件檢視集合、
    /// 被取代的伺服器副本（包括被已提交的草稿取代的）、捨棄與提交中的草稿），否則草稿的規則等於沒有被隨機測試涵蓋。
    /// </summary>
    [Theory]
    [MemberData(nameof(SeedBlocks))]
    public async Task Incremental_state_equals_a_from_scratch_computation_after_every_random_step(int block)
    {
        var coverage = new DraftCoverage();
        for (int seed = block * 25; seed < (block + 1) * 25; seed++)
        {
            await new Scenario(seed, coverage).RunAsync(StepsPerSeed);
        }

        Assert.True(coverage.Superseded > 0, "no step had a superseded server copy");
        Assert.True(coverage.SupersededBySubmitted > 0, "no step had a server copy superseded by a submitted draft");
        Assert.True(coverage.LocalCopyInDraftsCollection > 0, "no step had a local copy in a drafts collection");
        Assert.True(coverage.LocalCopyInAllMailView > 0, "no step had a local copy in the all mail view");
        Assert.True(coverage.Discarded > 0, "no step had a discarded draft");
        Assert.True(coverage.Submitted > 0, "no step had a submitted draft");
    }

    /// <summary>各種草稿的情形在每一步之後出現的次數。</summary>
    private sealed class DraftCoverage
    {
        public int Superseded { get; set; }

        public int SupersededBySubmitted { get; set; }

        public int LocalCopyInDraftsCollection { get; set; }

        public int LocalCopyInAllMailView { get; set; }

        public int Discarded { get; set; }

        public int Submitted { get; set; }

        public void Observe(SqliteConnection connection)
        {
            (long superseded, long bySubmitted, long inDrafts, long inAllMail, long discarded, long submitted) = connection.QuerySingle<(long, long, long, long, long, long)>(
                """
                SELECT (SELECT count(*) FROM message WHERE is_superseded = 1),
                       (SELECT count(*) FROM message m WHERE m.is_superseded = 1
                               AND EXISTS (SELECT 1 FROM draft d WHERE d.account_id = m.account_id AND d.header_message_id = m.header_message_id
                                                                   AND d.state = 'submitted')),
                       (SELECT count(*) FROM draft d WHERE d.state = 'editing'
                               AND EXISTS (SELECT 1 FROM folder f WHERE f.account_id = d.account_id AND f.role = 'drafts')),
                       (SELECT count(*) FROM draft d WHERE d.state = 'editing'
                               AND NOT EXISTS (SELECT 1 FROM folder f WHERE f.account_id = d.account_id AND f.role = 'drafts')),
                       (SELECT count(*) FROM draft WHERE state = 'discarded'),
                       (SELECT count(*) FROM draft WHERE state = 'submitted')
                """);
            Superseded += superseded > 0 ? 1 : 0;
            SupersededBySubmitted += bySubmitted > 0 ? 1 : 0;
            LocalCopyInDraftsCollection += inDrafts > 0 ? 1 : 0;
            LocalCopyInAllMailView += inAllMail > 0 ? 1 : 0;
            Discarded += discarded > 0 ? 1 : 0;
            Submitted += submitted > 0 ? 1 : 0;
        }
    }

    private sealed class Scenario(int seed, DraftCoverage coverage)
    {
        /// <summary>同步寫入的郵件；本機草稿郵件的識別鍵不會與同步的識別鍵相同，同步從不寫入它的副本、標籤或內容。</summary>
        private const string SyncedMessage = "substr(m.identity_key, 1, 2) <> 'd:'";

        private static readonly string[] Subjects = ["Hello", "Re: Hello", "報價", string.Empty, "  spaced  ", "Weekly"];
        private static readonly string[] Others = ["alice@example.com", "Bob@Example.com", "carol@example.com", "dave@example.com"];
        private static readonly CollectionRole[] LabelRoles = [CollectionRole.General, CollectionRole.Inbox, CollectionRole.Drafts, CollectionRole.Sent, CollectionRole.Archive];
        private static readonly CollectionRole[] FolderRoles =
            [CollectionRole.General, CollectionRole.Inbox, CollectionRole.Drafts, CollectionRole.Sent, CollectionRole.Archive, CollectionRole.Junk, CollectionRole.Trash];

        private readonly Random _random = new(seed);
        private readonly Random _identityRandom = new(seed + 7919);
        private readonly List<string> _log = [];
        private readonly Dictionary<long, long> _epochs = [];
        private readonly Dictionary<long, List<IncomingMessage>> _written = [];
        private int _messages;
        private int _uids;
        private int _providerIds;
        private int _accounts;
        private int _collections;

        public async Task RunAsync(int steps)
        {
            using var fixture = new MailFixture();
            try
            {
                await StepAsync(fixture, ChangeOrigin.Sync, t =>
                {
                    AddAccount(fixture, t, usesLabels: true);
                    AddAccount(fixture, t, usesLabels: false);
                    if (_random.Next(2) == 0)
                    {
                        AddAccount(fixture, t, usesLabels: _random.Next(2) == 0);
                    }
                });

                for (int step = 0; step < steps; step++)
                {
                    fixture.Time.Advance(TimeSpan.FromMinutes(_random.Next(0, 180)));
                    int operations = _random.Next(1, 4);
                    ChangeOrigin origin = _random.Next(3) switch { 0 => ChangeOrigin.LocalAction, 1 => ChangeOrigin.Sync, _ => ChangeOrigin.Maintenance };
                    _log.Add($"step {step} ({origin}):");
                    await StepAsync(fixture, origin, t =>
                    {
                        for (int i = 0; i < operations; i++)
                        {
                            RandomOperation(fixture, t);
                        }
                    });
                    coverage.Observe(fixture.Connection);
                }
            }
            catch (Exception exception)
            {
                Assert.Fail($"seed {seed} failed: {exception.Message}{Environment.NewLine}{string.Join(Environment.NewLine, _log)}{Environment.NewLine}{exception}");
            }
        }

        /// <summary>執行一個交易，之後比對從頭計算的結果與變更集。</summary>
        private static async Task StepAsync(MailFixture fixture, ChangeOrigin origin, Action<IWriteTransaction> work)
        {
            MailOracle.Snapshot before = MailOracle.Snapshot.Take(fixture.Connection);
            int published = fixture.Storage.Published.Count;
            await fixture.WriteAsync(work, origin);
            MailOracle.Snapshot after = MailOracle.Snapshot.Take(fixture.Connection);

            List<string> problems = MailOracle.Verify(fixture.Connection);
            ChangeSet? set = fixture.Storage.Published.Count > published ? fixture.LastChanges : null;
            problems.AddRange(CheckChanges(before, after, set, origin));
            if (problems.Count > 0)
            {
                throw new InvalidOperationException(string.Join(Environment.NewLine, problems));
            }
        }

        private static List<string> CheckChanges(MailOracle.Snapshot before, MailOracle.Snapshot after, ChangeSet? set, ChangeOrigin origin)
        {
            var problems = new List<string>();
            if (set is not null && set.Origin != origin)
            {
                problems.Add($"change set origin {set.Origin} expected {origin}");
            }

            HashSet<long> accounts = set is null ? [] : [.. set.Accounts.Select(a => a.Value)];
            Dictionary<long, FolderChange> folders = set is null ? [] : set.Folders.ToDictionary(f => f.Folder.Value);
            Dictionary<long, ThreadChange> threads = set is null ? [] : set.Threads.ToDictionary(t => t.Thread.Value);
            Dictionary<long, MessageChange> messages = set is null ? [] : set.Messages.ToDictionary(m => m.Message.Value);

            foreach (long account in before.Accounts.Keys.Union(after.Accounts.Keys))
            {
                if (before.Accounts.GetValueOrDefault(account) != after.Accounts.GetValueOrDefault(account) && !accounts.Contains(account))
                {
                    problems.Add($"account {account} changed without AccountChanged");
                }
            }

            foreach (long folder in before.Folders.Keys.Union(after.Folders.Keys))
            {
                bool had = before.Folders.TryGetValue(folder, out (long Account, string Structure, string Counts) old);
                bool has = after.Folders.TryGetValue(folder, out (long Account, string Structure, string Counts) now);
                if (had != has || old.Structure != now.Structure)
                {
                    if (!folders.TryGetValue(folder, out FolderChange change) || change.Kind != FolderChangeKind.Structure)
                    {
                        problems.Add($"folder {folder} structure changed without a structure change");
                    }
                }
                else if (old.Counts != now.Counts && !folders.ContainsKey(folder))
                {
                    problems.Add($"folder {folder} counts changed {old.Counts} -> {now.Counts} without a folder change");
                }
            }

            foreach (long thread in before.Threads.Keys.Union(after.Threads.Keys))
            {
                bool had = before.Threads.TryGetValue(thread, out (long Account, string State, HashSet<long> Collections) old);
                bool has = after.Threads.TryGetValue(thread, out (long Account, string State, HashSet<long> Collections) now);
                HashSet<long> oldCollections = had ? old.Collections : [];
                HashSet<long> newCollections = has ? now.Collections : [];
                bool changed = had != has || old.State != now.State;
                if (threads.TryGetValue(thread, out ThreadChange? change))
                {
                    if (!change.Before.Select(f => f.Value).ToHashSet().SetEquals(oldCollections) || !change.After.Select(f => f.Value).ToHashSet().SetEquals(newCollections))
                    {
                        problems.Add(
                            $"thread {thread} change before [{string.Join(",", change.Before.Select(f => f.Value))}] after [{string.Join(",", change.After.Select(f => f.Value))}] "
                            + $"expected before [{string.Join(",", oldCollections)}] after [{string.Join(",", newCollections)}]");
                    }
                }
                else if (changed && (had || newCollections.Count > 0 || now.State != NewThreadState))
                {
                    problems.Add($"thread {thread} changed without ThreadChanged");
                }
            }

            foreach (long message in before.Messages.Keys.Union(after.Messages.Keys))
            {
                bool had = before.Messages.TryGetValue(message, out (long Account, long Thread, string State) old);
                bool has = after.Messages.TryGetValue(message, out (long Account, long Thread, string State) now);
                if (had == has && old.State == now.State)
                {
                    continue;
                }

                // 隨帳號刪除的郵件只記錄帳號的變更
                if (had && !has && !after.Accounts.ContainsKey(old.Account))
                {
                    continue;
                }

                (long account, long threadOf) = has ? (now.Account, now.Thread) : (old.Account, old.Thread);
                if (!messages.TryGetValue(message, out MessageChange change))
                {
                    problems.Add($"message {message} changed without MessageChanged");
                }
                else if (change.Thread.Value != threadOf || change.Account.Value != account)
                {
                    problems.Add($"message {message} change carries thread {change.Thread.Value} account {change.Account.Value}");
                }
            }

            return problems;
        }

        /// <summary>剛建立、只有孤兒郵件的討論串的彙總，與預設值相同，不必記錄變更。</summary>
        private const string NewThreadState = "||[]|[]|0|0|0|0|0";

        private void RandomOperation(MailFixture fixture, IWriteTransaction t)
        {
            // 寄件身分的新增、改位址與刪除改變「我的位址」，帳號的所有討論串在同一個交易中重算。
            // 以另一個亂數來源決定，原本的隨機步驟序列因此不變；它額外執行，不取代這一步
            if (_identityRandom.Next(100) < 6)
            {
                IdentityStep(fixture, t);
            }

            // 操作日誌的步驟與同步的寫入交錯：投影、狀態轉換與已確認狀態的寫入因此互相穿插
            if (_random.Next(100) < 35)
            {
                JournalStep(fixture, t);
                return;
            }

            // 草稿的建立、保存、捨棄、提交，以及伺服器上同一份草稿的副本，也與同步的寫入和操作交錯
            if (_random.Next(100) < 25)
            {
                DraftStep(fixture, t);
                return;
            }

            int roll = _random.Next(100);
            switch (roll)
            {
                case < 30:
                    NewMessage(fixture, t);
                    break;
                case < 38:
                    CopyOrMove(fixture, t);
                    break;
                case < 43:
                    DuplicateInSameFolder(fixture, t);
                    break;
                case < 51:
                    SetFlags(fixture, t);
                    break;
                case < 57:
                    RemovePlacement(fixture, t);
                    break;
                case < 60:
                    ChangeEpoch(fixture, t);
                    break;
                case < 66:
                    SetLabels(fixture, t);
                    break;
                case < 70:
                    AssignRole(fixture, t);
                    break;
                case < 73:
                    DetectRole(fixture, t);
                    break;
                case < 75:
                    DeleteCollection(fixture, t);
                    break;
                case < 77:
                    NewCollection(fixture, t);
                    break;
                case < 85:
                    WriteContent(fixture, t);
                    break;
                case < 90:
                    Purge(fixture, t);
                    break;
                case < 94:
                    Evict(fixture, t);
                    break;
                case < 97:
                    MissingContent(fixture, t);
                    break;
                case < 99:
                    AddAccount(fixture, t, usesLabels: _random.Next(2) == 0);
                    break;
                default:
                    DeleteAccount(fixture, t);
                    break;
            }
        }

        private void AddAccount(MailFixture fixture, IWriteTransaction t, bool usesLabels)
        {
            int n = ++_accounts;
            string address = $"me{n}@example.com";
            AccountId account = fixture.Store.AddAccount(t, new NewAccount(address, $"Me {n}", usesLabels ? AccountProvider.Gmail : AccountProvider.Imap));
            fixture.Store.SetUsesLabels(t, account, usesLabels);
            _log.Add($"  add account {account.Value} labels={usesLabels}");
            if (usesLabels)
            {
                Upsert(fixture, t, account, CollectionKind.Folder, "[Gmail]/All Mail", CollectionRole.All);
                Upsert(fixture, t, account, CollectionKind.Folder, "[Gmail]/Spam", CollectionRole.Junk);
                Upsert(fixture, t, account, CollectionKind.Folder, "[Gmail]/Trash", CollectionRole.Trash);
                Upsert(fixture, t, account, CollectionKind.Label, "INBOX", CollectionRole.Inbox);
                Upsert(fixture, t, account, CollectionKind.Label, "[Gmail]/Sent Mail", CollectionRole.Sent);
                Upsert(fixture, t, account, CollectionKind.Label, "[Gmail]/Drafts", CollectionRole.Drafts);
                Upsert(fixture, t, account, CollectionKind.Label, "Work", CollectionRole.General);
                Upsert(fixture, t, account, CollectionKind.Label, "Work/Later", CollectionRole.Inbox);
            }
            else
            {
                Upsert(fixture, t, account, CollectionKind.Folder, "INBOX", CollectionRole.Inbox);
                Upsert(fixture, t, account, CollectionKind.Folder, "Sent", CollectionRole.Sent);
                Upsert(fixture, t, account, CollectionKind.Folder, "Drafts", CollectionRole.Drafts);
                Upsert(fixture, t, account, CollectionKind.Folder, "Trash", CollectionRole.Trash);
                Upsert(fixture, t, account, CollectionKind.Folder, "Junk", CollectionRole.Junk);
                Upsert(fixture, t, account, CollectionKind.Folder, "Archive", CollectionRole.Archive);
                Upsert(fixture, t, account, CollectionKind.Folder, "Projects", CollectionRole.General);

                // 偵測到的角色與既有的衝突時改為一般
                Upsert(fixture, t, account, CollectionKind.Folder, "Old Inbox", CollectionRole.Inbox);
            }
        }

        private void Upsert(MailFixture fixture, IWriteTransaction t, AccountId account, CollectionKind kind, string path, CollectionRole role)
        {
            FolderId id = fixture.Store.UpsertCollection(t, account, kind, path, "/", role);
            _log.Add($"  upsert {kind} {id.Value} '{path}' detected {role}");
        }

        private void NewMessage(MailFixture fixture, IWriteTransaction t)
        {
            List<(long Id, string Address, long UsesLabels)> accounts = Rows<(long, string, long)>(t, "SELECT id, address, uses_labels FROM account");
            (long accountId, string own, long usesLabels) = Pick(accounts);
            var account = new AccountId(accountId);
            List<IncomingMessage> written = _written.TryGetValue(accountId, out List<IncomingMessage>? list) ? list : _written[accountId] = [];

            IncomingMessage message;
            if (written.Count > 0 && _random.Next(10) == 0)
            {
                // 同一封郵件的另一份副本：識別鍵相同，寫入傳回既有的郵件
                message = Pick(written);
            }
            else
            {
                int n = ++_messages;
                string? Id(int k) => k % 7 == 0 && _random.Next(2) == 0 ? null : $"<m{k}@test>";
                string[] references = _random.Next(10) switch
                {
                    < 5 => [],
                    < 9 => [.. Enumerable.Range(0, _random.Next(1, 5)).Select(_ => $"m{_random.Next(1, n + 5)}@test")],
                    _ => [.. Enumerable.Range(0, 120).Select(_ => $"<m{_random.Next(1, n + 5)}@test>")],
                };
                string from = _random.Next(3) == 0 ? own.ToUpperInvariant() : Pick(Others);
                message = new IncomingMessage
                {
                    ProviderMessageId = usesLabels != 0 && _random.Next(10) > 0 ? (++_providerIds).ToString(CultureInfo.InvariantCulture) : null,
                    ProviderThreadId = usesLabels != 0 && _random.Next(10) > 1 ? _random.Next(1, 6).ToString(CultureInfo.InvariantCulture) : null,
                    MessageIdHeader = Id(n),
                    InReplyTo = _random.Next(2) == 0 ? [$"<m{_random.Next(1, n + 5)}@test>"] : [],
                    References = references,
                    Subject = Pick(Subjects),
                    Addresses = new MessageAddresses
                    {
                        From = [new EmailAddress(_random.Next(2) == 0 ? null : "Name " + from, from)],
                        To = [.. Enumerable.Range(0, _random.Next(0, 3)).Select(_ => new EmailAddress(null, _random.Next(3) == 0 ? own : Pick(Others)))],
                        Cc = [.. Enumerable.Range(0, _random.Next(0, 2)).Select(_ => new EmailAddress(null, Pick(Others)))],
                    },
                    Date = _random.Next(5) == 0 ? null : MailFixture.Start.AddMinutes(_random.Next(0, 5000)),
                    ReceivedAt = _random.Next(10) == 0 ? null : MailFixture.Start.AddSeconds(_random.Next(0, 300)).AddMilliseconds(_random.Next(1000)),
                    Size = _random.Next(100, 10_000),
                    Parts = RandomParts(),
                };
                written.Add(message);
            }

            StoredMessage stored = fixture.Store.WriteMessage(t, account, message);
            _log.Add($"  write message {stored.Id.Value} thread {stored.Thread.Value} created={stored.Created} account {accountId} id={message.MessageIdHeader}");
            int copies = _random.Next(10) switch { 0 => 0, < 8 => 1, _ => 2 };
            for (int i = 0; i < copies; i++)
            {
                Place(fixture, t, stored.Id.Value, accountId, usesLabels != 0, folder: null);
            }

            if (usesLabels != 0 && _random.Next(2) == 0)
            {
                SetRandomLabels(fixture, t, stored.Id.Value, accountId);
            }
        }

        private MessagePart[] RandomParts() => _random.Next(4) switch
        {
            0 => [],
            1 => [new MessagePart("1", "text/plain", PartRole.Body)],
            2 => [new MessagePart("1", "text/plain", PartRole.Body), new MessagePart("2", "application/pdf", PartRole.Attachment) { FileName = "a.pdf", Size = 1000 }],
            _ =>
            [
                new MessagePart("1.1", "text/plain", PartRole.Body),
                new MessagePart("1.2", "text/html", PartRole.Body),
                new MessagePart("2", "image/png", PartRole.Inline) { ContentId = "img" },
                new MessagePart("3", "message/delivery-status", PartRole.Other),
            ],
        };

        /// <summary>為郵件加入一份副本；使用標籤的帳號只放在所有郵件、垃圾郵件或垃圾桶。</summary>
        private void Place(MailFixture fixture, IWriteTransaction t, long message, long account, bool usesLabels, long? folder)
        {
            if (folder is null)
            {
                List<(long Id, string Role)> folders = Rows<(long, string)>(
                    t,
                    usesLabels
                        ? "SELECT id, role FROM folder WHERE account_id = @account AND kind = 'folder' AND role IN ('all', 'junk', 'trash')"
                        : "SELECT id, role FROM folder WHERE account_id = @account AND kind = 'folder'",
                    new { account });
                if (folders.Count == 0)
                {
                    return;
                }

                (long Id, string Role)[] all = [.. folders.Where(f => f.Role == "all")];
                folder = usesLabels && all.Length > 0 && _random.Next(10) < 8 ? all[0].Id : Pick(folders).Id;
            }

            long epoch = _epochs.GetValueOrDefault(folder.Value, 1);
            long uid = ++_uids;
            var flags = (PlacementFlagSet)_random.Next(0, 32);
            fixture.Store.UpsertPlacement(t, new MessageId(message), new FolderId(folder.Value), epoch, uid, flags);
            _log.Add($"  place message {message} in {folder} ({epoch}, {uid}) flags {flags}");
        }

        private void CopyOrMove(MailFixture fixture, IWriteTransaction t)
        {
            List<(long Id, long Account, long UsesLabels)> messages = Rows<(long, long, long)>(
                t, "SELECT m.id, m.account_id, a.uses_labels FROM message m JOIN account a ON a.id = m.account_id WHERE " + SyncedMessage);
            if (messages.Count == 0)
            {
                return;
            }

            (long message, long account, long usesLabels) = Pick(messages);
            List<(long Folder, long Epoch, long Uid)> existing = Rows<(long, long, long)>(
                t, "SELECT folder_id, uid_validity, uid FROM placement WHERE message_id = @message", new { message });
            Place(fixture, t, message, account, usesLabels != 0, folder: null);
            if (existing.Count > 0 && _random.Next(3) == 0)
            {
                (long folder, long epoch, long uid) = Pick(existing);
                fixture.Store.RemovePlacement(t, new FolderId(folder), epoch, uid);
                _log.Add($"  move: remove ({folder}, {epoch}, {uid})");
            }
        }

        private void DuplicateInSameFolder(MailFixture fixture, IWriteTransaction t)
        {
            List<(long Message, long Folder, long Account)> placements = Rows<(long, long, long)>(
                t,
                "SELECT p.message_id, p.folder_id, a.id FROM placement p JOIN message m ON m.id = p.message_id JOIN account a ON a.id = m.account_id WHERE a.uses_labels = 0");
            if (placements.Count == 0)
            {
                return;
            }

            (long message, long folder, long account) = Pick(placements);
            Place(fixture, t, message, account, usesLabels: false, folder);
        }

        private void SetFlags(MailFixture fixture, IWriteTransaction t)
        {
            List<(long Folder, long Epoch, long Uid)> placements = Rows<(long, long, long)>(t, "SELECT folder_id, uid_validity, uid FROM placement");
            if (placements.Count == 0)
            {
                return;
            }

            (long folder, long epoch, long uid) = Pick(placements);
            var flags = (PlacementFlagSet)_random.Next(0, 32);
            bool found = fixture.Store.SetPlacementFlags(t, new FolderId(folder), epoch, uid, flags);
            _log.Add($"  flags ({folder}, {epoch}, {uid}) = {flags}");
            if (!found)
            {
                throw new InvalidOperationException("An existing placement was not found.");
            }
        }

        private void RemovePlacement(MailFixture fixture, IWriteTransaction t)
        {
            List<(long Folder, long Epoch, long Uid)> placements = Rows<(long, long, long)>(t, "SELECT folder_id, uid_validity, uid FROM placement");
            if (placements.Count == 0)
            {
                return;
            }

            (long folder, long epoch, long uid) = Pick(placements);
            fixture.Store.RemovePlacement(t, new FolderId(folder), epoch, uid);
            _log.Add($"  remove ({folder}, {epoch}, {uid})");
        }

        private void ChangeEpoch(MailFixture fixture, IWriteTransaction t)
        {
            List<(long Folder, long Account, long UsesLabels)> folders = Rows<(long, long, long)>(
                t, "SELECT f.id, f.account_id, a.uses_labels FROM folder f JOIN account a ON a.id = f.account_id WHERE f.kind = 'folder'");
            if (folders.Count == 0)
            {
                return;
            }

            (long folder, long account, long usesLabels) = Pick(folders);
            long epoch = _epochs.GetValueOrDefault(folder, 1) + 1;
            _epochs[folder] = epoch;
            List<long> messages = Rows<long>(t, "SELECT DISTINCT message_id FROM placement WHERE folder_id = @folder", new { folder });
            int removed = fixture.Store.RemovePlacementsOutsideEpoch(t, new FolderId(folder), epoch);
            _log.Add($"  epoch of {folder} -> {epoch}, removed {removed}");

            // 新的世代中伺服器重新列出一部分郵件
            foreach (long message in messages.Where(_ => _random.Next(2) == 0))
            {
                Place(fixture, t, message, account, usesLabels != 0, folder);
            }
        }

        private void SetLabels(MailFixture fixture, IWriteTransaction t)
        {
            List<(long Message, long Account)> messages = Rows<(long, long)>(
                t, "SELECT m.id, m.account_id FROM message m JOIN account a ON a.id = m.account_id WHERE a.uses_labels = 1 AND " + SyncedMessage);
            if (messages.Count == 0)
            {
                return;
            }

            (long message, long account) = Pick(messages);
            SetRandomLabels(fixture, t, message, account);
        }

        private void SetRandomLabels(MailFixture fixture, IWriteTransaction t, long message, long account)
        {
            List<long> labels = Rows<long>(t, "SELECT id FROM folder WHERE account_id = @account AND kind = 'label'", new { account });
            FolderId[] chosen = [.. labels.Where(_ => _random.Next(3) == 0).Select(l => new FolderId(l))];
            fixture.Store.SetLabels(t, new MessageId(message), chosen);
            _log.Add($"  labels of {message} = [{string.Join(",", chosen.Select(c => c.Value))}]");
        }

        private void AssignRole(MailFixture fixture, IWriteTransaction t)
        {
            // 使用標籤的帳號的資料夾角色由伺服器固定，只改變標籤的角色
            List<(long Id, string Kind)> collections = Rows<(long, string)>(
                t, "SELECT f.id, f.kind FROM folder f JOIN account a ON a.id = f.account_id WHERE f.kind = 'label' OR (f.kind = 'folder' AND a.uses_labels = 0)");
            if (collections.Count == 0)
            {
                return;
            }

            (long id, string kind) = Pick(collections);
            CollectionRole role = Pick(kind == "label" ? LabelRoles : FolderRoles);
            fixture.Store.AssignRole(t, new FolderId(id), role);
            _log.Add($"  assign role {role} to {id}");
        }

        private void DetectRole(MailFixture fixture, IWriteTransaction t)
        {
            List<(long Account, string Kind, string Path)> collections = Rows<(long, string, string)>(
                t, "SELECT f.account_id, f.kind, f.path FROM folder f JOIN account a ON a.id = f.account_id WHERE f.kind = 'label' OR (f.kind = 'folder' AND a.uses_labels = 0)");
            if (collections.Count == 0)
            {
                return;
            }

            (long account, string kind, string path) = Pick(collections);
            CollectionKind collectionKind = kind == "label" ? CollectionKind.Label : CollectionKind.Folder;
            Upsert(fixture, t, new AccountId(account), collectionKind, path, Pick(kind == "label" ? LabelRoles : FolderRoles));
        }

        private void DeleteCollection(MailFixture fixture, IWriteTransaction t)
        {
            List<long> collections = Rows<long>(t, "SELECT id FROM folder WHERE kind <> 'view'");
            if (collections.Count == 0)
            {
                return;
            }

            long id = Pick(collections);
            fixture.Store.DeleteCollection(t, new FolderId(id));
            _log.Add($"  delete collection {id}");
        }

        private void NewCollection(MailFixture fixture, IWriteTransaction t)
        {
            List<(long Id, long UsesLabels)> accounts = Rows<(long, long)>(t, "SELECT id, uses_labels FROM account");
            (long account, long usesLabels) = Pick(accounts);
            int n = ++_collections;
            if (usesLabels != 0)
            {
                // 被刪除的系統資料夾在下一次同步時重新出現
                (string Path, CollectionRole Role)[] system = [("[Gmail]/All Mail", CollectionRole.All), ("[Gmail]/Spam", CollectionRole.Junk), ("[Gmail]/Trash", CollectionRole.Trash)];
                (string path, CollectionRole role) = Pick(system);
                if (_random.Next(2) == 0)
                {
                    Upsert(fixture, t, new AccountId(account), CollectionKind.Folder, path, role);
                }
                else
                {
                    Upsert(fixture, t, new AccountId(account), CollectionKind.Label, $"Label {n}", Pick(LabelRoles));
                }
            }
            else
            {
                Upsert(fixture, t, new AccountId(account), CollectionKind.Folder, $"Folder {n}", Pick(FolderRoles));
            }
        }

        private void WriteContent(MailFixture fixture, IWriteTransaction t)
        {
            List<long> messages = Rows<long>(t, "SELECT id FROM message m WHERE " + SyncedMessage);
            if (messages.Count == 0)
            {
                return;
            }

            long message = Pick(messages);
            switch (_random.Next(3))
            {
                case 0:
                    List<string> sections = Rows<string>(t, "SELECT section FROM message_part WHERE message_id = @message", new { message });
                    if (sections.Count > 0)
                    {
                        string section = Pick(sections);
                        string hash = TestMail.Hash(_random.Next(8));
                        fixture.Store.WritePartContent(t, new MessageId(message), section, hash, _random.Next(0, 5000));
                        _log.Add($"  part content {message}/{section} = {hash[..6]}");
                    }

                    break;
                case 1:
                    string raw = TestMail.Hash(_random.Next(8));
                    fixture.Store.WriteRawContent(t, new MessageId(message), raw);
                    _log.Add($"  raw content {message} = {raw[..6]}");
                    break;
                default:
                    string? snippet = _random.Next(4) switch { 0 => null, 1 => new string('x', 450), _ => $"snippet {_random.Next(100)}" };
                    fixture.Store.SetSnippet(t, new MessageId(message), snippet);
                    _log.Add($"  snippet {message} = {snippet?.Length.ToString(CultureInfo.InvariantCulture) ?? "null"}");
                    break;
            }
        }

        private void Purge(MailFixture fixture, IWriteTransaction t)
        {
            List<long> accounts = Rows<long>(t, "SELECT id FROM account");
            if (accounts.Count == 0)
            {
                return;
            }

            long account = Pick(accounts);
            var age = TimeSpan.FromMinutes(_random.Next(0, 600));
            ContentRelease result = fixture.Store.PurgeOrphans(t, new AccountId(account), fixture.Time.Now - age, _random.Next(1, 6));
            _log.Add($"  purge orphans of account {account} older than {age}: {result.MessageCount}, unreferenced {result.UnreferencedHashes.Count}");
        }

        private void Evict(MailFixture fixture, IWriteTransaction t)
        {
            DateTimeOffset received = MailFixture.Start.AddSeconds(_random.Next(0, 400));
            DateTimeOffset fetched = fixture.Time.Now.AddMinutes(-_random.Next(0, 600));
            ContentRelease result = fixture.Store.EvictContent(t, received, fetched, _random.Next(1, 6));
            _log.Add($"  evict received < {received:HH:mm:ss} fetched < {fetched:HH:mm}: {result.MessageCount}");
        }

        private void MissingContent(MailFixture fixture, IWriteTransaction t)
        {
            string hash = TestMail.Hash(_random.Next(8));
            fixture.Store.RemoveContentReferences(t, hash);
            _log.Add($"  content {hash[..6]} missing");
        }

        private void DeleteAccount(MailFixture fixture, IWriteTransaction t)
        {
            List<long> accounts = Rows<long>(t, "SELECT id FROM account");
            if (accounts.Count <= 1)
            {
                return;
            }

            long account = Pick(accounts);
            IReadOnlyList<string> unreferenced = fixture.Store.DeleteAccount(t, new AccountId(account));
            _log.Add($"  delete account {account}, unreferenced {unreferenced.Count}");
        }

        private T Pick<T>(IReadOnlyList<T> items) => items[_random.Next(items.Count)];

        private static List<T> Rows<T>(IWriteTransaction t, string sql, object? parameters = null) =>
            t.Connection.Query<T>(sql, parameters, t.Transaction).AsList();

        /// <summary>操作日誌的一步：建立意圖、推進它的狀態、讓它失敗或取消，或清除保留期限已過的操作。</summary>
        private void JournalStep(MailFixture fixture, IWriteTransaction t)
        {
            switch (_random.Next(100))
            {
                case < 38:
                    CreateOperation(fixture, t);
                    break;
                case < 48:
                    CreateDependentOperation(fixture, t);
                    break;
                case < 66:
                    AdvanceOperation(fixture, t);
                    break;
                case < 76:
                    FailOperation(fixture, t);
                    break;
                case < 84:
                    CancelOperation(fixture, t);
                    break;
                case < 94:
                    RetryOrAbandon(fixture, t);
                    break;
                default:
                    PurgeOperations(fixture, t);
                    break;
            }
        }

        private void CreateOperation(MailFixture fixture, IWriteTransaction t)
        {
            List<Copy> copies = Rows<Copy>(
                t,
                """
                SELECT p.message_id AS Message, p.folder_id AS Folder, p.uid_validity AS Epoch, p.uid AS Uid, p.flags AS Flags,
                       m.account_id AS Account, a.uses_labels AS UsesLabels, f.role AS Role
                FROM placement p JOIN message m ON m.id = p.message_id JOIN account a ON a.id = m.account_id JOIN folder f ON f.id = p.folder_id
                """);
            if (copies.Count == 0)
            {
                return;
            }

            Copy copy = Pick(copies);
            var account = new AccountId(copy.Account);
            var folder = new FolderId(copy.Folder);
            var message = new MessageId(copy.Message);
            PlannedOperation? operation = _random.Next(100) switch
            {
                < 40 => Flag(copy, account, folder, message),
                < 55 => Label(t, copy, account, folder, message),
                < 85 => MoveTo(t, copy, account, folder, message),
                < 93 when copy.Role is "junk" or "trash" => new PlannedOperation(
                    account, folder, new ExpungeIntent(), [new OperationTarget(message, new ConfirmedCopy(folder, (uint)copy.Epoch, (uint)copy.Uid))]),
                _ => Empty(t, copy, account, folder),
            };
            if (operation is null)
            {
                return;
            }

            long batch = fixture.Operations.CreateBatch(t, "Random", 1, OperationSource.User);
            long id = fixture.Operations.Append(t, batch, operation);
            _log.Add($"  operation {id} {operation.Intent.GetType().Name} on {folder.Value} targets [{string.Join(",", operation.Targets.Select(x => x.Message.Value))}]");
        }

        private PlannedOperation Flag(Copy copy, AccountId account, FolderId folder, MessageId message)
        {
            MailFlagKind flag = _random.Next(2) == 0 ? MailFlagKind.Seen : MailFlagKind.Flagged;
            long bit = flag == MailFlagKind.Seen ? 1 : 2;
            return new PlannedOperation(
                account,
                folder,
                new SetFlagIntent(flag, _random.Next(2) == 0),
                [new OperationTarget(message, new ConfirmedCopy(folder, (uint)copy.Epoch, (uint)copy.Uid)) { Previous = (copy.Flags & bit) != 0 }]);
        }

        private PlannedOperation? Label(IWriteTransaction t, Copy copy, AccountId account, FolderId folder, MessageId message)
        {
            List<long> labels = Rows<long>(t, "SELECT id FROM folder WHERE account_id = @account AND kind = 'label'", new { account = copy.Account });
            if (copy.UsesLabels == 0 || copy.Role != "all" || labels.Count == 0)
            {
                return null;
            }

            long label = Pick(labels);
            bool had = Rows<long>(
                t, "SELECT 1 FROM message_label WHERE message_id = @message AND label_id = @label", new { message = copy.Message, label }).Count > 0;
            return new PlannedOperation(
                account,
                folder,
                new SetLabelIntent(new FolderId(label), _random.Next(2) == 0),
                [new OperationTarget(message, new ConfirmedCopy(folder, (uint)copy.Epoch, (uint)copy.Uid)) { Previous = had }]);
        }

        private PlannedOperation? MoveTo(IWriteTransaction t, Copy copy, AccountId account, FolderId folder, MessageId message)
        {
            List<long> destinations = Rows<long>(
                t,
                copy.UsesLabels != 0
                    ? "SELECT id FROM folder WHERE account_id = @account AND kind = 'folder' AND role IN ('all', 'junk', 'trash') AND id <> @folder"
                    : "SELECT id FROM folder WHERE account_id = @account AND kind = 'folder' AND id <> @folder",
                new { account = copy.Account, folder = copy.Folder });
            return destinations.Count == 0
                ? null
                : new PlannedOperation(
                    account,
                    folder,
                    new MoveIntent(new FolderId(Pick(destinations))),
                    [new OperationTarget(message, new ConfirmedCopy(folder, (uint)copy.Epoch, (uint)copy.Uid))]);
        }

        private static PlannedOperation Empty(IWriteTransaction t, Copy copy, AccountId account, FolderId folder)
        {
            List<(long Message, long Uid)> inFolder = Rows<(long, long)>(
                t,
                "SELECT message_id, uid FROM placement WHERE folder_id = @folder AND uid_validity = @epoch ORDER BY uid",
                new { folder = copy.Folder, epoch = copy.Epoch });
            long bound = inFolder.Max(p => p.Uid);
            return new PlannedOperation(
                account,
                folder,
                new EmptyFolderIntent((uint)bound),
                [.. inFolder.Select(p => new OperationTarget(new MessageId(p.Message), new ConfirmedCopy(folder, (uint)copy.Epoch, (uint)p.Uid)))]);
        }

        /// <summary>目標是另一個搬移產生的待定副本的操作；它相依於那個搬移，繫結之前沒有世代與 UID。</summary>
        private void CreateDependentOperation(MailFixture fixture, IWriteTransaction t)
        {
            List<(long Id, long Account, long Destination)> moves = Rows<(long, long, long)>(
                t,
                """
                SELECT id, account_id, destination_id FROM operation
                WHERE kind = 'move' AND destination_id IS NOT NULL AND state IN ('pending', 'sending', 'awaiting_destination')
                """);
            if (moves.Count == 0)
            {
                return;
            }

            (long move, long account, long destination) = Pick(moves);
            List<long> messages = Rows<long>(t, "SELECT message_id FROM operation_target WHERE operation_id = @move", new { move });
            if (messages.Count == 0)
            {
                return;
            }

            var operation = new PlannedOperation(
                new AccountId(account),
                new FolderId(destination),
                new SetFlagIntent(_random.Next(2) == 0 ? MailFlagKind.Seen : MailFlagKind.Flagged, _random.Next(2) == 0),
                [new OperationTarget(new MessageId(Pick(messages)), new PendingCopy(move)) { Previous = _random.Next(2) == 0 }]);
            long batch = fixture.Operations.CreateBatch(t, "RandomDependent", 1, OperationSource.User);
            long id = fixture.Operations.Append(t, batch, operation, move);
            _log.Add($"  operation {id} depends on move {move}");
        }

        private void AdvanceOperation(MailFixture fixture, IWriteTransaction t)
        {
            List<Unfinished> open = Rows<Unfinished>(
                t,
                """
                SELECT id AS Id, kind AS Kind, state AS State, folder_id AS Folder, uid_validity AS Epoch, destination_id AS Destination,
                       account_id AS Account
                FROM operation WHERE state IN ('pending', 'sending', 'awaiting_destination') AND folder_id IS NOT NULL AND uid_validity IS NOT NULL
                """);
            if (open.Count == 0)
            {
                return;
            }

            Unfinished operation = Pick(open);
            if (operation.Kind == "move" && operation.State == "awaiting_destination")
            {
                BindMove(fixture, t, operation);
                return;
            }

            if (operation.State == "pending" && operation.Kind is "move" or "expunge" or "empty_folder" && _random.Next(2) == 0)
            {
                fixture.Operations.BeginSending(t, operation.Id, operation.Kind == "move" ? 1000 + _random.Next(100) : null);
                _log.Add($"  operation {operation.Id} sending");
                return;
            }

            if (operation.Kind == "move")
            {
                fixture.Operations.MoveLeftSource(t, operation.Id, Outcomes(t, operation.Id));
                _log.Add($"  operation {operation.Id} left its source");
                return;
            }

            fixture.Operations.Complete(t, operation.Id, Outcomes(t, operation.Id));
            _log.Add($"  operation {operation.Id} done");
        }

        /// <summary>目的資料夾的同步看到新的副本之後繫結；有些郵件沒有出現在目的地。</summary>
        private void BindMove(MailFixture fixture, IWriteTransaction t, Unfinished operation)
        {
            long destination = operation.Destination!.Value;
            long epoch = _epochs.GetValueOrDefault(destination, 1);
            var bound = new Dictionary<MessageId, IReadOnlyList<BoundCopy>>();
            foreach (long message in Rows<long>(
                t, "SELECT message_id FROM operation_target WHERE operation_id = @id AND outcome IS NULL", new { id = operation.Id }))
            {
                if (_random.Next(5) == 0)
                {
                    continue;
                }

                long uid = ++_uids;
                fixture.Store.UpsertPlacement(t, new MessageId(message), new FolderId(destination), epoch, uid, (PlacementFlagSet)_random.Next(0, 4));
                bound[new MessageId(message)] = [.. bound.GetValueOrDefault(new MessageId(message)) ?? [], new BoundCopy(epoch, uid)];
            }

            fixture.Operations.BindMove(t, operation.Id, bound);
            _log.Add($"  operation {operation.Id} bound {bound.Values.Sum(copies => copies.Count)} copy(ies) in {destination} epoch {epoch}");
        }

        /// <summary>隨機讓一部分目標略過，其餘已套用。</summary>
        private Dictionary<long, TargetOutcome> Outcomes(IWriteTransaction t, long operation) =>
            Rows<long>(t, "SELECT id FROM operation_target WHERE operation_id = @id", new { id = operation })
                .Where(_ => _random.Next(4) == 0)
                .ToDictionary(id => id, _ => TargetOutcome.Skipped);

        private void FailOperation(MailFixture fixture, IWriteTransaction t)
        {
            List<long> open = Rows<long>(t, "SELECT id FROM operation WHERE state IN ('pending', 'sending', 'awaiting_destination')");
            if (open.Count == 0)
            {
                return;
            }

            long id = Pick(open);
            int failed = fixture.Operations.Fail(t, id, OperationFailure.Of(MailErrorCategory.Data, OperationReasons.FolderReadOnly));
            _log.Add($"  operation {id} failed ({failed})");
        }

        private void CancelOperation(MailFixture fixture, IWriteTransaction t)
        {
            List<long> open = Rows<long>(t, "SELECT id FROM operation WHERE state IN ('pending', 'sending', 'awaiting_destination', 'failed')");
            if (open.Count == 0)
            {
                return;
            }

            long id = Pick(open);
            int cancelled = fixture.Operations.Cancel(t, id);
            _log.Add($"  operation {id} cancelled ({cancelled})");
        }

        private void RetryOrAbandon(MailFixture fixture, IWriteTransaction t)
        {
            List<long> batches = Rows<long>(t, "SELECT DISTINCT batch_id FROM operation WHERE state = 'failed'");
            if (batches.Count == 0)
            {
                return;
            }

            long batch = Pick(batches);
            if (_random.Next(2) == 0)
            {
                IReadOnlyList<long> retried = fixture.Operations.RetryBatch(t, batch);
                _log.Add($"  batch {batch} retried [{string.Join(",", retried)}]");
            }
            else
            {
                _log.Add($"  batch {batch} abandoned ({fixture.Operations.AbandonBatch(t, batch)})");
            }
        }

        private void PurgeOperations(MailFixture fixture, IWriteTransaction t)
        {
            var retention = TimeSpan.FromMinutes(_random.Next(0, 600));
            _log.Add($"  purge operations finished before {retention}: {fixture.Operations.PurgeFinished(t, retention)}");
        }

        /// <summary>
        /// 草稿的一步：建立（新信或回覆，Message-ID 有時沿用既有的郵件）、保存（含改屬其他帳號與修訂衝突）、捨棄與復原、
        /// 清除過期的捨棄、開啟與關閉、提交、返回草稿、寄出、伺服器上同一份草稿的副本、捨棄伺服器上的草稿、記錄伺服器副本、
        /// 改變 Message-ID 與當機後的復原。
        /// </summary>
        private void DraftStep(MailFixture fixture, IWriteTransaction t)
        {
            switch (_random.Next(100))
            {
                case < 20:
                    CreateDraft(fixture, t);
                    break;
                case < 36:
                    SaveDraft(fixture, t);
                    break;
                case < 44:
                    WithDraft(t, "editing", draft => _log.Add($"  discard draft {draft}: {fixture.Drafts.Discard(t, new DraftId(draft))}"));
                    break;
                case < 50:
                    WithDraft(t, "discarded", draft => _log.Add($"  undo discard of draft {draft}: {fixture.Drafts.UndoDiscard(t, new DraftId(draft))}"));
                    break;
                case < 53:
                    _log.Add($"  purge expired discards: [{string.Join(",", fixture.Drafts.PurgeExpiredDiscards(t).Select(d => d.Value))}]");
                    break;
                case < 58:
                    WithDraft(t, null, draft =>
                    {
                        if (_random.Next(2) == 0)
                        {
                            _log.Add($"  open draft {draft}: {DraftStore.Open(t, new DraftId(draft))}");
                        }
                        else
                        {
                            _log.Add($"  close draft {draft}: {fixture.Drafts.Close(t, new DraftId(draft))}");
                        }
                    });
                    break;
                case < 63:
                    WithDraft(t, "editing", draft =>
                    {
                        fixture.Drafts.MarkSubmitted(t, new DraftId(draft));
                        _log.Add($"  submit draft {draft}");
                    });
                    break;
                case < 67:
                    WithDraft(t, "submitted", draft =>
                    {
                        fixture.Drafts.ReturnToEditing(t, new DraftId(draft));
                        _log.Add($"  return draft {draft} to editing");
                    });
                    break;
                case < 71:
                    WithDraft(t, "submitted", draft =>
                    {
                        fixture.Drafts.CompleteSent(t, new DraftId(draft));
                        _log.Add($"  draft {draft} sent");
                    });
                    break;
                case < 84:
                    ServerCopyOfDraft(fixture, t);
                    break;
                case < 88:
                    DiscardServerDraft(fixture, t);
                    break;
                case < 93:
                    RecordRemoteCopy(t);
                    break;
                case < 97:
                    WithDraft(t, null, draft =>
                    {
                        string header = NewDraftMessageId(t, Rows<long>(t, "SELECT account_id FROM draft WHERE id = @draft", new { draft })[0]);
                        fixture.Drafts.ReplaceMessageId(t, new DraftId(draft), header);
                        _log.Add($"  draft {draft} Message-ID -> {header}");
                    });
                    break;
                default:
                    _log.Add($"  recover open drafts: [{string.Join(",", fixture.Drafts.RecoverOpenDrafts(t).Select(d => d.Draft.Value))}]");
                    break;
            }
        }

        private void CreateDraft(MailFixture fixture, IWriteTransaction t)
        {
            long account = Pick(Rows<long>(t, "SELECT id FROM account"));
            long identity = Rows<long>(t, "SELECT id FROM identity WHERE account_id = @account AND is_account = 1", new { account })[0];
            List<(long Id, long Thread, string? Header)> sources = Rows<(long, long, string?)>(
                t,
                "SELECT id, thread_id, header_message_id FROM message WHERE account_id = @account AND orphaned_at IS NULL AND substr(identity_key, 1, 2) <> 'd:'",
                new { account });
            bool reply = sources.Count > 0 && _random.Next(2) == 0;
            string header = NewDraftMessageId(t, account);
            var draft = new NewDraft(new AccountId(account), reply ? DraftKind.Reply : DraftKind.New, header, DraftFormat.Html)
            {
                Identity = _random.Next(4) == 0 ? null : new IdentityId(identity),
                Addresses = RandomAddresses(),
                Subject = Pick(Subjects),
                Document = "{}",
            };
            if (reply)
            {
                (long source, long thread, string? sourceHeader) = Pick(sources);
                string? parent = sourceHeader is null ? null : $"<{sourceHeader}>";
                draft = draft with
                {
                    Source = new SourceMessage(
                        new MessageId(source),
                        new ThreadId(thread),
                        new AccountId(account),
                        parent,
                        [],
                        new EmailAddress(null, Pick(Others)),
                        [new EmailAddress(null, $"me{account}@example.com")],
                        [],
                        [],
                        "Hello",
                        MailFixture.Start),
                    Thread = new ThreadId(thread),
                    InReplyTo = parent,
                    References = parent is null ? [] : [parent],
                };
            }

            DraftId id = fixture.Drafts.Create(t, draft);
            _log.Add($"  create draft {id.Value} {draft.Kind} account {account} id={header}");
        }

        private void SaveDraft(MailFixture fixture, IWriteTransaction t)
        {
            List<(long Id, long Account, long Revision)> drafts = Rows<(long, long, long)>(t, "SELECT id, account_id, revision FROM draft WHERE state = 'editing'");
            if (drafts.Count == 0)
            {
                return;
            }

            (long draft, long account, long revision) = Pick(drafts);
            List<(long Id, long Account)> identities = Rows<(long, long)>(t, "SELECT id, account_id FROM identity");
            long? identity = _random.Next(10) switch
            {
                0 => null,
                1 or 2 => Pick(identities).Id,
                _ => identities.First(i => i.Account == account).Id,
            };
            var content = new DraftContent(
                identity is { } chosen ? new IdentityId(chosen) : null,
                RandomAddresses(),
                Pick(Subjects),
                DraftFormat.Html,
                "{}",
                "<p>text</p>",
                _random.Next(3) == 0 ? new string('w', 450) : $"text {_random.Next(100)}");
            DraftSaveOutcome outcome = fixture.Drafts.Save(t, new DraftId(draft), _random.Next(10) == 0 ? revision - 1 : revision, content, _random.Next(2) == 0);
            _log.Add($"  save draft {draft} identity {identity}: {outcome.Status} r{outcome.Revision}");
        }

        /// <summary>同步看到伺服器上一封 Message-ID 等於某份草稿的郵件：多半是草稿（在草稿資料夾或有草稿旗標），有時不是。</summary>
        private void ServerCopyOfDraft(MailFixture fixture, IWriteTransaction t)
        {
            List<(long Account, string Header, long UsesLabels)> drafts = Rows<(long, string, long)>(
                t, "SELECT d.account_id, d.header_message_id, a.uses_labels FROM draft d JOIN account a ON a.id = d.account_id");
            if (drafts.Count == 0)
            {
                return;
            }

            (long account, string header, long usesLabels) = Pick(drafts);
            bool asDraft = _random.Next(10) < 7;
            var message = new IncomingMessage
            {
                ProviderMessageId = usesLabels != 0 ? (++_providerIds).ToString(CultureInfo.InvariantCulture) : null,
                ProviderThreadId = usesLabels != 0 && _random.Next(2) == 0 ? _random.Next(1, 6).ToString(CultureInfo.InvariantCulture) : null,
                MessageIdHeader = $"<{header}>",
                Subject = Pick(Subjects) + " " + (++_messages).ToString(CultureInfo.InvariantCulture),
                Addresses = new MessageAddresses { From = [new EmailAddress(null, $"me{account}@example.com")], To = RandomAddresses().To },
                Date = MailFixture.Start.AddMinutes(_random.Next(0, 5000)),
                ReceivedAt = MailFixture.Start.AddSeconds(_random.Next(0, 300)),
            };
            StoredMessage stored = fixture.Store.WriteMessage(t, new AccountId(account), message);
            if (usesLabels != 0)
            {
                long? all = Rows<long>(t, "SELECT id FROM folder WHERE account_id = @account AND role = 'all'", new { account }).Cast<long?>().FirstOrDefault();
                if (all is { } folder)
                {
                    Place(fixture, t, stored.Id.Value, account, usesLabels: true, folder);
                }

                FolderId[] labels = asDraft
                    ? [.. Rows<long>(t, "SELECT id FROM folder WHERE account_id = @account AND kind = 'label' AND role = 'drafts'", new { account }).Select(l => new FolderId(l))]
                    : [];
                fixture.Store.SetLabels(t, stored.Id, labels);
            }
            else
            {
                long? draftsFolder = Rows<long>(t, "SELECT id FROM folder WHERE account_id = @account AND kind = 'folder' AND role = 'drafts'", new { account }).Cast<long?>().FirstOrDefault();
                if (asDraft && draftsFolder is { } folder)
                {
                    long epoch = _epochs.GetValueOrDefault(folder, 1);
                    fixture.Store.UpsertPlacement(t, stored.Id, new FolderId(folder), epoch, ++_uids, PlacementFlagSet.Seen | PlacementFlagSet.Draft);
                }
                else
                {
                    Place(fixture, t, stored.Id.Value, account, usesLabels: false, folder: null);
                }
            }

            _log.Add($"  server copy {stored.Id.Value} of draft id={header} in account {account} (draft-like={asDraft})");
        }

        private void DiscardServerDraft(MailFixture fixture, IWriteTransaction t)
        {
            List<long> messages = Rows<long>(t, "SELECT id FROM message WHERE is_draft = 1 AND substr(identity_key, 1, 2) <> 'd:'");
            if (messages.Count == 0)
            {
                return;
            }

            long message = Pick(messages);
            DraftId? tombstone = fixture.Drafts.DiscardServerDraft(t, new MessageId(message));
            _log.Add($"  discard server draft {message}: tombstone {tombstone?.Value}");
        }

        /// <summary>草稿同步記錄了一份伺服器副本，或開始上傳（以資料表直接寫入，草稿同步在之後的工作才實作）。</summary>
        private void RecordRemoteCopy(IWriteTransaction t)
        {
            List<(long Id, long Account, long Revision)> drafts = Rows<(long, long, long)>(t, "SELECT id, account_id, revision FROM draft WHERE revision > 0");
            if (drafts.Count == 0)
            {
                return;
            }

            (long draft, long account, long revision) = Pick(drafts);
            List<long> folders = Rows<long>(t, "SELECT id FROM folder WHERE account_id = @account AND kind = 'folder'", new { account });
            if (_random.Next(2) == 0 && folders.Count > 0)
            {
                t.Connection.Execute(
                    """
                    UPDATE draft SET remote_folder_id = @folder, remote_uid_validity = 1, remote_uid = @uid, remote_state = 'synced',
                                     uploading_revision = NULL, synced_revision = revision
                    WHERE id = @draft
                    """,
                    new { folder = Pick(folders), uid = ++_uids, draft },
                    t.Transaction);
                _log.Add($"  draft {draft} has a server copy");
            }
            else
            {
                t.Connection.Execute(
                    "UPDATE draft SET remote_state = 'uploading', uploading_revision = @revision WHERE id = @draft",
                    new { revision, draft },
                    t.Transaction);
                _log.Add($"  draft {draft} is uploading revision {revision}");
            }
        }

        /// <summary>新的 Message-ID，有時沿用帳號中既有郵件的 Message-ID（讓伺服器上已有的草稿郵件被取代）。</summary>
        private string NewDraftMessageId(IWriteTransaction t, long account)
        {
            List<string> existing = Rows<string>(
                t, "SELECT header_message_id FROM message WHERE account_id = @account AND header_message_id IS NOT NULL", new { account });
            return existing.Count > 0 && _random.Next(10) < 3 ? $"<{Pick(existing)}>" : $"<d{++_messages}@test>";
        }

        private DraftAddresses RandomAddresses() =>
            new([.. Enumerable.Range(0, _random.Next(0, 3)).Select(_ => new EmailAddress(null, Pick(Others)))], [], []);

        /// <summary>
        /// 為隨機的帳號新增別名（位址可能是其他人的位址、它的 + 標記形式，或帳號自己位址的 + 標記形式），或修改、刪除一個別名。
        /// </summary>
        private void IdentityStep(MailFixture fixture, IWriteTransaction t)
        {
            var store = new IdentityStore(fixture.Store, fixture.Time);
            List<(long Id, string Address)> accounts = Rows<(long, string)>(t, "SELECT id, address FROM account");
            List<long> aliases = Rows<long>(t, "SELECT id FROM identity WHERE is_account = 0");
            if (accounts.Count == 0)
            {
                return;
            }

            (long account, string own) = accounts[_identityRandom.Next(accounts.Count)];
            string[] candidates = ["carol@example.com", "Dave+list@example.com", own.Replace("@", "+alias@", StringComparison.Ordinal), $"alias{_identityRandom.Next(3)}@example.org"];
            string address = candidates[_identityRandom.Next(candidates.Length)];
            switch (_identityRandom.Next(3))
            {
                case 0 when aliases.Count > 0:
                    long deleted = aliases[_identityRandom.Next(aliases.Count)];
                    _log.Add($"  delete identity {deleted}: {store.Delete(t, new IdentityId(deleted)).Status}");
                    break;
                case 1 when aliases.Count > 0:
                    long updated = aliases[_identityRandom.Next(aliases.Count)];
                    _log.Add($"  identity {updated} address {address}: {store.Update(t, new IdentityId(updated), new IdentityEdit(address, "Alias", null, null)).Status}");
                    break;
                default:
                    _log.Add($"  add identity {address} to account {account}: {store.Add(t, new AccountId(account), new IdentityEdit(address, "Alias", null, null)).Status}");
                    break;
            }
        }

        private void WithDraft(IWriteTransaction t, string? state, Action<long> action)
        {
            List<long> drafts = state is null
                ? Rows<long>(t, "SELECT id FROM draft")
                : Rows<long>(t, "SELECT id FROM draft WHERE state = @state", new { state });
            if (drafts.Count > 0)
            {
                action(Pick(drafts));
            }
        }

        private readonly record struct Copy(long Message, long Folder, long Epoch, long Uid, long Flags, long Account, long UsesLabels, string Role);

        private readonly record struct Unfinished(long Id, string Kind, string State, long? Folder, long? Epoch, long? Destination, long Account);
    }
}
