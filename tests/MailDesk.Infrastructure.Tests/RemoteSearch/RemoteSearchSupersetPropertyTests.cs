using MailDesk.Core.Mailbox;
using MailDesk.Core.Search;
using MailDesk.Infrastructure.RemoteSearch;
using MailDesk.Infrastructure.Tests.Storage.Search;
using MailKit.Search;
using static MailDesk.Infrastructure.Tests.RemoteSearch.RemoteSearchTesting;
using SearchQuery = MailKit.Search.SearchQuery;
using SearchTerm = MailDesk.Core.Search.SearchTerm;

namespace MailDesk.Infrastructure.Tests.RemoteSearch;

/// <summary>
/// 遠端查詢是本機查詢的超集合：隨機的語法樹與隨機的郵件，本機查詢符合（而且在範圍內）的每一封郵件，遠端都會在它所在的資料夾以送出的條件找到；
/// 規劃說不可能符合的帳號真的沒有符合的郵件。以固定的種子產生，失敗時可以重現。
/// </summary>
/// <remarks>
/// 兩邊以同一個模型比對：文字是不分大小寫的子字串，所以這裡驗證的是轉換的結構（不支援的子樹、否定、常數、資料夾與範圍、
/// 時間的界線、原文 OR 正規化值），不是伺服器的比對方式。伺服器的時區每個案例隨機（UTC−12 到 UTC+14）。
/// 本機的變體索引不在模型中：伺服器只認得送出的原文與正規化值，不認得郵件中其他的寫法，這是公開的限制。
/// 只剩本機條件而不搜尋的帳號與資料夾（<see cref="RemoteSearchPlan.LocalOnlyFolders"/>）是政策，不算漏找。
/// </remarks>
public sealed class RemoteSearchSupersetPropertyTests
{
    private const int Cases = 2_000;

    private static readonly (string Name, string Address)[] People =
    [
        ("Alice", "alice@example.com"), ("Bob", "bob@example.org"), ("张伟", "zhang@example.net"), ("Carol Lee", "carol@example.com"), ("報告人", "report@example.org"),
    ];

    private static readonly string[] Words = ["hello", "world", "report", "软件", "軟體", "设计报告", "報告", "invoice q3", "alice", "Q3報價", "會議"];

    private static readonly string[] TextValues =
        ["hello", "world", "report", "软件", "軟體", "设计报告", "報告", "!!", "invoice q3", "alice", "zhang", "會議", "q3", "bob@example.org", "-"];

    private static readonly string[] PersonValues = ["alice@example.com", "bob@example.org", "zhang@example.net", "Alice", "张伟", "Carol", "carol lee", "report", "張"];

    private static readonly string[] LocationValues = ["inbox", "sent", "drafts", "archive", "Work", "Projects", "專案 2026", "trash", "spam", "starred", "all", "收件匣"];

    private static readonly string[] StateValues = ["unread", "read", "starred", "unstarred", "draft"];

    private static readonly string[] DateValues = ["2026-03-10", "2025-12-31", "2026-12-05", "today", "yesterday"];

    private static readonly string[] RelativeValues = ["3d", "2w", "1m", "1y", "0d"];

    private static readonly string[] SizeValues = ["10k", "100k", "1m", "0"];

    /// <summary>日期與相對時間的值對應到的日期（今天是 2026-12-06）。</summary>
    private static readonly DateOnly[] PivotDays =
    [
        new(2026, 3, 10), new(2025, 12, 31), new(2026, 12, 5), Today, Today.AddDays(-1), Today.AddDays(-3), Today.AddDays(-14), Today.AddMonths(-1), Today.AddYears(-1),
    ];

    private static readonly string[] AccountValues = ["a@example.com", "g@example.com", "Personal", "nobody@example.net"];

