using MailDesk.Core.Conversion;
using MailDesk.Core.Mailbox;
using MailDesk.Core.Search;
using MailDesk.Infrastructure.Storage.Content;

namespace MailDesk.Infrastructure.Tests.Storage.Search;

/// <summary>
/// 簡繁通用的變體的寫入：增量的寫入在主要索引列的同一個交易中寫入變體；引擎還沒有載入時交給補上；
/// 版本改變時只重寫變體；功能關閉時清除；與增量的寫入穿插時結果一致；交易失敗時什麼都沒有寫入。
/// </summary>
public sealed class SearchVariantWriteTests : IDisposable
{
    private readonly SearchVariantFixture _fixture = new();

    private static CancellationToken Token => TestContext.Current.CancellationToken;

    public void Dispose() => _fixture.Dispose();

    [Fact]
    public async Task A_new_message_gets_its_variants_and_version_in_the_same_transaction_as_its_index_rows()
    {
        _fixture.Display.SetGlobalMode(ChineseConversionMode.TaiwanCharacters);
        (AccountId account, FolderId inbox) = await _fixture.AccountAsync();

        MessageId simplified = await _fixture.DeliverAsync(account, inbox, "软件更新通知", "请下载新的软件版本", "软件说明.pdf");
        MessageId taiwan = await _fixture.DeliverAsync(account, inbox, "軟體更新通知", "請下載新的軟體版本");
        MessageId english = await _fixture.DeliverAsync(account, inbox, "Quarterly report", "See the attached figures.");

        string version = _fixture.Normalizer.VariantsVersion!;
        Assert.Equal("s2twp.1|engine-1|dictionary-1|0", version);
        Assert.All([simplified, taiwan, english], message => Assert.Equal(version, _fixture.VariantsVersion(message)));

        // 與原文相同的欄位是空的，整列都相同時沒有變體列
        Assert.Equal([simplified.Value], _fixture.VariantRows());
        Assert.Equal("軟體更新通知", _fixture.VariantText(simplified, "subject"));
        Assert.Equal("請下載新的軟體版本", _fixture.VariantText(simplified, "body"));
        Assert.Equal("軟體說明pdf", _fixture.VariantText(simplified, "attachments"));
    }

    [Fact]
    public async Task Only_the_fields_that_change_have_variant_text()
    {
        _fixture.Display.SetGlobalMode(ChineseConversionMode.TaiwanPhrases);
        (AccountId account, FolderId inbox) = await _fixture.AccountAsync();

        MessageId message = await _fixture.DeliverAsync(account, inbox, "Release notes", "新的软件版本", "notes.pdf");

        Assert.Equal(string.Empty, _fixture.VariantText(message, "subject"));
        Assert.Equal("新的軟體版本", _fixture.VariantText(message, "body"));
        Assert.Equal(string.Empty, _fixture.VariantText(message, "attachments"));
    }

    [Fact]
    public async Task When_the_feature_is_off_no_variants_are_written_and_the_engine_is_never_loaded()
    {
        (AccountId account, FolderId inbox) = await _fixture.AccountAsync();

        MessageId message = await _fixture.DeliverAsync(account, inbox, "软件更新通知", "请下载新的软件版本", "软件说明.pdf");
        int processed = await _fixture.Backfill.UpdateAsync(Token);

        Assert.Null(_fixture.VariantsVersion(message));
        Assert.Empty(_fixture.VariantRows());
        Assert.Equal(0, processed);
        Assert.Equal(["软件更新通知"], await _fixture.SubjectsAsync("软件"));
        Assert.Empty(await _fixture.SubjectsAsync("軟體"));
        Assert.Equal(0, _fixture.Fake.LoadAttempts);
        Assert.Empty(_fixture.Fake.Calls);
    }

    [Fact]
    public async Task Turning_the_feature_on_fills_in_the_variants_and_turning_it_off_clears_them()
    {
        (AccountId account, FolderId inbox) = await _fixture.AccountAsync();
        MessageId simplified = await _fixture.DeliverAsync(account, inbox, "软件更新通知", "请下载新的软件版本");
        await _fixture.DeliverAsync(account, inbox, "Quarterly report");

        _fixture.Display.SetGlobalMode(ChineseConversionMode.TaiwanCharacters);
        int written = await _fixture.Backfill.UpdateAsync(Token);

        Assert.Equal(2, written);
        Assert.Equal([simplified.Value], _fixture.VariantRows());
        Assert.All(_fixture.IndexStates(), state => Assert.Equal(_fixture.Normalizer.VariantsVersion, state.Variants));
        Assert.Equal(["软件更新通知"], await _fixture.SubjectsAsync("軟體"));

        _fixture.Display.SetGlobalMode(ChineseConversionMode.Off);
        int cleared = await _fixture.Backfill.UpdateAsync(Token);

        Assert.Equal(2, cleared);
        Assert.Empty(_fixture.VariantRows());
        Assert.All(_fixture.IndexStates(), state => Assert.Null(state.Variants));
        Assert.Empty(await _fixture.SubjectsAsync("軟體"));
        Assert.Equal(["软件更新通知"], await _fixture.SubjectsAsync("软件"));
    }

