using MailDesk.Core.Conversion;
using MailDesk.Core.Mailbox;
using MailDesk.Infrastructure.Conversion;
using MailDesk.Infrastructure.Storage.Lists;
using MailDesk.Infrastructure.Storage.Mail;
using MailDesk.Infrastructure.Tests.Conversion;
using Microsoft.Extensions.Logging.Abstractions;

namespace MailDesk.Infrastructure.Tests.Storage.Lists;

/// <summary>
/// 清單的台灣繁體顯示：背景查詢依帳號的有效模式轉換主旨與摘要（套用保護詞），資料庫中的主旨與摘要不變；
/// 影響清單的設定改變時重新查詢；功能關閉時完全不呼叫轉換引擎。
/// </summary>
public sealed class ThreadListDisplayConversionTests : IDisposable
{
    private readonly ListFixture _fixture = new();
    private readonly FakeChineseConverter _converter = new();
    private readonly DisplayConversionService _display;
    private readonly ThreadListSource _source;

    public ThreadListDisplayConversionTests()
    {
        _display = new DisplayConversionService(
            new MemorySettingsStore(),
            _converter,
            NullLogger<DisplayConversionService>.Instance,
            _fixture.Mail.Storage,
            _fixture.Mail.Storage);
        _source = new ThreadListSource(_fixture.Reader, _fixture.Mail.Storage, _fixture.Time, NullLogger<ThreadListSource>.Instance, displayConversion: _display);
    }

    private static CancellationToken Token => TestContext.Current.CancellationToken;

    public void Dispose()
    {
        _display.Dispose();
        _fixture.Dispose();
    }

    [Theory]
    [InlineData(ChineseConversionMode.TaiwanCharacters, "軟件更新", "請下載新的軟件")]
    [InlineData(ChineseConversionMode.TaiwanPhrases, "軟體更新", "請下載新的軟體")]
    public async Task Subjects_and_snippets_are_converted_in_the_background_query_and_the_database_is_unchanged(
        ChineseConversionMode mode, string subject, string snippet)
    {
        (AccountId account, FolderId inbox) = await AccountAsync("me@example.com");
        StoredMessage message = await DeliverAsync(account, inbox, "软件更新", "请下载新的软件", 1);
        _display.SetGlobalMode(mode);

        ThreadSummary item = Assert.Single(await LoadAsync(new MailboxView(MailboxViewKind.Folder, account, inbox)));

        Assert.Equal(subject, item.Subject);
        Assert.Equal(snippet, item.Snippet);
        Assert.Equal("软件更新", _fixture.Mail.Scalar<string>("SELECT subject FROM message WHERE id = @id", new { id = message.Id.Value }));
        Assert.Equal("请下载新的软件", _fixture.Mail.Scalar<string>("SELECT snippet FROM message WHERE id = @id", new { id = message.Id.Value }));
    }

    [Fact]
    public async Task Each_thread_uses_the_effective_mode_of_its_own_account()
    {
        (AccountId work, FolderId workInbox) = await AccountAsync("work@example.com");
        (AccountId home, FolderId homeInbox) = await AccountAsync("home@example.com");
        await DeliverAsync(work, workInbox, "软件更新", null, 1);
        await DeliverAsync(home, homeInbox, "软件说明", null, 2);
        _display.SetGlobalMode(ChineseConversionMode.TaiwanPhrases);
        await _display.SetAccountModeAsync(home, ChineseConversionMode.Off, Token);

        IReadOnlyList<ThreadSummary> items = await LoadAsync(new MailboxView(MailboxViewKind.UnifiedInbox));

        Assert.Equal(["软件说明", "軟體更新"], items.Select(item => item.Subject));
        Assert.Null(items[0].Snippet);
    }

    [Fact]
    public async Task Protected_terms_urls_and_addresses_in_subjects_are_not_converted()
    {
        (AccountId account, FolderId inbox) = await AccountAsync("me@example.com");
        await DeliverAsync(account, inbox, "张三的软件 https://example.com/软件", "请发到 软件@example.com 或 user01@example.com", 1);
        _display.SetGlobalMode(ChineseConversionMode.TaiwanPhrases);
        _display.SetProtectedTerms(["张三"]);

        ThreadSummary item = Assert.Single(await LoadAsync(new MailboxView(MailboxViewKind.UnifiedInbox)));

        Assert.Equal("张三的軟體 https://example.com/软件", item.Subject);
        Assert.Equal("請發到 軟體@example.com 或 user01@example.com", item.Snippet);
    }