    private static readonly SearchLocation[][] Scopes =
    [
        [AllMail, GmailAllView], [Inbox, GmailInbox], [Work], [Projects], [Starred, GmailStarred], [Trash, GmailTrash], [Sent, GmailSent], [GmailAll, Archive],
    ];

    private static readonly (string Address, string Name, AccountId Id)[] Accounts =
        [(ImapAccount.Address, ImapAccount.Name, Imap), (GmailAccount.Address, GmailAccount.Name, Gmail)];

    [Fact]
    public void Every_mail_the_local_query_matches_is_found_by_the_remote_query_of_its_folder()
    {
        var random = new Random(20261206);
        var normalizer = new TestNormalizer();
        int checkedMatches = 0;
        for (int i = 0; i < Cases; i++)
        {
            normalizer.Enabled = random.Next(2) == 0;
            TimeSpan serverOffset = TimeSpan.FromMinutes(random.Next(-12 * 4, 14 * 4 + 1) * 15);
            SearchNode tree = Tree(random, depth: 0);
            SearchLocation[] scope = Scopes[random.Next(Scopes.Length)];
            bool includeTrash = random.Next(4) == 0;
            List<Mail> mails = [.. Enumerable.Range(0, 60).Select(_ => RandomMail(random))];
            RemoteSearchPlanner planner = Planner(normalizer);

            foreach (RemoteSearchAccount account in new[] { ImapAccount, GmailAccount })
            {
                RemoteSearchPlan plan = planner.Plan(tree, account, account.UsesLabels ? GmailFolders : ImapFolders, [.. scope.Select(l => l.Id)], includeTrash);
                foreach (Mail mail in mails.Where(m => m.Account == account.Id && LocalMatch(tree, m, scope, includeTrash, normalizer)))
                {
                    checkedMatches++;
                    string context = $"case {i}: «{tree.ToQueryText()}» scope [{string.Join(", ", scope.Select(l => l.Path))}]"
                        + $" trash {includeTrash} normalizer {normalizer.Enabled} server offset {serverOffset}; {mail}";
                    Assert.True(plan.Outcome != RemoteSearchPlanOutcome.NotApplicable, $"{context}: the plan says no mail of the account can match");
                    if (plan.LocalOnlyFolders.Any(folder => folder.Id == mail.Folder.Id))
                    {
                        continue;
                    }

                    RemoteFolderQuery? folder = plan.Folders.FirstOrDefault(f => f.Folder.Id == mail.Folder.Id);
                    Assert.True(folder is not null, $"{context}: its folder is not searched ({string.Join("; ", Describe(plan))})");
                    bool found = folder.GmailRaw is { } raw
                        ? GmailRawReader.Evaluate(GmailRawReader.Parse(raw), term => GmailTerm(term, mail))
                        : ImapMatches(folder.Query, mail, serverOffset);
                    Assert.True(found, $"{context}: not found by {folder.GmailRaw ?? ImapText(folder.Query)}");
                }
            }
        }

        // 產生的案例中有足夠多的符合，性質才有意義
        Assert.True(checkedMatches > Cases, $"Only {checkedMatches} local matches were checked.");
    }

    private static SearchNode Tree(Random random, int depth)
    {
        int kind = depth >= 3 ? 0 : random.Next(6);
        if (kind <= 2)
        {
            return RandomTerm(random);
        }

        if (kind == 3)
        {
            return new SearchNot(Tree(random, depth + 1));
        }

        List<SearchNode> operands = [.. Enumerable.Range(0, random.Next(2, 4)).Select(_ => Tree(random, depth + 1))];
        return (kind == 4 ? SearchAnd.Combine(operands) : SearchOr.Combine(operands))!;
    }

