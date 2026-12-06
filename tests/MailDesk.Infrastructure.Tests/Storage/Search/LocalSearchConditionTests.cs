using Dapper;
using MailDesk.Core.Mailbox;
using MailDesk.Core.Search;
using MailDesk.Infrastructure.Storage.Mail;

namespace MailDesk.Infrastructure.Tests.Storage.Search;

/// <summary>結構化條件：狀態、時間（本機時區的界線）、大小、帳號與位置（含虛擬檢視、標籤、本機草稿與未結束的操作）。</summary>
public sealed class LocalSearchConditionTests : IDisposable
{
    private readonly LocalSearchFixture _fixture = new();

    public void Dispose() => _fixture.Dispose();

    [Fact]
    public async Task State_conditions_use_the_flags_of_each_message()
    {
        (AccountId account, FolderId inbox) = await _fixture.AccountAsync();
        StoredMessage read = await _fixture.DeliverAsync(account, inbox, new SearchMessage("已讀") { Minute = 1 });
        StoredMessage unread = await _fixture.DeliverAsync(account, inbox, new SearchMessage("未讀") { Minute = 2, Flags = PlacementFlagSet.None });
        StoredMessage starred = await _fixture.DeliverAsync(account, inbox, new SearchMessage("星號") { Minute = 3, Flags = PlacementFlagSet.Seen | PlacementFlagSet.Flagged });
        StoredMessage attached = await _fixture.DeliverAsync(account, inbox, new SearchMessage("附件") { Minute = 4, Attachments = ["a.pdf"] });
        await _fixture.CollectionAsync(account, "Drafts", CollectionRole.Drafts);

        // 本機草稿郵件的收信時間是保存的時間，比其他郵件都新
        _fixture.MailTime.Now = LocalSearchFixture.Start.AddMinutes(10);
        await _fixture.DraftAsync(account, "本機草稿", "<draft@example.com>");
        long draftThread = Single("本機草稿");

        Assert.Equal([unread.Thread.Value], await _fixture.ThreadsAsync("is:unread"));
        Assert.Equal([draftThread, attached.Thread.Value, starred.Thread.Value, read.Thread.Value], await _fixture.ThreadsAsync("is:read"));
        Assert.Equal([starred.Thread.Value], await _fixture.ThreadsAsync("is:starred"));
        Assert.Equal([draftThread, attached.Thread.Value, unread.Thread.Value, read.Thread.Value], await _fixture.ThreadsAsync("is:unstarred"));
        Assert.Equal([draftThread], await _fixture.ThreadsAsync("is:draft"));
        Assert.Equal([attached.Thread.Value], await _fixture.ThreadsAsync("has:attachment"));
        Assert.Equal([starred.Thread.Value, read.Thread.Value], await _fixture.ThreadsAsync("-is:draft -has:attachment is:read"));
    }

    [Fact]
    public async Task Time_conditions_compare_the_received_time_with_local_midnight()
    {
        // 基準時刻是 UTC 2026-12-01 00:00，本機時區 UTC+8，所以今天是本機的 12 月 1 日
        (AccountId account, FolderId inbox) = await _fixture.AccountAsync();
        long beforeMidnight = (await _fixture.DeliverAsync(account, inbox, new SearchMessage("a") { Minute = -481 })).Thread.Value; // 本機 11/30 23:59
        long atMidnight = (await _fixture.DeliverAsync(account, inbox, new SearchMessage("b") { Minute = -480 })).Thread.Value; // 本機 12/01 00:00
        long older = (await _fixture.DeliverAsync(account, inbox, new SearchMessage("c") { Minute = -3360 })).Thread.Value; // 本機 11/29 00:00

        Assert.Equal([atMidnight], await _fixture.ThreadsAsync("after:2026-12-01"));
        Assert.Equal([atMidnight], await _fixture.ThreadsAsync("since:2026/12/1"));
        Assert.Equal([beforeMidnight, older], await _fixture.ThreadsAsync("before:2026-12-01"));
        Assert.Equal([atMidnight], await _fixture.ThreadsAsync("after:today"));
        Assert.Equal([beforeMidnight, older], await _fixture.ThreadsAsync("before:today"));
        Assert.Equal([older], await _fixture.ThreadsAsync("before:yesterday"));
        Assert.Equal([atMidnight, beforeMidnight], await _fixture.ThreadsAsync("after:yesterday"));
        Assert.Equal([atMidnight, beforeMidnight, older], await _fixture.ThreadsAsync("newer_than:2d"));
        Assert.Equal([atMidnight, beforeMidnight], await _fixture.ThreadsAsync("newer_than:1d"));
        Assert.Equal([older], await _fixture.ThreadsAsync("older_than:1d"));
        Assert.Equal([atMidnight, beforeMidnight, older], await _fixture.ThreadsAsync("newer_than:1w"));
        Assert.Empty(await _fixture.ThreadsAsync("older_than:1m"));
        Assert.Equal([beforeMidnight], await _fixture.ThreadsAsync("after:2026-11-30 before:2026-12-01"));
    }