    [Fact]
    public async Task Changing_the_mode_requeries_the_loaded_range_and_reports_the_converted_rows_as_updated()
    {
        (AccountId account, FolderId inbox) = await AccountAsync("me@example.com");
        StoredMessage message = await DeliverAsync(account, inbox, "软件更新", null, 1);
        (IThreadListQuery query, List<ThreadListChange> changes, ListMirror mirror) = await OpenAsync(new MailboxView(MailboxViewKind.Folder, account, inbox));
        using (query)
        {
            Assert.Equal("软件更新", Assert.Single(mirror.Items).Subject);

            _display.SetGlobalMode(ChineseConversionMode.TaiwanPhrases);
            _fixture.Settle();

            ThreadListChange change = Assert.Single(changes);
            Assert.Equal(message.Thread, Assert.Single(change.Updated).Id);
            Assert.Equal("軟體更新", Assert.Single(mirror.Items).Subject);

            _display.SetProtectedTerms(["软件"]);
            _fixture.Settle();
            Assert.Equal("软件更新", Assert.Single(mirror.Items).Subject);

            _display.SetProtectedTerms([]);
            _display.SetGlobalMode(ChineseConversionMode.Off);
            _fixture.Settle();
            Assert.Equal("软件更新", Assert.Single(mirror.Items).Subject);
        }
    }

    [Fact]
    public async Task A_message_toggle_does_not_requery_lists()
    {
        (AccountId account, FolderId inbox) = await AccountAsync("me@example.com");
        StoredMessage message = await DeliverAsync(account, inbox, "软件更新", null, 1);
        _display.SetGlobalMode(ChineseConversionMode.TaiwanPhrases);
        (IThreadListQuery query, List<ThreadListChange> changes, _) = await OpenAsync(new MailboxView(MailboxViewKind.Folder, account, inbox));
        using (query)
        {
            int reads = _fixture.Reader.Reads;

            _display.SetShowOriginal(message.Id, true);
            _fixture.Settle();

            Assert.Equal(reads, _fixture.Reader.Reads);
            Assert.Empty(changes);
        }
    }

    [Fact]
    public async Task When_every_mode_is_off_the_engine_is_never_loaded()
    {
        (AccountId account, FolderId inbox) = await AccountAsync("me@example.com");
        await DeliverAsync(account, inbox, "软件更新", "请下载新的软件", 1);
        await _display.SetAccountModeAsync(account, ChineseConversionMode.Off, Token);

        ThreadSummary item = Assert.Single(await LoadAsync(new MailboxView(MailboxViewKind.UnifiedInbox)));

        Assert.Equal("软件更新", item.Subject);
        Assert.Equal("请下载新的软件", item.Snippet);
        Assert.Equal(0, _converter.LoadAttempts);
        Assert.Empty(_converter.Calls);
        Assert.Equal(ChineseConverterState.NotLoaded, _converter.Status.State);
    }

    [Fact]
    public async Task When_the_engine_is_unavailable_the_list_shows_the_original_text()
    {
        _converter.FailWith = ChineseConverterFailure.FileMissing;
        (AccountId account, FolderId inbox) = await AccountAsync("me@example.com");
        await DeliverAsync(account, inbox, "软件更新", null, 1);
        _display.SetGlobalMode(ChineseConversionMode.TaiwanPhrases);

        ThreadSummary item = Assert.Single(await LoadAsync(new MailboxView(MailboxViewKind.UnifiedInbox)));

        Assert.Equal("软件更新", item.Subject);
    }

    private async Task<(AccountId Account, FolderId Inbox)> AccountAsync(string address)
    {
        AccountId account = await _fixture.Mail.AddAccountAsync(address);
        FolderId inbox = await _fixture.Mail.CollectionAsync(account, "INBOX", CollectionRole.Inbox);
        return (account, inbox);
    }

    private async Task<StoredMessage> DeliverAsync(AccountId account, FolderId inbox, string subject, string? snippet, int minute)
    {
        StoredMessage message = await _fixture.DeliverAsync(account, inbox, subject, minute);
        if (snippet is not null)
        {
            await _fixture.Mail.WriteAsync(t => _fixture.Store.SetSnippet(t, message.Id, snippet));
        }

        return message;
    }

    private async Task<IReadOnlyList<ThreadSummary>> LoadAsync(MailboxView view)
    {
        using IThreadListQuery query = _source.Open(view);
        return (await query.LoadMoreAsync(50, Token)).Items;
    }

    private async Task<(IThreadListQuery Query, List<ThreadListChange> Changes, ListMirror Mirror)> OpenAsync(MailboxView view)
    {
        IThreadListQuery query = _source.Open(view);
        var changes = new List<ThreadListChange>();
        var mirror = new ListMirror();
        query.Changed += (_, change) =>
        {
            changes.Add(change);
            mirror.Apply(change);
        };
        mirror.Append(await query.LoadMoreAsync(50, Token));
        return (query, changes, mirror);
    }
}