    private static SearchTerm RandomTerm(Random random)
    {
        static string Pick(Random random, string[] values) => values[random.Next(values.Length)];
        return random.Next(17) switch
        {
            0 or 1 or 2 => new SearchTerm(SearchField.Text, Pick(random, TextValues), isPhrase: true),
            3 => new SearchTerm(SearchField.From, Pick(random, PersonValues), isPhrase: true),
            4 => new SearchTerm(SearchField.To, Pick(random, PersonValues), isPhrase: true),
            5 => new SearchTerm(SearchField.Cc, Pick(random, PersonValues), isPhrase: true),
            6 => new SearchTerm(SearchField.Subject, Pick(random, TextValues), isPhrase: true),
            7 => new SearchTerm(SearchField.Body, Pick(random, TextValues), isPhrase: true),
            8 => new SearchTerm(SearchField.FileName, Pick(random, ["report", "q3.pdf", "软件", "報告"]), isPhrase: true),
            9 => new SearchTerm(SearchField.Location, Pick(random, LocationValues), isPhrase: true),
            10 => new SearchTerm(SearchField.Is, Pick(random, StateValues)),
            11 => new SearchTerm(SearchField.Has, "attachment"),
            12 => new SearchTerm(random.Next(2) == 0 ? SearchField.After : SearchField.Before, Pick(random, DateValues)),
            13 => new SearchTerm(random.Next(2) == 0 ? SearchField.NewerThan : SearchField.OlderThan, Pick(random, RelativeValues)),
            14 => new SearchTerm(random.Next(2) == 0 ? SearchField.Larger : SearchField.Smaller, Pick(random, SizeValues)),
            15 => new SearchTerm(SearchField.Account, Pick(random, AccountValues), isPhrase: true),
            _ => new SearchTerm(SearchField.Location, Pick(random, ["inbox", "Work", "Projects", "trash"]), isPhrase: true),
        };
    }

    private static Mail RandomMail(Random random)
    {
        string Words2() => string.Join(' ', Enumerable.Range(0, random.Next(1, 3)).Select(_ => Words[random.Next(Words.Length)]));
        (string, string)[] Some() => [.. Enumerable.Range(0, random.Next(0, 3)).Select(_ => People[random.Next(People.Length)])];
        bool gmail = random.Next(2) == 0;
        RemoteSearchFolder imapFolder = ImapFolders[random.Next(ImapFolders.Length)];
        SearchLocation folder = gmail
            ? random.Next(5) switch { 0 => GmailSpam, 1 => GmailTrash, _ => GmailAll }
            : Catalog.Locations.Single(l => l.Id == imapFolder.Id);
        SearchLocation[] labels = gmail && folder == GmailAll
            ? [.. new[] { GmailInbox, GmailSent, GmailDrafts, Projects, ChineseLabel }.Where(_ => random.Next(3) == 0)]
            : [];
        // Gmail 的草稿旗標與草稿標籤是同一件事
        // 大多落在查詢中出現的日期的本機午夜前後一天之內（伺服器的時區與本機最多相差 26 小時），讓時間的界線被檢查到
        long received = random.Next(3) == 0
            ? Midnight(Today.AddDays(-random.Next(0, 500))) + random.Next(0, 86_400_000)
            : Midnight(PivotDays[random.Next(PivotDays.Length)]) + (random.Next(-26 * 60, 26 * 60) * 60_000L) + random.Next(0, 60_000);
        return new Mail(
            gmail ? Gmail : Imap,
            folder,
            Words2(),
            People[random.Next(People.Length)],
            Some(),
            Some(),
            Some(),
            random.Next(4) == 0 ? string.Empty : Words2(),
            random.Next(3) == 0 ? Words[random.Next(Words.Length)] + ".pdf" : string.Empty,
            random.Next(2) == 0,
            random.Next(3) == 0,
            gmail && folder == GmailAll ? labels.Contains(GmailDrafts) : random.Next(6) == 0,
            random.Next(3) == 0,
            received,
            random.Next(0, 2_000_000),
            labels);
    }

    private static bool Contains(string haystack, string needle) => haystack.Contains(needle, StringComparison.OrdinalIgnoreCase);