    [Fact]
    public async Task Messages_written_before_the_engine_finishes_loading_are_left_to_the_backfill_and_no_conversion_runs_in_the_transaction()
    {
        var converter = new ManualLoadConverter();
        using var fixture = new SearchVariantFixture(converter);
        (AccountId account, FolderId inbox) = await fixture.AccountAsync();

        fixture.Display.SetGlobalMode(ChineseConversionMode.TaiwanPhrases);
        MessageId message = await fixture.DeliverAsync(account, inbox, "软件更新通知", "请下载新的软件版本");

        Assert.Equal(1, converter.LoadRequests);
        Assert.Equal(0, converter.ConvertsBeforeLoad);
        Assert.Null(fixture.VariantsVersion(message));
        Assert.Empty(fixture.VariantRows());
        Assert.Equal(0, await fixture.Backfill.UpdateAsync(Token));

        converter.CompleteLoad();
        int written = await fixture.Backfill.UpdateAsync(Token);

        Assert.Equal(1, written);
        Assert.Equal(fixture.Normalizer.VariantsVersion, fixture.VariantsVersion(message));
        Assert.Equal("軟體更新通知", fixture.VariantText(message, "subject"));
        Assert.Equal(0, converter.ConvertsBeforeLoad);
    }

    [Fact]
    public async Task A_dictionary_upgrade_rewrites_only_the_variants_from_the_original_text_and_keeps_the_index_rows()
    {
        _fixture.Display.SetGlobalMode(ChineseConversionMode.TaiwanPhrases);
        (AccountId account, FolderId inbox) = await _fixture.AccountAsync();
        MessageId message = await _fixture.DeliverAsync(account, inbox, "软件更新通知", "请下载新的软件版本", "软件说明.pdf");
        string before = _fixture.Normalizer.VariantsVersion!;

        // 快取回收不重寫索引：主要索引仍有內文，重寫主要索引列就會失去它
        await _fixture.WriteAsync(t => _fixture.Store.EvictContent(t, DateTimeOffset.MaxValue, DateTimeOffset.MaxValue, 10));
        var mainTokens = _fixture.MainTokens();
        IndexState[] states = _fixture.IndexStates();
        _fixture.Fake.ClearCalls();

        _fixture.Fake.DictionaryVersion = "dictionary-2";
        _fixture.Fake.BecomeAvailable();
        int written = await _fixture.Backfill.UpdateAsync(Token);

        string after = _fixture.Normalizer.VariantsVersion!;
        Assert.NotEqual(before, after);
        Assert.Equal(1, written);
        Assert.Equal(after, _fixture.VariantsVersion(message));
        Assert.Equal(mainTokens, _fixture.MainTokens());
        Assert.Equal(states.Select(s => s with { Variants = after }), _fixture.IndexStates());
        Assert.Equal(1, states[0].BodyIndexed);

        // 交給引擎的都是原文，不是轉換過的文字
        Assert.NotEmpty(_fixture.Fake.Calls);
        Assert.All(_fixture.Fake.Calls, call => Assert.True("软件更新通知 软件说明.pdf".Contains(call.Text, StringComparison.Ordinal), call.Text));

        // 內文已被回收：只有主旨與附件檔名的變體；主要索引仍以原文找得到內文
        Assert.Equal("軟體更新通知", _fixture.VariantText(message, "subject"));
        Assert.Equal(string.Empty, _fixture.VariantText(message, "body"));
        Assert.Equal("軟體說明pdf", _fixture.VariantText(message, "attachments"));
        Assert.Equal(["软件更新通知"], await _fixture.SubjectsAsync("body:下载"));
    }

    [Fact]
    public async Task Changing_the_protected_terms_rewrites_the_variants_with_the_new_terms()
    {
        _fixture.Display.SetGlobalMode(ChineseConversionMode.TaiwanPhrases);
        (AccountId account, FolderId inbox) = await _fixture.AccountAsync();
        MessageId message = await _fixture.DeliverAsync(account, inbox, "张三的软件");
        Assert.Equal("張三的軟體", _fixture.VariantText(message, "subject"));

        _fixture.Display.SetProtectedTerms(["张三"]);
        Assert.Equal(1, await _fixture.Backfill.UpdateAsync(Token));

        Assert.EndsWith("|1", _fixture.Normalizer.VariantsVersion, StringComparison.Ordinal);
        Assert.Equal(_fixture.Normalizer.VariantsVersion, _fixture.VariantsVersion(message));
        Assert.Equal("张三的軟體", _fixture.VariantText(message, "subject"));
    }

