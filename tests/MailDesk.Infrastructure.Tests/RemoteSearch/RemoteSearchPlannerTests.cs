using MailDesk.Core.Search;
using MailDesk.Infrastructure.RemoteSearch;
using MailDesk.Infrastructure.Tests.Storage.Search;
using static MailDesk.Infrastructure.Tests.RemoteSearch.RemoteSearchTesting;

namespace MailDesk.Infrastructure.Tests.RemoteSearch;

/// <summary>
/// 每個詞項在 IMAP 與 Gmail 的寫法、超集合的取代規則、只有本機條件時不送出、簡繁通用的原文 OR 正規化值，
/// 以及範圍、<c>in:</c> 與垃圾桶、垃圾郵件決定搜尋哪些資料夾。範圍是帳號的所有郵件時，IMAP 搜尋垃圾桶與垃圾郵件以外的資料夾，
/// Gmail 只搜尋所有郵件而不加範圍的運算子，所以表格只看條件本身。
/// </summary>
public sealed class RemoteSearchPlannerTests
{
    private const string ImapEverywhere = "INBOX|Sent|Drafts|Archive|Work";

    public static TheoryData<string, string> ImapTerms => new()
    {
        { "hello", "TEXT \"hello\"" },
        { "\"two words\"", "TEXT \"two words\"" },
        { "報價單", "TEXT \"報價單\"" },
        { "from:alice@example.com", "FROM \"alice@example.com\"" },
        { "from:Alice", "FROM \"Alice\"" },
        { "to:bob@example.org", "OR TO \"bob@example.org\" OR CC \"bob@example.org\" BCC \"bob@example.org\"" },
        { "cc:carol", "CC \"carol\"" },
        { "subject:report", "SUBJECT \"report\"" },
        { "body:invoice", "BODY \"invoice\"" },

        // IMAP 不能搜尋附件檔名與有附件：以「全部」取代，只剩其他條件
        { "hello filename:q3.pdf", "TEXT \"hello\"" },
        { "hello has:attachment", "TEXT \"hello\"" },
        { "is:unread hello", "UNSEEN TEXT \"hello\"" },
        { "is:read hello", "SEEN TEXT \"hello\"" },
        { "is:starred hello", "FLAGGED TEXT \"hello\"" },
        { "is:unstarred hello", "UNFLAGGED TEXT \"hello\"" },
        { "is:draft hello", "DRAFT TEXT \"hello\"" },

        // 伺服器以自己的時區解讀日期：超集合的一側放寬兩天
        { "after:2026-03-10 hello", "SINCE 08-Mar-2026 TEXT \"hello\"" },
        { "before:2026-03-10 hello", "BEFORE 12-Mar-2026 TEXT \"hello\"" },
        { "after:today hello", "SINCE 04-Dec-2026 TEXT \"hello\"" },
        { "newer_than:3d hello", "SINCE 01-Dec-2026 TEXT \"hello\"" },
        { "older_than:1y hello", "BEFORE 08-Dec-2025 TEXT \"hello\"" },
        { "larger:10k hello", "LARGER 10240 TEXT \"hello\"" },
        { "smaller:2m hello", "SMALLER 2097152 TEXT \"hello\"" },
        { "account:a@example.com hello", "TEXT \"hello\"" },
        { "account:\"Work mail\" hello", "TEXT \"hello\"" },
        { "-subject:hello world", "NOT SUBJECT \"hello\" TEXT \"world\"" },
        { "-from:alice@example.com -cc:bob world", "NOT FROM \"alice@example.com\" NOT CC \"bob\" TEXT \"world\"" },

        // 伺服器比對的範圍比本機大的文字與內文：否定時不送出，只會多找
        { "-hello world", "TEXT \"world\"" },
        { "-body:hello world", "TEXT \"world\"" },
        { "hello OR world", "OR TEXT \"hello\" TEXT \"world\"" },
        { "(hello world) OR report", "OR (TEXT \"hello\" TEXT \"world\") TEXT \"report\"" },
        { "subject:(alpha OR beta)", "OR SUBJECT \"alpha\" SUBJECT \"beta\"" },

        // 否定之下的子集合：日期往另一側放寬，否定之後仍是超集合
        { "hello -after:2026-03-10", "TEXT \"hello\" NOT SINCE 12-Mar-2026" },
        { "hello -before:2026-03-10", "TEXT \"hello\" NOT BEFORE 08-Mar-2026" },
    };