    private static bool Visible(Mail mail) => mail.Folder.Role is not (SearchLocationRole.Trash or SearchLocationRole.Spam);

    /// <summary>本機搜尋（以郵件為單位的範圍）：範圍、垃圾桶與垃圾郵件的排除，以及查詢；只有標點的文字詞項略過。</summary>
    private static bool LocalMatch(SearchNode query, Mail mail, SearchLocation[] scope, bool includeTrash, ISearchTextNormalizer normalizer)
    {
        bool trashInScope = scope.Any(l => l.Kind == SearchLocationKind.Folder && l.Role is SearchLocationRole.Trash or SearchLocationRole.Spam);
        bool inScope = scope.Any(l => l.Account == mail.Account && InLocation(l, mail)) || (includeTrash && !Visible(mail) && scope.Any(l => l.Account == mail.Account));
        bool exclude = !includeTrash && !trashInScope && !PointsToTrash(query, negated: false);
        return inScope && !(exclude && !Visible(mail)) && Local(query, mail, normalizer) == true;
    }

    private static bool PointsToTrash(SearchNode node, bool negated) => node switch
    {
        SearchTerm { Field: SearchField.Location } term => !negated && Catalog.Resolve(term.Value).Any(l => l.Role is SearchLocationRole.Trash or SearchLocationRole.Spam),
        SearchNot not => PointsToTrash(not.Operand, !negated),
        SearchGroup group => group.Operands.Any(o => PointsToTrash(o, negated)),
        _ => false,
    };

    private static bool InLocation(SearchLocation location, Mail mail) => location.Kind switch
    {
        SearchLocationKind.Folder => mail.Folder.Id == location.Id,
        SearchLocationKind.Label => mail.Folder == GmailAll && mail.Labels.Contains(location),
        _ => mail.Account == location.Account && Visible(mail) && (location.Role != SearchLocationRole.Starred || mail.Starred),
    };

    private static bool? Local(SearchNode node, Mail mail, ISearchTextNormalizer normalizer)
    {
        switch (node)
        {
            case SearchTerm term:
                return LocalTerm(term, mail, normalizer);
            case SearchNot not:
                return Local(not.Operand, mail, normalizer) is { } value ? !value : null;
            case SearchGroup group:
                List<bool> values = [.. group.Operands.Select(o => Local(o, mail, normalizer)).OfType<bool>()];
                return values.Count == 0 ? null : group is SearchAnd ? values.All(v => v) : values.Any(v => v);
            default:
                throw new ArgumentOutOfRangeException(nameof(node));
        }
    }

    private static bool? LocalTerm(SearchTerm term, Mail mail, ISearchTextNormalizer normalizer)
    {
        string value = term.Value;
        bool address = term.Field is SearchField.From or SearchField.To or SearchField.Cc && value.Contains('@', StringComparison.Ordinal) && !value.Any(char.IsWhiteSpace);
        if (term.Field is SearchField.Text or SearchField.From or SearchField.To or SearchField.Cc or SearchField.Subject or SearchField.Body or SearchField.FileName
            && !address && value.Length < 3 && !value.Any(char.IsLetterOrDigit))
        {
            return null;
        }

        bool Text(string haystack) => Contains(haystack, value) || (normalizer.Normalize(value) is { } normalized && Contains(haystack, normalized));
        DateOnly today = Today;
        return term.Field switch
        {
            SearchField.Text => Text(mail.AllText),
            SearchField.Subject => Text(mail.Subject),
            SearchField.Body => Text(mail.Body),
            SearchField.FileName => Text(mail.Files),
            SearchField.From => address ? mail.From.Address.Equals(value, StringComparison.OrdinalIgnoreCase) : Text(Mail.Person(mail.From)),
            SearchField.To => address ? mail.Recipients.Any(p => p.Address.Equals(value, StringComparison.OrdinalIgnoreCase)) : Text(mail.RecipientText),
            SearchField.Cc => address ? mail.Cc.Any(p => p.Address.Equals(value, StringComparison.OrdinalIgnoreCase)) : Text(Mail.People(mail.Cc)),
            SearchField.Location => Catalog.Resolve(value).Any(l => InLocation(l, mail)),
            SearchField.Is => value switch
            {
                "unread" => mail.Unread,
                "read" => !mail.Unread,
                "starred" => mail.Starred,
                "unstarred" => !mail.Starred,
                _ => mail.Draft,
            },
            SearchField.Has => mail.Attachment,
            SearchField.After => mail.Received >= Midnight(Date(value).Resolve(today)),
            SearchField.Before => mail.Received < Midnight(Date(value).Resolve(today)),
            SearchField.NewerThan => mail.Received >= Midnight(Relative(value).Start(today)),
            SearchField.OlderThan => mail.Received < Midnight(Relative(value).Start(today)),
            SearchField.Larger => mail.Size > Size(value),
            SearchField.Smaller => mail.Size < Size(value),
            SearchField.Account => Accounts.Any(a => a.Id == mail.Account && (a.Address.Equals(value, StringComparison.OrdinalIgnoreCase) || a.Name.Equals(value, StringComparison.OrdinalIgnoreCase))),
            _ => throw new ArgumentOutOfRangeException(nameof(term)),
        };
    }

