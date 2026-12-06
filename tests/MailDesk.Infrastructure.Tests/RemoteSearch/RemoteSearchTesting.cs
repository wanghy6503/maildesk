using System.Globalization;
using System.Text;
using MailDesk.Core.Mailbox;
using MailDesk.Core.Search;
using MailDesk.Infrastructure.RemoteSearch;
using MailDesk.Infrastructure.Storage.Mail;
using MailDesk.Infrastructure.Tests.Storage.Search;
using MailKit.Search;
using SearchQuery = MailKit.Search.SearchQuery;
using SearchTerm = MailKit.Search.SearchTerm;

namespace MailDesk.Infrastructure.Tests.RemoteSearch;

/// <summary>
/// 遠端查詢規劃的測試環境：一個一般的 IMAP 帳號與一個使用標籤的帳號（Gmail）的資料夾、標籤與檢視，固定的今天與本機時區（UTC+8），
/// 以及把結果寫成可以比對的文字的工具。
/// </summary>
internal static class RemoteSearchTesting
{
    public static readonly AccountId Imap = new(1);
    public static readonly AccountId Gmail = new(2);

    public static readonly RemoteSearchAccount ImapAccount = new(Imap, "a@example.com", "Work mail", UsesLabels: false);
    public static readonly RemoteSearchAccount GmailAccount = new(Gmail, "g@example.com", "Personal", UsesLabels: true);

    public static readonly DateOnly Today = new(2026, 12, 6);

    public static readonly TimeZoneInfo Zone = LocalSearchFixture.Zone;

    // 一般的 IMAP 帳號
    public static readonly SearchLocation Inbox = Folder(10, Imap, SearchLocationRole.Inbox, "INBOX");
    public static readonly SearchLocation Sent = Folder(11, Imap, SearchLocationRole.Sent, "Sent");
    public static readonly SearchLocation Drafts = Folder(12, Imap, SearchLocationRole.Drafts, "Drafts");
    public static readonly SearchLocation Archive = Folder(13, Imap, SearchLocationRole.Archive, "Archive");
    public static readonly SearchLocation Work = Folder(14, Imap, null, "Work");
    public static readonly SearchLocation Junk = Folder(15, Imap, SearchLocationRole.Spam, "Junk");
    public static readonly SearchLocation Trash = Folder(16, Imap, SearchLocationRole.Trash, "Trash");
    public static readonly SearchLocation Starred = View(17, Imap, SearchLocationRole.Starred);
    public static readonly SearchLocation AllMail = View(18, Imap, SearchLocationRole.All);

    // 使用標籤的帳號：三個資料夾、系統與使用者的標籤、兩個檢視
    public static readonly SearchLocation GmailAll = Folder(20, Gmail, SearchLocationRole.Archive, "[Gmail]/All Mail");
    public static readonly SearchLocation GmailSpam = Folder(21, Gmail, SearchLocationRole.Spam, "[Gmail]/Spam");
    public static readonly SearchLocation GmailTrash = Folder(22, Gmail, SearchLocationRole.Trash, "[Gmail]/Trash");
    public static readonly SearchLocation GmailInbox = Label(23, Gmail, SearchLocationRole.Inbox, "INBOX");
    public static readonly SearchLocation GmailSent = Label(24, Gmail, SearchLocationRole.Sent, "[Gmail]/Sent Mail");
    public static readonly SearchLocation GmailDrafts = Label(25, Gmail, SearchLocationRole.Drafts, "[Gmail]/Drafts");
    public static readonly SearchLocation Projects = Label(26, Gmail, null, "Projects");
    public static readonly SearchLocation ChineseLabel = Label(27, Gmail, null, "專案 2026");
    public static readonly SearchLocation GmailStarred = View(28, Gmail, SearchLocationRole.Starred);
    public static readonly SearchLocation GmailAllView = View(29, Gmail, SearchLocationRole.All);

    public static readonly SearchLocationCatalog Catalog = new(
        [Inbox, Sent, Drafts, Archive, Work, Junk, Trash, Starred, AllMail, GmailAll, GmailSpam, GmailTrash, GmailInbox, GmailSent, GmailDrafts, Projects, ChineseLabel, GmailStarred, GmailAllView],
        [new KeyValuePair<string, SearchLocationRole>("收件匣", SearchLocationRole.Inbox)]);

    public static readonly RemoteSearchFolder[] ImapFolders =
    [
        Synced(Inbox, CollectionRole.Inbox), Synced(Sent, CollectionRole.Sent), Synced(Drafts, CollectionRole.Drafts), Synced(Archive, CollectionRole.Archive),
        Synced(Work, CollectionRole.General), Synced(Junk, CollectionRole.Junk), Synced(Trash, CollectionRole.Trash),
    ];