    public static TheoryData<string, string> GmailTerms => new()
    {
        { "hello", "hello" },
        { "\"two words\"", "\"two words\"" },
        { "報價單", "報價單" },
        { "e-mail", "\"e-mail\"" },
        { "\"say \\\"hi\\\"\"", "\"say  hi \"" },
        { "from:alice@example.com", "from:alice@example.com" },
        { "to:bob@example.org", "to:bob@example.org" },
        { "cc:carol", "cc:carol" },
        { "subject:\"quarterly report\"", "subject:\"quarterly report\"" },
        { "body:invoice", "invoice" },
        { "filename:q3.pdf", "filename:q3.pdf" },
        { "in:inbox hello", "in:inbox hello" },
        { "in:sent hello", "in:sent hello" },
        { "in:drafts hello", "in:drafts hello" },
        { "in:starred hello", "is:starred hello" },
        { "in:Projects hello", "label:\"Projects\" hello" },
        { "label:\"專案 2026\" hello", "label:\"專案 2026\" hello" },
        { "in:all hello", "hello" },
        { "is:unread hello", "is:unread hello" },
        { "is:read hello", "is:read hello" },
        { "is:starred hello", "is:starred hello" },
        { "is:unstarred hello", "-is:starred hello" },
        { "is:draft hello", "in:drafts hello" },
        { "has:attachment hello", "has:attachment hello" },
        { "larger:10k hello", "larger:10240 hello" },
        { "smaller:1m hello", "smaller:1048576 hello" },
        { "-hello world", "world" },
        { "-body:hello world", "world" },
        { "-subject:hello -filename:a.pdf world", "-subject:hello -filename:a.pdf world" },
        { "hello OR world", "(hello OR world)" },
        { "(hello world) OR report", "((hello world) OR report)" },
        { "-(subject:hello OR from:alice) report", "-(subject:hello OR from:alice) report" },
        { "-is:unstarred hello", "is:starred hello" },
        { "(is:unstarred OR hello) world", "((-is:starred) OR hello) world" },
        { "\"OR\"", "\"OR\"" },
    };

    [Theory]
    [MemberData(nameof(ImapTerms))]
    public void Each_term_is_written_as_the_imap_search_key(string query, string expected)
    {
        RemoteSearchPlan plan = Plan(query, ImapAccount, [AllMail]);

        Assert.Equal(RemoteSearchPlanOutcome.Search, plan.Outcome);
        Assert.Equal(ImapEverywhere.Split('|'), plan.Folders.Select(f => f.Folder.Path));
        Assert.All(plan.Folders, folder => Assert.Equal(expected, ImapText(folder.Query)));
        Assert.All(plan.Folders, folder => Assert.Null(folder.GmailRaw));
    }

    [Theory]
    [MemberData(nameof(GmailTerms))]
    public void Each_term_is_written_as_the_gmail_raw_search(string query, string expected)
    {
        RemoteSearchPlan plan = Plan(query, GmailAccount, [GmailAllView]);

        Assert.Equal(RemoteSearchPlanOutcome.Search, plan.Outcome);
        RemoteFolderQuery folder = Assert.Single(plan.Folders);
        Assert.Equal("[Gmail]/All Mail", folder.Folder.Path);
        Assert.Equal(expected, folder.GmailRaw);
        Assert.Equal("X-GM-RAW \"" + expected + "\"", ImapText(folder.Query));
    }