    private static long Midnight(DateOnly day) => SearchValues.StartOfDay(day, Zone).ToUnixTimeMilliseconds();

    private static SearchDate Date(string value) => SearchValues.TryParseDate(value, out SearchDate date) ? date : throw new InvalidOperationException(value);

    private static SearchRelativeTime Relative(string value) => SearchValues.TryParseRelativeTime(value, out SearchRelativeTime time) ? time : throw new InvalidOperationException(value);

    private static long Size(string value) => SearchValues.TryParseSize(value, out long bytes) ? bytes : throw new InvalidOperationException(value);

    /// <summary>IMAP 的搜尋條件在模型上求值；日期以伺服器的時區解讀收信時間。</summary>
    private static bool ImapMatches(SearchQuery query, Mail mail, TimeSpan serverOffset)
    {
        DateTime ServerDate() => DateTimeOffset.FromUnixTimeMilliseconds(mail.Received).ToOffset(serverOffset).Date;
        return query switch
        {
            TextSearchQuery text => text.Term switch
            {
                MailKit.Search.SearchTerm.MessageContains => Contains(mail.AllText, text.Text),
                MailKit.Search.SearchTerm.FromContains => Contains(Mail.Person(mail.From), text.Text),
                MailKit.Search.SearchTerm.ToContains => Contains(Mail.People(mail.To), text.Text),
                MailKit.Search.SearchTerm.CcContains => Contains(Mail.People(mail.Cc), text.Text),
                MailKit.Search.SearchTerm.BccContains => Contains(Mail.People(mail.Bcc), text.Text),
                MailKit.Search.SearchTerm.SubjectContains => Contains(mail.Subject, text.Text),
                MailKit.Search.SearchTerm.BodyContains => Contains(mail.Body, text.Text),
                _ => throw new ArgumentOutOfRangeException(nameof(query), text.Term, null),
            },
            UnarySearchQuery not => !ImapMatches(not.Operand, mail, serverOffset),
            BinarySearchQuery { Term: MailKit.Search.SearchTerm.And } and => ImapMatches(and.Left, mail, serverOffset) && ImapMatches(and.Right, mail, serverOffset),
            BinarySearchQuery or => ImapMatches(or.Left, mail, serverOffset) || ImapMatches(or.Right, mail, serverOffset),
            DateSearchQuery { Term: MailKit.Search.SearchTerm.DeliveredAfter } since => ServerDate() >= since.Date.Date,
            DateSearchQuery before => ServerDate() < before.Date.Date,
            NumericSearchQuery { Term: MailKit.Search.SearchTerm.LargerThan } larger => (ulong)mail.Size > larger.Value,
            NumericSearchQuery smaller => (ulong)mail.Size < smaller.Value,
            _ => query.Term switch
            {
                MailKit.Search.SearchTerm.All => true,
                MailKit.Search.SearchTerm.Seen => !mail.Unread,
                MailKit.Search.SearchTerm.NotSeen => mail.Unread,
                MailKit.Search.SearchTerm.Flagged => mail.Starred,
                MailKit.Search.SearchTerm.NotFlagged => !mail.Starred,
                MailKit.Search.SearchTerm.Draft => mail.Draft,
                _ => throw new ArgumentOutOfRangeException(nameof(query), query.Term, null),
            },
        };
    }