    [Fact]
    public async Task Size_conditions_compare_the_message_size_and_unknown_sizes_match_neither()
    {
        (AccountId account, FolderId inbox) = await _fixture.AccountAsync();
        long big = (await _fixture.DeliverAsync(account, inbox, new SearchMessage("big") { Minute = 1, Size = 2048 })).Thread.Value;
        long small = (await _fixture.DeliverAsync(account, inbox, new SearchMessage("small") { Minute = 2, Size = 100 })).Thread.Value;
        long unknown = (await _fixture.DeliverAsync(account, inbox, new SearchMessage("unknown") { Minute = 3 })).Thread.Value;

        Assert.Equal([big], await _fixture.ThreadsAsync("larger:1k"));
        Assert.Equal([small], await _fixture.ThreadsAsync("smaller:1k"));
        Assert.Equal([small, big], await _fixture.ThreadsAsync("larger:99"));
        Assert.Empty(await _fixture.ThreadsAsync("larger:2048"));
        Assert.Equal([unknown, small], await _fixture.ThreadsAsync("-larger:1k"));
        Assert.Equal([unknown, small, big], await _fixture.ThreadsAsync("-larger:1m"));
    }

    [Fact]
    public async Task The_account_condition_matches_the_address_or_the_name_ignoring_case()
    {
        (AccountId first, FolderId firstInbox) = await _fixture.AccountAsync("me@example.com", "Work");
        (AccountId second, FolderId secondInbox) = await _fixture.AccountAsync("other@example.org", "Café Home");
        long a = (await _fixture.DeliverAsync(first, firstInbox, new SearchMessage("報價") { Minute = 1 })).Thread.Value;
        long b = (await _fixture.DeliverAsync(second, secondInbox, new SearchMessage("報價") { Minute = 2 })).Thread.Value;

        Assert.Equal([b, a], await _fixture.ThreadsAsync("報價"));
        Assert.Equal([b], await _fixture.ThreadsAsync("報價 account:OTHER@example.org"));
        Assert.Equal([b], await _fixture.ThreadsAsync("account:\"café home\""));
        Assert.Equal([a], await _fixture.ThreadsAsync("account:work"));
        Assert.Equal([a], await _fixture.ThreadsAsync("-account:other@example.org"));
        Assert.Empty(await _fixture.ThreadsAsync("account:nobody@example.net"));
        Assert.Equal([b, a], await _fixture.ThreadsAsync("-account:nobody@example.net"));
    }

    [Fact]
    public async Task Locations_match_folders_role_names_paths_display_names_and_virtual_views()
    {
        (AccountId account, FolderId inbox) = await _fixture.AccountAsync();
        FolderId archive = await _fixture.CollectionAsync(account, "Archive", CollectionRole.Archive);
        FolderId project = await _fixture.CollectionAsync(account, "Projects/Alpha");
        StoredMessage inInbox = await _fixture.DeliverAsync(account, inbox, new SearchMessage("收件") { Minute = 1 });
        StoredMessage inArchive = await _fixture.DeliverAsync(account, archive, new SearchMessage("封存") { Minute = 2, Flags = PlacementFlagSet.Seen | PlacementFlagSet.Flagged });
        StoredMessage inProject = await _fixture.DeliverAsync(account, project, new SearchMessage("專案") { Minute = 3 });
        await _fixture.CopyAsync(inInbox.Id, project);

        Assert.Equal([inInbox.Thread.Value], await _fixture.ThreadsAsync("in:inbox"));
        Assert.Equal([inArchive.Thread.Value], await _fixture.ThreadsAsync("label:ARCHIVE"));
        Assert.Equal([inProject.Thread.Value, inInbox.Thread.Value], await _fixture.ThreadsAsync("in:Projects/Alpha"));
        Assert.Equal([inProject.Thread.Value, inInbox.Thread.Value], await _fixture.ThreadsAsync("in:alpha"));
        Assert.Equal([inArchive.Thread.Value], await _fixture.ThreadsAsync("in:starred"));
        Assert.Equal([inProject.Thread.Value, inArchive.Thread.Value, inInbox.Thread.Value], await _fixture.ThreadsAsync("in:all"));
        Assert.Equal([inProject.Thread.Value], await _fixture.ThreadsAsync("in:alpha -in:inbox"));
        Assert.Equal([inArchive.Thread.Value, inInbox.Thread.Value], await _fixture.ThreadsAsync("in:inbox OR in:archive"));
    }