    [Fact]
    public void Gmail_times_are_unix_seconds_at_local_midnight_on_the_side_that_keeps_the_superset()
    {
        long day = Seconds(new DateOnly(2026, 3, 10));

        Assert.Equal([$"[Gmail]/All Mail: after:{day - 1} hello"], Describe(Plan("after:2026-03-10 hello", GmailAccount, [GmailAllView])));
        Assert.Equal([$"[Gmail]/All Mail: before:{day} hello"], Describe(Plan("before:2026-03-10 hello", GmailAccount, [GmailAllView])));
        Assert.Equal([$"[Gmail]/All Mail: hello -after:{day}"], Describe(Plan("hello -after:2026-03-10", GmailAccount, [GmailAllView])));
        Assert.Equal([$"[Gmail]/All Mail: hello -before:{day - 1}"], Describe(Plan("hello -before:2026-03-10", GmailAccount, [GmailAllView])));
        Assert.Equal(
            [$"[Gmail]/All Mail: after:{Seconds(new DateOnly(2026, 11, 29)) - 1} hello"],
            Describe(Plan("newer_than:1w hello", GmailAccount, [GmailAllView])));
    }

    [Theory]
    [InlineData("in:inbox")]
    [InlineData("is:unread")]
    [InlineData("after:2026-01-01 before:2026-02-01")]
    [InlineData("larger:1m")]
    [InlineData("is:starred in:Work older_than:2y")]
    [InlineData("has:attachment")]
    [InlineData("filename:report.pdf")]
    [InlineData("filename:report.pdf OR is:unread")]
    [InlineData("-hello")]
    [InlineData("-hello -from:alice@example.com")]
    [InlineData("hello OR has:attachment")]
    [InlineData("-(has:attachment hello)")]
    public void A_query_with_only_local_conditions_is_not_sent_to_an_imap_server(string query) =>
        Assert.Equal(RemoteSearchPlanOutcome.LocalConditionsOnly, Plan(query, ImapAccount, [AllMail]).Outcome);

    [Theory]
    [InlineData("in:inbox")]
    [InlineData("is:unread has:attachment")]
    [InlineData("after:2026-01-01 larger:1m")]
    [InlineData("-subject:report")]
    public void A_query_with_only_local_conditions_is_not_sent_to_gmail(string query) =>
        Assert.Equal(RemoteSearchPlanOutcome.LocalConditionsOnly, Plan(query, GmailAccount, [GmailAllView]).Outcome);

    [Theory]
    [InlineData("-(has:attachment) hello", "TEXT \"hello\"")]
    [InlineData("(has:attachment hello) OR world", "OR TEXT \"hello\" TEXT \"world\"")]
    [InlineData("world -(has:attachment hello)", "TEXT \"world\"")]
    [InlineData("world -(filename:a.pdf OR hello)", "TEXT \"world\"")]
    [InlineData("world -(filename:a.pdf OR subject:hello)", "TEXT \"world\" NOT SUBJECT \"hello\"")]
    [InlineData("world -(has:attachment OR subject:hello)", "TEXT \"world\" NOT SUBJECT \"hello\"")]
    [InlineData("world -(is:unread OR subject:hello)", "TEXT \"world\" NOT OR UNSEEN SUBJECT \"hello\"")]
    [InlineData("(in:Work OR hello) world", "TEXT \"world\"")]
    [InlineData("world -in:Work", "TEXT \"world\"")]
    [InlineData("(account:a@example.com OR hello) world", "TEXT \"world\"")]
    [InlineData("(account:other@example.net OR hello) world", "TEXT \"hello\" TEXT \"world\"")]
    [InlineData("world -account:other@example.net", "TEXT \"world\"")]
    [InlineData("hello !!", "TEXT \"hello\"")]
    [InlineData("hello OR !!", "TEXT \"hello\"")]
    [InlineData("hello -!!", "TEXT \"hello\"")]
    public void Unsupported_and_constant_subtrees_are_replaced_so_the_remote_query_only_finds_more(string query, string expected)
    {
        RemoteSearchPlan plan = Plan(query, ImapAccount, [AllMail]);

        Assert.Equal(RemoteSearchPlanOutcome.Search, plan.Outcome);
        Assert.All(plan.Folders, folder => Assert.Equal(expected, ImapText(folder.Query)));
    }