    /// <summary>Gmail 的一個運算子在模型上求值；時間以秒比較（after 為大於、before 為小於）。</summary>
    private static bool GmailTerm(GmailRawReader.Term term, Mail mail)
    {
        long seconds = mail.Received / 1000;
        return (term.Field, term.Value) switch
        {
            ("", var text) => Contains(mail.AllText, text),
            ("from", var text) => Contains(Mail.Person(mail.From), text),
            ("to", var text) => Contains(mail.RecipientText, text),
            ("cc", var text) => Contains(Mail.People(mail.Cc), text),
            ("subject", var text) => Contains(mail.Subject, text),
            ("filename", var text) => Contains(mail.Files, text),
            ("in", "inbox") => mail.Labels.Contains(GmailInbox),
            ("in", "sent") => mail.Labels.Contains(GmailSent),
            ("in", "drafts") => mail.Labels.Contains(GmailDrafts),
            ("label", var path) => mail.Labels.Any(label => label.Path == path),
            ("is", "starred") => mail.Starred,
            ("is", "unread") => mail.Unread,
            ("is", "read") => !mail.Unread,
            ("has", "attachment") => mail.Attachment,
            ("after", var value) => seconds > long.Parse(value, System.Globalization.CultureInfo.InvariantCulture),
            ("before", var value) => seconds < long.Parse(value, System.Globalization.CultureInfo.InvariantCulture),
            ("larger", var value) => mail.Size > long.Parse(value, System.Globalization.CultureInfo.InvariantCulture),
            ("smaller", var value) => mail.Size < long.Parse(value, System.Globalization.CultureInfo.InvariantCulture),
            _ => throw new ArgumentOutOfRangeException(nameof(term), term, null),
        };
    }

    /// <summary>模型中的一封郵件：在一個資料夾中的一份副本。</summary>
    private sealed record Mail(
        AccountId Account,
        SearchLocation Folder,
        string Subject,
        (string Name, string Address) From,
        (string Name, string Address)[] To,
        (string Name, string Address)[] Cc,
        (string Name, string Address)[] Bcc,
        string Body,
        string Files,
        bool Unread,
        bool Starred,
        bool Draft,
        bool Attachment,
        long Received,
        long Size,
        SearchLocation[] Labels)
    {
        public IEnumerable<(string Name, string Address)> Recipients => To.Concat(Cc).Concat(Bcc);

        public string RecipientText => People([.. Recipients]);

        public string AllText => string.Join('\n', Subject, Person(From), RecipientText, Body, Files);

        public static string Person((string Name, string Address) person) => person.Name + " " + person.Address;

        public static string People((string Name, string Address)[] people) => string.Join('\n', people.Select(Person));

        public override string ToString() =>
            $"mail in {Folder.Path} «{Subject}» from {Person(From)} to [{RecipientText.Replace('\n', ';')}] cc [{People(Cc).Replace('\n', ';')}] body «{Body}» files «{Files}»"
            + $" unread {Unread} starred {Starred} draft {Draft} attachment {Attachment} received {DateTimeOffset.FromUnixTimeMilliseconds(Received):o} size {Size}"
            + $" labels [{string.Join(", ", Labels.Select(l => l.Path))}]";
    }
}