    public static readonly RemoteSearchFolder[] GmailFolders = [Synced(GmailAll, CollectionRole.All), Synced(GmailSpam, CollectionRole.Junk), Synced(GmailTrash, CollectionRole.Trash)];

    public static RemoteSearchFolder FolderOf(SearchLocation location) =>
        ImapFolders.Concat(GmailFolders).Single(folder => folder.Id == location.Id);

    public static RemoteSearchPlanner Planner(ISearchTextNormalizer? normalizer = null) =>
        new(Catalog, normalizer ?? NoSearchTextNormalizer.Instance, Today, Zone);

    /// <summary>以範圍規劃一個帳號；查詢文字必須有效。</summary>
    public static RemoteSearchPlan Plan(string query, RemoteSearchAccount account, IEnumerable<SearchLocation> scope, bool includeTrashAndSpam = false, ISearchTextNormalizer? normalizer = null)
    {
        SearchParseResult parsed = SearchQueryParser.Parse(query, Catalog);
        Assert.True(parsed.IsValid, $"«{query}» is not a valid query: {string.Join(", ", parsed.Errors)}");
        return Planner(normalizer).Plan(
            parsed.Query!,
            account,
            account.UsesLabels ? GmailFolders : ImapFolders,
            [.. scope.Select(location => location.Id)],
            includeTrashAndSpam);
    }

    /// <summary>每個資料夾的路徑與條件（IMAP 寫成命令中的樣子，Gmail 是 <c>X-GM-RAW</c> 的文字）。</summary>
    public static string[] Describe(RemoteSearchPlan plan) =>
        [.. plan.Folders.Select(folder => folder.Folder.Path + ": " + (folder.GmailRaw ?? ImapText(folder.Query)))];

    /// <summary>MailKit 的搜尋條件寫成 IMAP 命令中的樣子（AND 並列，OR 與 NOT 前置，字串加引號）。</summary>
    public static string ImapText(SearchQuery query) => query switch
    {
        TextSearchQuery text => Keyword(text.Term) + " \"" + text.Text + "\"",
        UnarySearchQuery { Term: SearchTerm.Not } not => "NOT " + Grouped(not.Operand),
        BinarySearchQuery { Term: SearchTerm.And } and => ImapText(and.Left) + " " + ImapText(and.Right),
        BinarySearchQuery { Term: SearchTerm.Or } or => "OR " + Grouped(or.Left) + " " + Grouped(or.Right),
        DateSearchQuery date => Keyword(date.Term) + " " + date.Date.ToString("dd-MMM-yyyy", CultureInfo.InvariantCulture),
        NumericSearchQuery number => Keyword(number.Term) + " " + number.Value.ToString(CultureInfo.InvariantCulture),
        _ => Keyword(query.Term),
    };

    private static string Grouped(SearchQuery query) => query is BinarySearchQuery { Term: SearchTerm.And } ? "(" + ImapText(query) + ")" : ImapText(query);

    private static string Keyword(SearchTerm term) => term switch
    {
        SearchTerm.MessageContains => "TEXT",
        SearchTerm.FromContains => "FROM",
        SearchTerm.ToContains => "TO",
        SearchTerm.CcContains => "CC",
        SearchTerm.BccContains => "BCC",
        SearchTerm.SubjectContains => "SUBJECT",
        SearchTerm.BodyContains => "BODY",
        SearchTerm.Seen => "SEEN",
        SearchTerm.NotSeen => "UNSEEN",
        SearchTerm.Flagged => "FLAGGED",
        SearchTerm.NotFlagged => "UNFLAGGED",
        SearchTerm.Draft => "DRAFT",
        SearchTerm.DeliveredAfter => "SINCE",
        SearchTerm.DeliveredBefore => "BEFORE",
        SearchTerm.LargerThan => "LARGER",
        SearchTerm.SmallerThan => "SMALLER",
        SearchTerm.GMailRaw => "X-GM-RAW",
        SearchTerm.All => "ALL",
        _ => throw new ArgumentOutOfRangeException(nameof(term), term, null),
    };

    /// <summary><paramref name="day"/> 在本機時區的 0 時的 Unix 秒數。</summary>
    public static long Seconds(DateOnly day) => SearchValues.StartOfDay(day, Zone).ToUnixTimeSeconds();

    private static SearchLocation Folder(long id, AccountId account, SearchLocationRole? role, string path) =>
        new(new FolderId(id), account, SearchLocationKind.Folder, role, path, path);