    [Theory]
    [InlineData("account:other@example.net hello")]
    [InlineData("in:Projects hello")]
    [InlineData("!!")]
    [InlineData("hello account:g@example.com")]
    public void A_query_that_cannot_match_any_mail_of_the_account_does_not_apply_to_it(string query) =>
        Assert.Equal(RemoteSearchPlanOutcome.NotApplicable, Plan(query, ImapAccount, [AllMail]).Outcome);

    [Fact]
    public void An_account_outside_the_scope_of_the_view_does_not_apply()
    {
        Assert.Equal(RemoteSearchPlanOutcome.NotApplicable, Plan("hello", ImapAccount, [GmailInbox]).Outcome);
        Assert.Equal(RemoteSearchPlanOutcome.NotApplicable, Plan("hello", GmailAccount, [Inbox, Work]).Outcome);
    }

    [Fact]
    public void Text_is_sent_as_the_original_or_the_normalized_value_when_they_differ()
    {
        var normalizer = new TestNormalizer { Enabled = true };

        Assert.Equal(
            ["INBOX: OR TEXT \"软件\" TEXT \"軟體\""],
            Describe(Plan("软件", ImapAccount, [Inbox], normalizer: normalizer)));
        Assert.Equal(
            ["INBOX: OR SUBJECT \"设计报告\" SUBJECT \"設計報告\" OR FROM \"张\" FROM \"張\""],
            Describe(Plan("subject:设计报告 from:张", ImapAccount, [Inbox], normalizer: normalizer)));
        Assert.Equal(
            ["[Gmail]/All Mail: (软件 OR 軟體) (filename:报告.pdf OR filename:報告.pdf)"],
            Describe(Plan("软件 filename:报告.pdf", GmailAccount, [GmailAllView], normalizer: normalizer)));

        // 輸入的已是台灣用語、正規化與原文相同，或在否定之下（子集合的一側）：只送原文
        Assert.Equal(["INBOX: TEXT \"軟體\""], Describe(Plan("軟體", ImapAccount, [Inbox], normalizer: normalizer)));
        Assert.Equal(["INBOX: NOT SUBJECT \"软件\" TEXT \"hello\""], Describe(Plan("-subject:软件 hello", ImapAccount, [Inbox], normalizer: normalizer)));

        // 完整位址不正規化，與本機的相等比較相同
        Assert.Equal(["INBOX: FROM \"张@example.com\""], Describe(Plan("from:张@example.com", ImapAccount, [Inbox], normalizer: normalizer)));

        // 功能關閉時只送原文
        Assert.Equal(["INBOX: TEXT \"软件\""], Describe(Plan("软件", ImapAccount, [Inbox], normalizer: new TestNormalizer())));
    }

    [Fact]
    public void Imap_searches_the_folders_of_the_scope_and_leaves_out_trash_and_spam_unless_asked()
    {
        Assert.Equal(["INBOX"], Paths(Plan("hello", ImapAccount, [Inbox])));
        Assert.Equal(["Work"], Paths(Plan("hello", ImapAccount, [Work])));
        Assert.Equal(["INBOX", "Sent", "Drafts", "Archive", "Work"], Paths(Plan("hello", ImapAccount, [Starred])));
        Assert.Equal(["INBOX", "Sent", "Drafts", "Archive", "Work"], Paths(Plan("hello", ImapAccount, [AllMail])));
        Assert.Equal(["INBOX", "Sent", "Drafts", "Archive", "Work", "Junk", "Trash"], Paths(Plan("hello", ImapAccount, [AllMail], includeTrashAndSpam: true)));
        Assert.Equal(["INBOX", "Junk", "Trash"], Paths(Plan("hello", ImapAccount, [Inbox], includeTrashAndSpam: true)));
        Assert.Equal(["Trash"], Paths(Plan("hello", ImapAccount, [Trash])));

        // 不在否定之下指向垃圾桶的 in:：在 OR 之中時也加入垃圾桶與垃圾郵件
        Assert.Equal(["INBOX", "Junk", "Trash"], Paths(Plan("(in:trash OR in:inbox) hello", ImapAccount, [Inbox])));
        Assert.Equal(["INBOX"], Paths(Plan("-in:trash hello", ImapAccount, [Inbox])));
    }

