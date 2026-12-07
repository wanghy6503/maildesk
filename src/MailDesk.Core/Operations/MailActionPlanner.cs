using MailDesk.Core.Mailbox;

namespace MailDesk.Core.Operations;

/// <summary>
/// 依策略表把動作轉成一個批次的操作。
/// </summary>
/// <remarks>
/// 純函式：只依輸入計算，不讀時間、不讀設定、不做任何輸入輸出，同樣的輸入一定得到同樣的計畫
/// （操作依第一次用到的順序排列，每個操作的目標依郵件識別碼與 UID 排序）。沒有狀態，可以共用一個實例。
/// </remarks>
public sealed class MailActionPlanner : IMailActionPlanner
{
    /// <inheritdoc/>
    /// <exception cref="ArgumentException">
    /// 作用對象中有討論串的帳號沒有附上事實，或動作的目的地是寄件備份或草稿（它們不是搬移的目的地，
    /// 介面的移動選擇器與拖放不提供它們）。
    /// </exception>
    public OperationPlan Plan(
        MailAction action,
        MailboxView view,
        IReadOnlyList<ThreadFacts> threads,
        IReadOnlyDictionary<AccountId, AccountFacts> accounts)
    {
        ArgumentNullException.ThrowIfNull(action);
        ArgumentNullException.ThrowIfNull(view);
        ArgumentNullException.ThrowIfNull(threads);
        ArgumentNullException.ThrowIfNull(accounts);

        OperationBatchBuilder batch = new();
        List<ThreadId> changed = [];
        List<ThreadId> unchanged = [];
        List<SkippedThread> skipped = [];

        foreach (ThreadFacts thread in threads)
        {
            if (!accounts.TryGetValue(thread.Account, out AccountFacts? account))
            {
                throw new ArgumentException("Every thread's account needs its facts.", nameof(accounts));
            }

            if (!account.CanOperate)
            {
                skipped.Add(new SkippedThread(thread.Id, SkipReason.AccountUnavailable));
                continue;
            }

            // 資料夾或標籤的檢視指名的集合不屬於這個帳號：討論串屬於其他帳號
            if (MailViewPlacements.Of(view, account) is not MailViewPlacement placement)
            {
                skipped.Add(new SkippedThread(thread.Id, SkipReason.OtherAccount));
                continue;
            }

            int before = batch.TargetCount;
            SkipReason? reason = new ThreadPlanner(view, placement, account, thread, batch).Run(action);
            if (reason is SkipReason skip)
            {
                skipped.Add(new SkippedThread(thread.Id, skip));
            }
            else if (batch.TargetCount > before)
            {
                changed.Add(thread.Id);
            }
            else
            {
                unchanged.Add(thread.Id);
            }
        }

        return new OperationPlan(batch.Build(), changed, unchanged, skipped);
    }

    /// <summary>
    /// 動作在一個帳號、目前的檢視中實際執行的動作：「從這個檢視移除」與拖放轉成策略表上的動作，
    /// 垃圾桶檢視中的刪除轉成永久刪除，其他動作就是它自己。介面以它說明結果（例如「已封存」而不是「已從這個檢視移除」）。
    /// </summary>
    /// <param name="action">使用者的動作。</param>
    /// <param name="view">目前的檢視。</param>
    /// <param name="account">作用對象所屬的帳號。</param>
    /// <returns>
    /// 實際的動作；檢視指名的集合或拖放的目標不屬於這個帳號，或這個檢視沒有定義「從這個檢視移除」時為 <see langword="null"/>。
    /// </returns>
    /// <exception cref="ArgumentException">拖放的目標是寄件備份或草稿。</exception>
    public static MailActionKind? ResolveKind(MailAction action, MailboxView view, AccountFacts account)
    {
        ArgumentNullException.ThrowIfNull(action);
        ArgumentNullException.ThrowIfNull(view);
        ArgumentNullException.ThrowIfNull(account);

        // 本機封存沒有伺服器的角色，有自己的策略（刪除一律是永久刪除）
        if (account.IsLocalArchive)
        {
            return LocalArchive.LocalArchiveActions.ResolveKind(action, view, account);
        }

        if (MailViewPlacements.Of(view, account) is not MailViewPlacement placement)
        {
            return null;
        }

        (MailActionKind kind, _, SkipReason? skip) = Resolve(action, view, placement, account);
        if (skip is not null)
        {
            return null;
        }

        return action.Kind == MailActionKind.Delete && placement == MailViewPlacement.Trash ? MailActionKind.DeletePermanently : kind;
    }