    private static SearchLocation Label(long id, AccountId account, SearchLocationRole? role, string path) =>
        new(new FolderId(id), account, SearchLocationKind.Label, role, path, path);

    private static SearchLocation View(long id, AccountId account, SearchLocationRole role) =>
        new(new FolderId(id), account, SearchLocationKind.View, role, role == SearchLocationRole.Starred ? "starred" : "all_mail", role.ToString());

    private static RemoteSearchFolder Synced(SearchLocation location, CollectionRole role) => new(location.Id, location.Path, role);
}

/// <summary>
/// 測試用的 Gmail 查詢文字解讀：只認得遠端規劃寫出的語法（詞、引號、欄位、<c>-</c>、<c>OR</c>、括號），
/// 依 Gmail 的優先序（OR 優先於並列的 AND）建立條件，交給呼叫端以模型郵件求值。
/// </summary>
internal static class GmailRawReader
{
    /// <summary>一個條件：欄位（沒有欄位時為空字串）與值。</summary>
    public sealed record Term(string Field, string Value);

    public abstract record Node;

    public sealed record Leaf(Term Term) : Node;

    public sealed record Not(Node Operand) : Node;

    public sealed record And(IReadOnlyList<Node> Operands) : Node;

    public sealed record Or(IReadOnlyList<Node> Operands) : Node;

    public static Node Parse(string raw)
    {
        List<string> tokens = Tokens(raw);
        int index = 0;
        Node node = ParseAnd(tokens, ref index);
        Assert.True(index == tokens.Count, $"Unexpected token '{(index < tokens.Count ? tokens[index] : string.Empty)}' in «{raw}».");
        return node;
    }

    public static bool Evaluate(Node node, Func<Term, bool> term) => node switch
    {
        Leaf leaf => term(leaf.Term),
        Not not => !Evaluate(not.Operand, term),
        And and => and.Operands.All(operand => Evaluate(operand, term)),
        Or or => or.Operands.Any(operand => Evaluate(operand, term)),
        _ => throw new ArgumentOutOfRangeException(nameof(node)),
    };

    private static Node ParseAnd(List<string> tokens, ref int index)
    {
        var operands = new List<Node>();
        while (index < tokens.Count && tokens[index] != ")")
        {
            operands.Add(ParseOr(tokens, ref index));
        }

        Assert.NotEmpty(operands);
        return operands.Count == 1 ? operands[0] : new And(operands);
    }

    private static Node ParseOr(List<string> tokens, ref int index)
    {
        var operands = new List<Node> { ParseUnary(tokens, ref index) };
        while (index < tokens.Count && tokens[index] == "OR")
        {
            index++;
            operands.Add(ParseUnary(tokens, ref index));
        }

        return operands.Count == 1 ? operands[0] : new Or(operands);
    }

    private static Node ParseUnary(List<string> tokens, ref int index)
    {
        string token = tokens[index++];
        if (token == "-")
        {
            return new Not(ParseUnary(tokens, ref index));
        }

        if (token == "(")
        {
            Node inner = ParseAnd(tokens, ref index);
            Assert.Equal(")", tokens[index++]);
            return inner;
        }

        int colon = token.IndexOf(':', StringComparison.Ordinal);
        bool hasField = colon > 0 && !token.StartsWith('"') && token[..colon].All(char.IsAsciiLetterLower);
        string field = hasField ? token[..colon] : string.Empty;
        string value = hasField ? token[(colon + 1)..] : token;
        return new Leaf(new Term(field, value.Length >= 2 && value[0] == '"' && value[^1] == '"' ? value[1..^1] : value));
    }

    /// <summary>以空白與括號分開；引號中的空白與括號屬於值，前置的 <c>-</c> 是獨立的記號。</summary>
    private static List<string> Tokens(string raw)
    {
        var tokens = new List<string>();
        var current = new StringBuilder();
        bool quoted = false;
        foreach (char c in raw)
        {
            if (quoted)
            {
                current.Append(c);
                quoted = c != '"';
                continue;
            }

            if (c == '"')
            {
                current.Append(c);
                quoted = true;
            }
            else if (c is ' ' or '(' or ')')
            {
                Flush();
                if (c != ' ')
                {
                    tokens.Add(c.ToString());
                }
            }
            else if (c == '-' && current.Length == 0)
            {
                tokens.Add("-");
            }
            else
            {
                current.Append(c);
            }
        }

        Assert.False(quoted, $"Unbalanced quote in «{raw}».");
        Flush();
        return tokens;

        void Flush()
        {
            if (current.Length > 0)
            {
                tokens.Add(current.ToString());
                current.Clear();
            }
        }
    }
}