    [Fact]
    public void A_top_level_location_decides_which_imap_folders_are_searched()
    {
        Assert.Equal(["Work: TEXT \"hello\""], Describe(Plan("in:Work hello", ImapAccount, [Inbox])));
        Assert.Equal(["Trash: TEXT \"hello\""], Describe(Plan("hello in:trash", ImapAccount, [AllMail])));
        Assert.Equal(["Sent: TEXT \"hello\""], Describe(Plan("in:sent in:Work hello", ImapAccount, [AllMail])));

        // 只對到檢視（星號）時不限定資料夾；在 OR 或否定之下時由範圍決定
        Assert.Equal(["INBOX", "Sent", "Drafts", "Archive", "Work"], Paths(Plan("in:starred hello", ImapAccount, [AllMail])));
        Assert.Equal(["INBOX"], Paths(Plan("(in:Work OR in:sent) hello", ImapAccount, [Inbox])));
    }

    [Fact]
    public void Gmail_searches_all_mail_with_the_scope_as_an_operator_and_trash_and_spam_on_their_own()
    {
        Assert.Equal(["[Gmail]/All Mail: in:inbox hello"], Describe(Plan("hello", GmailAccount, [GmailInbox])));
        Assert.Equal(["[Gmail]/All Mail: label:\"Projects\" hello"], Describe(Plan("hello", GmailAccount, [Projects])));
        Assert.Equal(["[Gmail]/All Mail: is:starred hello"], Describe(Plan("hello", GmailAccount, [GmailStarred])));
        Assert.Equal(["[Gmail]/All Mail: in:sent hello"], Describe(Plan("hello", GmailAccount, [GmailSent])));
        Assert.Equal(["[Gmail]/All Mail: hello"], Describe(Plan("hello", GmailAccount, [GmailAllView])));
        Assert.Equal(["[Gmail]/All Mail: hello"], Describe(Plan("hello", GmailAccount, [GmailAll])));
        Assert.Equal(
            ["[Gmail]/All Mail: in:inbox hello", "[Gmail]/Spam: hello", "[Gmail]/Trash: hello"],
            Describe(Plan("hello", GmailAccount, [GmailInbox], includeTrashAndSpam: true)));
        Assert.Equal(["[Gmail]/Trash: hello"], Describe(Plan("hello", GmailAccount, [GmailTrash])));

        // in:trash 只可能符合垃圾桶中的郵件；標籤只可能符合所有郵件中的郵件
        Assert.Equal(["[Gmail]/Trash: hello"], Describe(Plan("in:trash hello", GmailAccount, [GmailAllView])));
        Assert.Equal(
            ["[Gmail]/All Mail: (in:inbox OR label:\"Projects\") hello"],
            Describe(Plan("(in:inbox OR in:Projects) hello", GmailAccount, [GmailAllView], includeTrashAndSpam: true)));
        Assert.Equal(
            ["[Gmail]/All Mail: in:inbox -label:\"Projects\" hello", "[Gmail]/Spam: hello", "[Gmail]/Trash: hello"],
            Describe(Plan("-in:Projects hello", GmailAccount, [GmailInbox], includeTrashAndSpam: true)));
    }

    [Fact]
    public void A_unified_inbox_scope_covers_the_inbox_of_each_account()
    {
        SearchLocation[] scope = [Inbox, GmailInbox];

        Assert.Equal(["INBOX: TEXT \"hello\""], Describe(Plan("hello", ImapAccount, scope)));
        Assert.Equal(["[Gmail]/All Mail: in:inbox hello"], Describe(Plan("hello", GmailAccount, scope)));
    }

    private static string[] Paths(RemoteSearchPlan plan) => [.. plan.Folders.Select(folder => folder.Folder.Path)];
}