    [Fact]
    public async Task Rewriting_the_variants_reports_progress_in_batches_merged_with_the_index_backfill()
    {
        (AccountId account, FolderId inbox) = await _fixture.AccountAsync();
        for (int i = 0; i < 120; i++)
        {
            await _fixture.DeliverAsync(account, inbox, $"软件 {i}");
        }

        _fixture.IndexStatus.Report(new SearchIndexProgress(30, 150, IsBackfilling: true));
        var reports = new List<(SearchIndexProgress Combined, SearchIndexProgress Variants)>();
        _fixture.Backfill.Changed += (_, _) => reports.Add((_fixture.Backfill.Current, _fixture.Backfill.VariantProgress));
        _fixture.Display.SetGlobalMode(ChineseConversionMode.TaiwanCharacters);

        Assert.Equal(120, await _fixture.Backfill.UpdateAsync(Token));

        Assert.Equal(
            [new SearchIndexProgress(70, 120, true), new SearchIndexProgress(20, 120, true), default],
            reports.Select(r => r.Variants));
        Assert.Equal(new SearchIndexProgress(100, 150, true), reports[0].Combined);
        Assert.Equal(new SearchIndexProgress(30, 150, true), _fixture.Backfill.Current);

        _fixture.IndexStatus.Report(new SearchIndexProgress(0, 150, IsBackfilling: false));
        Assert.Equal(new SearchIndexProgress(0, 150, false), _fixture.Backfill.Current);
        Assert.Equal(new SearchIndexProgress(0, 150, false), reports[^1].Combined);
        Assert.All(_fixture.IndexStates(), state => Assert.Equal(_fixture.Normalizer.VariantsVersion, state.Variants));
    }

    [Fact]
    public async Task Clearing_the_variants_is_not_reported_as_an_index_update()
    {
        _fixture.Display.SetGlobalMode(ChineseConversionMode.TaiwanCharacters);
        (AccountId account, FolderId inbox) = await _fixture.AccountAsync();
        for (int i = 0; i < 60; i++)
        {
            await _fixture.DeliverAsync(account, inbox, $"软件 {i}");
        }

        var reports = new List<SearchIndexProgress>();
        _fixture.Backfill.Changed += (_, _) => reports.Add(_fixture.Backfill.VariantProgress);
        _fixture.Display.SetGlobalMode(ChineseConversionMode.Off);

        Assert.Equal(60, await _fixture.Backfill.UpdateAsync(Token));

        Assert.Empty(reports);
        Assert.Empty(_fixture.VariantRows());
    }

    [Fact]
    public async Task Incremental_writes_between_the_backfill_batches_give_the_same_variants_as_a_backfill_from_scratch()
    {
        InterleavingWriter? interleaving = null;
        using var fixture = new SearchVariantFixture(writer: storage => interleaving = new InterleavingWriter(storage));
        (AccountId account, FolderId inbox) = await fixture.AccountAsync();
        var messages = new List<MessageId>();
        for (int i = 0; i < 120; i++)
        {
            messages.Add(await fixture.DeliverAsync(account, inbox, $"软件 {i}", i % 3 == 0 ? $"请访问网页 {i}" : null, $"报告{i}.pdf"));
        }

        fixture.Display.SetGlobalMode(ChineseConversionMode.TaiwanPhrases);
        string? version = fixture.Normalizer.VariantsVersion;

        // 批次之間：新的郵件、還沒有補上的郵件重新寫入內文、另一封新的郵件
        interleaving!.BeforeBackground.Enqueue(async () => messages.Add(await fixture.DeliverAsync(account, inbox, "新的软件", "鼠标与网络")));
        interleaving.BeforeBackground.Enqueue(async () =>
        {
            StoredContent body = await fixture.Content.WriteAsync("关于信息的说明"u8.ToArray(), Token);
            await fixture.WriteAsync(t => fixture.Store.WritePartContent(t, messages[9], "1", body.Hash.Value, body.Length));
        });
        interleaving.BeforeBackground.Enqueue(async () => messages.Add(await fixture.DeliverAsync(account, inbox, "张三的报告")));
        await fixture.Backfill.UpdateAsync(Token);

        var interleaved = fixture.VariantTokens();
        IndexState[] states = fixture.IndexStates();
        Assert.All(states, state => Assert.Equal(version, state.Variants));
        Assert.Equal(122, states.Length);

        await fixture.ForgetVariantsAsync();
        await fixture.Backfill.UpdateAsync(Token);

        Assert.Equal(interleaved, fixture.VariantTokens());
        Assert.Equal(states, fixture.IndexStates());
        Assert.Contains(interleaved, token => token.Message == messages[9].Value && token.Column == "body" && token.Term == "u:資");
    }