    /// <summary>把「從這個檢視移除」與拖放換成策略表上的動作；其他動作原樣傳回。</summary>
    private static (MailActionKind Kind, FolderId? Target, SkipReason? Skip) Resolve(
        MailAction action,
        MailboxView view,
        MailViewPlacement placement,
        AccountFacts account)
    {
        switch (action.Kind)
        {
            case MailActionKind.RemoveFromView:
                return placement switch
                {
                    MailViewPlacement.Sent or MailViewPlacement.Drafts or MailViewPlacement.Junk or MailViewPlacement.Trash
                        => (action.Kind, null, SkipReason.NotApplicableInView),
                    MailViewPlacement.Starred => (MailActionKind.Unstar, null, null),
                    MailViewPlacement.Archive or MailViewPlacement.AllMailView => (MailActionKind.Delete, null, null),
                    MailViewPlacement.Label => (MailActionKind.RemoveLabel, view.Folder, null),
                    MailViewPlacement.GeneralFolder when account.UsesLabels => (MailActionKind.RemoveLabel, view.Folder, null),
                    // 統一收件匣、收件匣、一般資料夾與搜尋結果
                    _ => (MailActionKind.Archive, null, null),
                };

            case MailActionKind.DropOn:
                if (account.Find(action.Target!.Value) is not CollectionFacts destination)
                {
                    return (action.Kind, null, SkipReason.OtherAccount);
                }

                if (MailActionAvailability.DropAction(destination, account.UsesLabels) is not MailActionKind dropped)
                {
                    throw new ArgumentException("Sent and drafts do not accept a drop.", nameof(action));
                }

                bool keepsTarget = dropped is MailActionKind.MoveToFolder or MailActionKind.MoveToLabel;
                return (dropped, keepsTarget ? destination.Id : null, null);

            default:
                return (action.Kind, action.Target, null);
        }
    }

    /// <summary>
    /// 把目標累積成操作：同一個帳號、同一個資料夾與世代（或同一個搬移產生的待定副本）、
    /// 同一種命令的目標合成一個操作。
    /// </summary>
    private sealed class OperationBatchBuilder
    {
        private readonly List<Group> _groups = [];
        private readonly Dictionary<GroupKey, int> _index = [];

        /// <summary>已經加入的目標數；用來判斷一個討論串有沒有產生操作。</summary>
        public int TargetCount { get; private set; }

        /// <summary>
        /// 加入一個目標，傳回它所屬的操作在計畫中的位置。同一封郵件被一起搬移的多份副本在投影中是多份相同的待定副本，
        /// 而一個待定副本的目標已經指它們全部，所以重複的只加入一次。
        /// </summary>
        public int Add(AccountId account, FolderId folder, OperationIntent intent, OperationTarget target)
        {
            uint epoch = target.Copy is ConfirmedCopy confirmed ? confirmed.Epoch : 0u;
            CopyRef? producer = target.Copy is ConfirmedCopy ? null : target.Copy;
            GroupKey key = new(account, folder, intent, epoch, producer);
            if (!_index.TryGetValue(key, out int at))
            {
                at = _groups.Count;
                _index.Add(key, at);
                _groups.Add(new Group(account, folder, intent));
            }

            if (producer is not null && _groups[at].Targets.Exists(t => t.Message == target.Message))
            {
                return at;
            }

            _groups[at].Targets.Add(target);
            TargetCount++;
            return at;
        }

        public IReadOnlyList<PlannedOperation> Build() =>
        [
            .. _groups.Select(group => new PlannedOperation(
                group.Account,
                group.Folder,
                group.Intent,
                [.. group.Targets.OrderBy(target => target.Message.Value).ThenBy(Uid)])),
        ];

        private static uint Uid(OperationTarget target) => target.Copy is ConfirmedCopy copy ? copy.Uid : 0u;

        private sealed record Group(AccountId Account, FolderId Folder, OperationIntent Intent)
        {
            public List<OperationTarget> Targets { get; } = [];
        }