    [Fact]
    public async Task Interface_language_role_names_are_accepted_by_the_culture_of_the_search()
    {
        (AccountId account, FolderId inbox) = await _fixture.AccountAsync();
        long thread = (await _fixture.DeliverAsync(account, inbox, new SearchMessage("收件") { Minute = 1 })).Thread.Value;
        System.Globalization.CultureInfo original = System.Globalization.CultureInfo.CurrentUICulture;
        try
        {
            System.Globalization.CultureInfo.CurrentUICulture = new System.Globalization.CultureInfo("zh-TW");
            Assert.Equal([thread], await _fixture.ThreadsAsync("in:收件匣"));
            Assert.Equal([thread], await _fixture.ThreadsAsync("in:所有郵件"));

            System.Globalization.CultureInfo.CurrentUICulture = new System.Globalization.CultureInfo("en-US");
            Assert.Equal([thread], await _fixture.ThreadsAsync("in:\"All Mail\""));
            SearchOutcome outcome = await _fixture.SearchAsync("in:收件匣");
            Assert.Equal(SearchResultState.Invalid, outcome.Status.State);
            Assert.Equal(SearchErrorReason.UnknownLocation, Assert.Single(outcome.Status.Parse!.Errors).Reason);
        }
        finally
        {
            System.Globalization.CultureInfo.CurrentUICulture = original;
        }
    }

    [Fact]
    public async Task Labels_count_only_for_messages_with_a_copy_in_all_mail_and_two_accounts_with_the_same_folder_are_a_union()
    {
        (AccountId gmail, FolderId gmailInbox) = await _fixture.AccountAsync("g@example.com", "Gmail", usesLabels: true);
        FolderId all = await _fixture.CollectionAsync(gmail, "[Gmail]/All Mail", CollectionRole.All);
        FolderId work = await _fixture.CollectionAsync(gmail, "Work", kind: CollectionKind.Label);
        (AccountId imap, _) = await _fixture.AccountAsync("i@example.com", "Imap");
        FolderId imapWork = await _fixture.CollectionAsync(imap, "Work");
        long labelled = (await _fixture.DeliverAsync(gmail, all, new SearchMessage("標籤") { Minute = 1 }, labels: [work, gmailInbox])).Thread.Value;
        long folder = (await _fixture.DeliverAsync(imap, imapWork, new SearchMessage("資料夾") { Minute = 2 })).Thread.Value;

        Assert.Equal([folder, labelled], await _fixture.ThreadsAsync("in:work"));
        Assert.Equal([labelled], await _fixture.ThreadsAsync("in:inbox"));
        Assert.Equal([labelled], await _fixture.ThreadsAsync("in:archive"));
    }

    [Fact]
    public async Task The_drafts_location_includes_the_local_draft_message()
    {
        (AccountId account, FolderId inbox) = await _fixture.AccountAsync();
        await _fixture.CollectionAsync(account, "Drafts", CollectionRole.Drafts);
        await _fixture.DeliverAsync(account, inbox, new SearchMessage("一般") { Minute = 1 });
        await _fixture.DraftAsync(account, "撰寫中", "<draft@example.com>");

        Assert.Equal([Single("撰寫中")], await _fixture.ThreadsAsync("in:drafts"));
        Assert.Equal([Single("撰寫中")], await _fixture.ThreadsAsync("撰寫中"));
    }

    [Fact]
    public async Task A_location_uses_the_effective_copies_while_an_operation_is_unfinished()
    {
        (AccountId account, FolderId inbox) = await _fixture.AccountAsync();
        FolderId archive = await _fixture.CollectionAsync(account, "Archive", CollectionRole.Archive);
        StoredMessage moving = await _fixture.DeliverAsync(account, inbox, new SearchMessage("搬移中") { Minute = 1 });
        StoredMessage staying = await _fixture.DeliverAsync(account, inbox, new SearchMessage("留下") { Minute = 2 });

        await _fixture.MoveAsync(account, moving.Id, inbox, archive);

        Assert.Equal([staying.Thread.Value], await _fixture.ThreadsAsync("in:inbox"));
        Assert.Equal([moving.Thread.Value], await _fixture.ThreadsAsync("in:archive"));
        Assert.Equal([moving.Thread.Value], await _fixture.ThreadsAsync("-in:inbox"));
    }

    private long Single(string subject) =>
        _fixture.Storage.Connection.QuerySingle<long>("SELECT thread_id FROM message WHERE subject = @subject", new { subject });
}