    [Fact]
    public async Task A_version_change_during_the_backfill_ends_with_every_message_at_the_new_version()
    {
        InterleavingWriter? interleaving = null;
        using var fixture = new SearchVariantFixture(writer: storage => interleaving = new InterleavingWriter(storage));
        (AccountId account, FolderId inbox) = await fixture.AccountAsync();
        for (int i = 0; i < 120; i++)
        {
            await fixture.DeliverAsync(account, inbox, $"张三的软件 {i}");
        }

        fixture.Display.SetGlobalMode(ChineseConversionMode.TaiwanPhrases);
        interleaving!.BeforeBackground.Enqueue(() => Task.CompletedTask);
        interleaving.BeforeBackground.Enqueue(() =>
        {
            fixture.Display.SetProtectedTerms(["张三"]);
            return Task.CompletedTask;
        });
        await fixture.Backfill.UpdateAsync(Token);

        Assert.EndsWith("|1", fixture.Normalizer.VariantsVersion, StringComparison.Ordinal);
        Assert.All(fixture.IndexStates(), state => Assert.Equal(fixture.Normalizer.VariantsVersion, state.Variants));
        Assert.DoesNotContain(fixture.VariantTokens(), token => token.Term == "u:張");
    }

    [Fact]
    public async Task The_index_backfill_writes_the_variants_of_the_messages_it_rewrites()
    {
        _fixture.Display.SetGlobalMode(ChineseConversionMode.TaiwanPhrases);
        (AccountId account, FolderId inbox) = await _fixture.AccountAsync();
        MessageId message = await _fixture.DeliverAsync(account, inbox, "软件更新通知", "请下载新的软件版本");
        var variants = _fixture.VariantTokens();

        // 移轉之後：沒有索引列也沒有索引狀態
        await _fixture.WriteAsync(t =>
        {
            SearchFixture.Execute(t, "INSERT INTO search_unigram (search_unigram) VALUES ('delete-all')");
            SearchFixture.Execute(t, "INSERT INTO search_trigram (search_trigram) VALUES ('delete-all')");
            SearchFixture.Execute(t, "INSERT INTO search_variant_unigram (search_variant_unigram) VALUES ('delete-all')");
            SearchFixture.Execute(t, "INSERT INTO search_variant_trigram (search_variant_trigram) VALUES ('delete-all')");
            SearchFixture.Execute(t, "DELETE FROM search_document");
        });
        await _fixture.Index.BackfillAsync(_fixture.Storage, cancellationToken: Token);

        Assert.Equal(_fixture.Normalizer.VariantsVersion, _fixture.VariantsVersion(message));
        Assert.Equal(variants, _fixture.VariantTokens());
        Assert.Equal(0, await _fixture.Backfill.UpdateAsync(Token));
    }

    [Fact]
    public async Task When_the_transaction_fails_neither_the_variants_nor_the_index_state_are_written()
    {
        _fixture.Display.SetGlobalMode(ChineseConversionMode.TaiwanPhrases);
        (AccountId account, FolderId inbox) = await _fixture.AccountAsync();

        _fixture.Failing.Fail = true;
        await Assert.ThrowsAsync<InvalidOperationException>(() => _fixture.DeliverAsync(account, inbox, "软件更新通知", "请下载新的软件版本"));

        Assert.Empty(_fixture.IndexStates());
        Assert.Empty(_fixture.VariantRows());
        Assert.Empty(_fixture.MainTokens());
    }

    [Fact]
    public async Task When_a_backfill_batch_fails_none_of_its_variants_or_versions_are_written()
    {
        (AccountId account, FolderId inbox) = await _fixture.AccountAsync();
        for (int i = 0; i < 3; i++)
        {
            await _fixture.DeliverAsync(account, inbox, $"软件 {i}");
        }

        _fixture.Display.SetGlobalMode(ChineseConversionMode.TaiwanPhrases);
        _fixture.Failing.Fail = true;
        await Assert.ThrowsAsync<InvalidOperationException>(() => _fixture.Backfill.UpdateAsync(Token));

        Assert.Empty(_fixture.VariantRows());
        Assert.All(_fixture.IndexStates(), state => Assert.Null(state.Variants));

        _fixture.Failing.Fail = false;
        Assert.Equal(3, await _fixture.Backfill.UpdateAsync(Token));
        Assert.Equal(3, _fixture.VariantRows().Length);
    }
}