        private readonly record struct GroupKey(AccountId Account, FolderId Folder, OperationIntent Intent, uint Epoch, CopyRef? Producer);
    }

    /// <summary>一個討論串在一個帳號下的策略。</summary>
    private sealed class ThreadPlanner(
        MailboxView view,
        MailViewPlacement placement,
        AccountFacts account,
        ThreadFacts thread,
        OperationBatchBuilder batch)
    {
        /// <summary>產生這個討論串的操作；傳回略過的原因，或 <see langword="null"/> 表示已處理。</summary>
        public SkipReason? Run(MailAction action)
        {
            (MailActionKind kind, FolderId? target, SkipReason? skip) = MailActionPlanner.Resolve(action, view, placement, account);
            if (skip is SkipReason reason)
            {
                return reason;
            }

            // 垃圾桶的檢視中，刪除的命令改為永久刪除；拖到垃圾桶與從檢視移除不走這一條
            if (action.Kind == MailActionKind.Delete && placement == MailViewPlacement.Trash)
            {
                kind = MailActionKind.DeletePermanently;
            }

            return kind switch
            {
                MailActionKind.MarkRead => MarkRead(),
                MailActionKind.MarkUnread => MarkUnread(action.Message),
                MailActionKind.Star => Star(action.Message),
                MailActionKind.Unstar => Unstar(action.Message),
                MailActionKind.Archive => Archive(),
                MailActionKind.Delete => Delete(action.Message),
                MailActionKind.DeletePermanently => DeletePermanently(action.Message),
                MailActionKind.MarkJunk => MarkJunk(),
                MailActionKind.MarkNotJunk => MarkNotJunk(),
                MailActionKind.MoveToFolder => MoveTo(target!.Value),
                MailActionKind.MoveToLabel => account.UsesLabels ? MoveTo(target!.Value) : SkipReason.LabelsNotSupported,
                MailActionKind.AddLabel => SetLabelOnly(target!.Value, true),
                MailActionKind.RemoveLabel => SetLabelOnly(target!.Value, false),
                MailActionKind.MarkAnswered => MarkReplied(action.Message!.Value, MailFlagKind.Answered),
                MailActionKind.MarkForwarded => MarkReplied(action.Message!.Value, MailFlagKind.Forwarded),
                _ => throw new ArgumentOutOfRangeException(nameof(action), action.Kind, "Unknown action."),
            };
        }

        // ── 策略表的每一列 ──────────────────────────────────────────────

        /// <summary>討論串中每封未讀郵件的每一份沒有已讀旗標的副本設為已讀。</summary>
        private SkipReason? MarkRead()
        {
            foreach (MessageFacts message in thread.Messages)
            {
                foreach (CopyFacts copy in Ordered(message.Copies).Where(copy => !copy.Seen))
                {
                    SetFlag(message, copy, MailFlagKind.Seen, true);
                }
            }

            return null;
        }

        /// <summary>選出的郵件的一份副本設為未讀；一封未讀已經讓整個討論串成為未讀。</summary>
        private SkipReason? MarkUnread(MessageId? named)
        {
            if (Chosen(named) is not MessageFacts message || PreferredCopy(message) is not CopyFacts copy || !copy.Seen)
            {
                return null;
            }

            SetFlag(message, copy, MailFlagKind.Seen, false);
            return null;
        }

        /// <summary>沒有星號時，選出的郵件的一份副本加上星號；不是每一封都加。</summary>
        private SkipReason? Star(MessageId? named)
        {
            if (Chosen(named) is not MessageFacts message)
            {
                return null;
            }

            IEnumerable<MessageFacts> scope = named is null ? thread.Messages : [message];
            if (scope.Any(candidate => candidate.Copies.Any(copy => copy.Flagged)))
            {
                return null;
            }

            if (PreferredCopy(message) is CopyFacts copy)
            {
                SetFlag(message, copy, MailFlagKind.Flagged, true);
            }

            return null;
        }

        /// <summary>每一份有星號的副本都移除星號。</summary>
        private SkipReason? Unstar(MessageId? named)
        {
            foreach (MessageFacts message in Scope(named))
            {
                foreach (CopyFacts copy in Ordered(message.Copies).Where(copy => copy.Flagged))
                {
                    SetFlag(message, copy, MailFlagKind.Flagged, false);
                }
            }

            return null;
        }

        /// <summary>
        /// 寄出回覆或轉寄之後：指定的那一封郵件每一份還沒有該旗標的副本加上已回覆或已轉寄，不論檢視與副本所在的資料夾
        /// （旗標屬於每一份副本，其他用戶端在哪個資料夾看到它都應該看到已回覆）。郵件已不在討論串中時沒有需要變更。
        /// </summary>
        private SkipReason? MarkReplied(MessageId named, MailFlagKind flag)
        {
            foreach (MessageFacts message in Scope(named))
            {
                foreach (CopyFacts copy in Ordered(message.Copies).Where(copy => !(flag == MailFlagKind.Answered ? copy.Answered : copy.Forwarded)))
                {
                    SetFlag(message, copy, flag, true);
                }
            }

            return null;
        }

        /// <summary>封存：不使用標籤的帳號搬到封存資料夾；使用標籤的帳號去掉收件匣標籤。</summary>
        private SkipReason? Archive()
        {
            if (account.WithRole(FolderRole.Archive)?.Id is not FolderId archive)
            {
                return SkipReason.NoArchiveFolder;
            }

            if (!account.UsesLabels)
            {
                // 封存的意思是離開收件匣。沒有單一來源資料夾的檢視（星號、所有郵件、搜尋結果）
                // 因此只搬收件匣中的副本，已經歸檔到其他資料夾的副本不被一起搬進封存。
                bool inboxOnly = placement is MailViewPlacement.Starred or MailViewPlacement.AllMailView or MailViewPlacement.Search;
                return MoveSourceScope(archive, inboxOnly);
            }

            // 使用標籤的帳號在垃圾郵件或垃圾桶的檢視中，封存是把其中的副本救回所有郵件
            if (placement is MailViewPlacement.Junk or MailViewPlacement.Trash)
            {
                foreach (MessageFacts message in Movable(null))
                {
                    foreach (CopyFacts copy in Ordered(message.Copies).Where(copy => copy.Folder == view.Folder))
                    {
                        Move(message, copy, archive);
                    }
                }

                return null;
            }

            if (account.WithRole(FolderRole.Inbox)?.Id is not FolderId inbox)
            {
                return SkipReason.NoInbox;
            }

            // 不限定來源：帶有收件匣標籤的郵件都去掉它
            foreach (MessageFacts message in Movable(null))
            {
                if (InAllMail(message, archive) is CopyFacts copy && message.Labels.Contains(inbox))
                {
                    SetLabel(message, copy.Copy, archive, inbox, false);
                }
            }

            return null;
        }

        /// <summary>刪除：不在垃圾桶的副本搬到垃圾桶；使用標籤的帳號作用在整個討論串。</summary>
        private SkipReason? Delete(MessageId? named)
        {
            if (account.WithRole(FolderRole.Trash)?.Id is not FolderId trash)
            {
                return SkipReason.NoTrashFolder;
            }

            return MoveOut(named, trash);
        }

        /// <summary>永久刪除討論串在垃圾桶與垃圾郵件中的副本。</summary>
        private SkipReason? DeletePermanently(MessageId? named)
        {
            foreach (MessageFacts message in Movable(named))
            {
                foreach (CopyFacts copy in Ordered(message.Copies).Where(copy => RoleOf(copy.Folder) is FolderRole.Trash or FolderRole.Junk))
                {
                    batch.Add(account.Id, copy.Folder, new ExpungeIntent(), new OperationTarget(message.Id, copy.Copy));
                }
            }

            return null;
        }

        /// <summary>標為垃圾郵件：不在垃圾郵件的副本搬到垃圾郵件；使用標籤的帳號作用在整個討論串。</summary>
        private SkipReason? MarkJunk()
        {
            if (account.WithRole(FolderRole.Junk)?.Id is not FolderId junk)
            {
                return SkipReason.NoJunkFolder;
            }

            return MoveOut(null, junk);
        }

        /// <summary>
        /// 不是垃圾郵件：垃圾郵件中的副本搬到收件匣；使用標籤的帳號搬到所有郵件，繫結後加上收件匣標籤，
        /// 郵件因此真的回到收件匣，而不是停在封存的狀態。
        /// </summary>
        private SkipReason? MarkNotJunk()
        {
            if (account.WithRole(FolderRole.Junk)?.Id is not FolderId junk)
            {
                return SkipReason.NoJunkFolder;
            }

            if (account.WithRole(FolderRole.Inbox)?.Id is not FolderId inbox)
            {
                return SkipReason.NoInbox;
            }

            FolderId destination = inbox;
            FolderId? allMail = null;
            if (account.UsesLabels)
            {
                if (account.WithRole(FolderRole.Archive)?.Id is not FolderId archive)
                {
                    return SkipReason.NoArchiveFolder;
                }

                destination = archive;
                allMail = archive;
            }

            foreach (MessageFacts message in Movable(null))
            {
                foreach (CopyFacts copy in Ordered(message.Copies).Where(copy => copy.Folder == junk))
                {
                    int move = Move(message, copy, destination);
                    if (allMail is FolderId folder && !message.Labels.Contains(inbox))
                    {
                        AddLabelAfterMove(message, move, folder, inbox);
                    }
                }
            }

            return null;
        }

        /// <summary>移到一個資料夾或標籤；拖放與移動選擇器都走這一條，依目的地的角色分流。</summary>
        private SkipReason? MoveTo(FolderId target)
        {
            if (account.Find(target) is not CollectionFacts destination)
            {
                return SkipReason.OtherAccount;
            }

            if (destination.Role is FolderRole.Sent or FolderRole.Drafts)
            {
                throw new ArgumentException("Sent and drafts are not move destinations.", nameof(target));
            }

            if (destination.Role == FolderRole.Trash)
            {
                return Delete(null);
            }

            if (destination.Role == FolderRole.Junk)
            {
                return MarkJunk();
            }

            if (!account.UsesLabels)
            {
                return MoveSourceScope(destination.Id);
            }

            if (account.WithRole(FolderRole.Archive)?.Id is not FolderId allMail)
            {
                return SkipReason.NoArchiveFolder;
            }

            // 目的地是所有郵件時只去掉目前的標籤；是收件匣標籤時只加上它，不動使用者其他的分類
            FolderId? add = destination.Id == allMail ? null : destination.Id;
            FolderId? remove;
            if (destination.Role == FolderRole.Inbox)
            {
                remove = null;
            }
            else if (CurrentLabel is FolderId current)
            {
                remove = current == add ? null : current;
            }
            else if (account.WithRole(FolderRole.Inbox)?.Id is FolderId inbox)
            {
                remove = inbox == add ? null : inbox;
            }
            else
            {
                return SkipReason.NoInbox;
            }

            foreach (MessageFacts message in Movable(null))
            {
                if (InAllMail(message, allMail) is CopyFacts inAllMail)
                {
                    if (add is FolderId added && !message.Labels.Contains(added))
                    {
                        SetLabel(message, inAllMail.Copy, allMail, added, true);
                    }

                    if (remove is FolderId removed && message.Labels.Contains(removed))
                    {
                        SetLabel(message, inAllMail.Copy, allMail, removed, false);
                    }

                    continue;
                }

                // 在垃圾郵件或垃圾桶中的郵件先回到所有郵件，繫結後才加上標籤
                foreach (CopyFacts copy in Ordered(message.Copies).Where(copy => RoleOf(copy.Folder) is FolderRole.Junk or FolderRole.Trash))
                {
                    int move = Move(message, copy, allMail);
                    if (add is FolderId added && !message.Labels.Contains(added))
                    {
                        AddLabelAfterMove(message, move, allMail, added);
                    }
                }
            }

            return null;
        }

        /// <summary>標籤選擇器：在所有郵件中的郵件加上或去掉一個標籤，不動它們的位置。</summary>
        private SkipReason? SetLabelOnly(FolderId target, bool value)
        {
            if (!account.UsesLabels)
            {
                return SkipReason.LabelsNotSupported;
            }

            if (account.Find(target) is null)
            {
                return SkipReason.OtherAccount;
            }

            if (account.WithRole(FolderRole.Archive)?.Id is not FolderId allMail)
            {
                return SkipReason.NoArchiveFolder;
            }

            foreach (MessageFacts message in thread.Messages)
            {
                if (InAllMail(message, allMail) is CopyFacts copy && message.Labels.Contains(target) != value)
                {
                    SetLabel(message, copy.Copy, allMail, target, value);
                }
            }

            return null;
        }

        // ── 共用的搬移 ──────────────────────────────────────────────────

        /// <summary>來源範圍中不在目的地的副本搬到目的地；只看收件匣時改以收件匣為來源。</summary>
        private SkipReason? MoveSourceScope(FolderId destination, bool inboxOnly = false)
        {
            FolderId? inbox = account.WithRole(FolderRole.Inbox)?.Id;
            if (inboxOnly)
            {
                if (inbox is null)
                {
                    return SkipReason.NoInbox;
                }
            }
            else if (MissingSourceFolder() is SkipReason missing)
            {
                return missing;
            }

            foreach (MessageFacts message in Movable(null))
            {
                foreach (CopyFacts copy in Ordered(message.Copies))
                {
                    if (copy.Folder == destination || !(inboxOnly ? copy.Folder == inbox : InSourceScope(copy)))
                    {
                        continue;
                    }

                    Move(message, copy, destination);
                }
            }

            return null;
        }

        /// <summary>
        /// 把郵件趕出目前的位置：不使用標籤的帳號只動來源範圍中的副本，符合資料夾式用戶端只處理目前資料夾的慣例；
        /// 使用標籤的帳號動整個討論串，符合標籤式用戶端的慣例，並記錄原本的標籤供復原補回。
        /// </summary>
        private SkipReason? MoveOut(MessageId? named, FolderId destination)
        {
            if (!account.UsesLabels && MissingSourceFolder() is SkipReason missing)
            {
                return missing;
            }

            foreach (MessageFacts message in Movable(named))
            {
                foreach (CopyFacts copy in Ordered(message.Copies))
                {
                    if (copy.Folder == destination || (!account.UsesLabels && !InSourceScope(copy)))
                    {
                        continue;
                    }

                    Move(message, copy, destination, account.UsesLabels ? message.Labels : null);
                }
            }

            return null;
        }

        private int Move(MessageFacts message, CopyFacts copy, FolderId destination, IReadOnlyList<FolderId>? previousLabels = null) =>
            batch.Add(
                account.Id,
                copy.Folder,
                new MoveIntent(destination),
                new OperationTarget(message.Id, copy.Copy) { PreviousLabels = previousLabels });

        /// <summary>旗標一律是明確的目標值；只有與目標值不同的副本成為目標，所以原本的值就是目標值的相反。</summary>
        private void SetFlag(MessageFacts message, CopyFacts copy, MailFlagKind flag, bool value) =>
            batch.Add(
                account.Id,
                copy.Folder,
                new SetFlagIntent(flag, value),
                new OperationTarget(message.Id, copy.Copy) { Previous = !value });

        private void SetLabel(MessageFacts message, CopyRef copy, FolderId allMail, FolderId label, bool value) =>
            batch.Add(
                account.Id,
                allMail,
                new SetLabelIntent(label, value),
                new OperationTarget(message.Id, copy) { Previous = message.Labels.Contains(label) });

        private void AddLabelAfterMove(MessageFacts message, int move, FolderId allMail, FolderId label) =>
            batch.Add(
                account.Id,
                allMail,
                new SetLabelIntent(label, true),
                new OperationTarget(message.Id, new PlannedCopy(move)) { Previous = false });

        // ── 檢視與帳號的事實 ────────────────────────────────────────────

        /// <summary>使用標籤的帳號中，檢視對應的目前的標籤。</summary>
        private FolderId? CurrentLabel => placement switch
        {
            MailViewPlacement.Inbox => account.WithRole(FolderRole.Inbox)?.Id,
            MailViewPlacement.Sent => account.WithRole(FolderRole.Sent)?.Id,
            MailViewPlacement.Label => view.Folder,
            _ => null,
        };

        /// <summary>檢視所在的集合；檢視不是單一集合時沒有。</summary>
        private FolderId? CurrentCollection => placement switch
        {
            MailViewPlacement.Inbox => account.WithRole(FolderRole.Inbox)?.Id,
            MailViewPlacement.Sent => account.WithRole(FolderRole.Sent)?.Id,
            MailViewPlacement.Drafts => account.WithRole(FolderRole.Drafts)?.Id,
            MailViewPlacement.GeneralFolder or MailViewPlacement.Label or MailViewPlacement.Archive
                or MailViewPlacement.Junk or MailViewPlacement.Trash => view.Folder,
            _ => null,
        };

        /// <summary>統一收件匣的來源範圍是帳號的收件匣，帳號沒有收件匣時整個討論串略過。</summary>
        private SkipReason? MissingSourceFolder() =>
            placement == MailViewPlacement.Inbox && account.WithRole(FolderRole.Inbox) is null ? SkipReason.NoInbox : null;

        /// <summary>副本在檢視的來源範圍中。</summary>
        private bool InSourceScope(CopyFacts copy) => placement switch
        {
            MailViewPlacement.Inbox => copy.Folder == account.WithRole(FolderRole.Inbox)?.Id,
            MailViewPlacement.Sent => copy.Folder == account.WithRole(FolderRole.Sent)?.Id,
            MailViewPlacement.Drafts => copy.Folder == account.WithRole(FolderRole.Drafts)?.Id,

            // 沒有單一資料夾的檢視：排除寄件備份、草稿、垃圾郵件與垃圾桶，避免把已刪除的副本隨搬移救回
            MailViewPlacement.Starred or MailViewPlacement.AllMailView or MailViewPlacement.Search =>
                RoleOf(copy.Folder) is not (FolderRole.Sent or FolderRole.Drafts or FolderRole.Junk or FolderRole.Trash),
            _ => copy.Folder == view.Folder,
        };

        private FolderRole RoleOf(FolderId folder) => account.Find(folder)?.Role ?? FolderRole.General;

        /// <summary>郵件可見：至少一份副本所在資料夾的角色不是垃圾桶或垃圾郵件。</summary>
        private bool IsVisible(MessageFacts message) =>
            message.Copies.Any(copy => RoleOf(copy.Folder) is not (FolderRole.Trash or FolderRole.Junk));

        private static CopyFacts? InAllMail(MessageFacts message, FolderId allMail) =>
            message.Copies.FirstOrDefault(copy => copy.Folder == allMail);

        /// <summary>動作作用的郵件；逐封的命令只作用在指定的那一封。</summary>
        private IEnumerable<MessageFacts> Scope(MessageId? named) =>
            named is MessageId id ? thread.Messages.Where(message => message.Id == id) : thread.Messages;

        /// <summary>會被搬動的郵件：草稿不隨討論串封存、刪除、搬移或標為垃圾郵件。</summary>
        private IEnumerable<MessageFacts> Movable(MessageId? named) => Scope(named).Where(message => !message.IsDraft);

        /// <summary>
        /// 標為未讀與加上星號作用的郵件：最後一封可見、不是草稿的郵件；
        /// 檢視是集合時，優先取屬於該集合的最後一封。逐封的命令指定時就是那一封。
        /// </summary>
        private MessageFacts? Chosen(MessageId? named)
        {
            if (named is MessageId id)
            {
                return thread.Messages.FirstOrDefault(message => message.Id == id);
            }

            List<MessageFacts> candidates = [.. thread.Messages.Where(message => !message.IsDraft && IsVisible(message))];
            if (CurrentCollection is FolderId collection)
            {
                List<MessageFacts> inCollection = [.. candidates.Where(message => Belongs(message, collection))];
                if (inCollection.Count > 0)
                {
                    candidates = inCollection;
                }
            }

            return candidates.OrderBy(message => message.Received).ThenBy(message => message.Id.Value).LastOrDefault();
        }

        private bool Belongs(MessageFacts message, FolderId collection) =>
            message.Copies.Any(copy => copy.Folder == collection)
            || (account.UsesLabels && message.Labels.Contains(collection));

        /// <summary>副本的固定順序，讓同樣的輸入一定得到同樣的計畫。</summary>
        private static IEnumerable<CopyFacts> Ordered(IReadOnlyList<CopyFacts> copies) => copies
            .OrderBy(copy => copy.Folder.Value)
            .ThenBy(copy => copy.Copy is ConfirmedCopy confirmed ? confirmed.Uid : uint.MaxValue)
            .ThenBy(copy => copy.Copy is PendingCopy pending ? pending.Operation : 0L);

        /// <summary>一份副本，優先取來源範圍中的。</summary>
        private CopyFacts? PreferredCopy(MessageFacts message)
        {
            List<CopyFacts> ordered = [.. Ordered(message.Copies)];
            return ordered.Find(InSourceScope) ?? ordered.FirstOrDefault();
        }
    }
}
