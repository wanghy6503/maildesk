using MailDesk.Core.Conversion;
using MailDesk.Core.Mailbox;
using MailDesk.Infrastructure.Tests.Conversion;

namespace MailDesk.Infrastructure.Tests.Storage.Search;

/// <summary>
/// 簡繁通用的查詢：變體由產品的寫入路徑寫入、查詢經由產品的本機搜尋。簡體原文以台灣詞彙找到、繁體原文以簡體輸入找到、
/// 一到二字與簡繁混合的輸入都找得到；保護詞不被正規化；欄位詞項比對兩種索引的同一個欄位。
/// </summary>
public sealed class SearchNormalizationQueryTests : IAsyncLifetime
{
    private readonly SearchVariantFixture _fixture = new();
    private AccountId _account;
    private FolderId _inbox;

    public async ValueTask InitializeAsync()
    {
        _fixture.Display.SetGlobalMode(ChineseConversionMode.TaiwanCharacters);
        (_account, _inbox) = await _fixture.AccountAsync();
        await _fixture.DeliverAsync(_account, _inbox, "软件更新通知", "请下载新的软件版本", "软件说明.pdf");
        await _fixture.DeliverAsync(_account, _inbox, "軟體更新通知", "請下載新的軟體版本");
        await _fixture.DeliverAsync(_account, _inbox, "Release notes", "新的软件版本");
        await _fixture.DeliverAsync(_account, _inbox, "张三的报告");
        await _fixture.DeliverAsync(_account, _inbox, "Quarterly report", "Nothing in Chinese");
    }

    public ValueTask DisposeAsync()
    {
        _fixture.Dispose();
        return ValueTask.CompletedTask;
    }

    [Theory]
    [InlineData("軟體", new[] { "Release notes", "软件更新通知", "軟體更新通知" })]
    [InlineData("软件", new[] { "Release notes", "软件更新通知", "軟體更新通知" })]
    [InlineData("软體", new[] { "Release notes", "软件更新通知", "軟體更新通知" })]
    [InlineData("張", new[] { "张三的报告" })]
    [InlineData("张", new[] { "张三的报告" })]
    [InlineData("報告", new[] { "张三的报告" })]
    [InlineData("报", new[] { "张三的报告" })]
    [InlineData("下載", new[] { "软件更新通知", "軟體更新通知" })]
    [InlineData("report", new[] { "Quarterly report" })]
    public async Task Simplified_and_taiwan_text_find_each_other_for_any_length_and_mixed_input(string query, string[] expected)
    {
        Assert.Equal(expected.Order(StringComparer.Ordinal), await _fixture.SubjectsAsync(query));
    }

    [Theory]
    [InlineData("subject:軟體", new[] { "软件更新通知", "軟體更新通知" })]
    [InlineData("subject:软件", new[] { "软件更新通知", "軟體更新通知" })]
    [InlineData("body:軟體", new[] { "Release notes", "软件更新通知", "軟體更新通知" })]
    [InlineData("filename:軟體", new[] { "软件更新通知" })]
    [InlineData("filename:說明", new[] { "软件更新通知" })]
    [InlineData("-subject:軟體 軟體", new[] { "Release notes" })]
    public async Task Field_terms_compare_the_same_field_of_both_indexes(string query, string[] expected)
    {
        Assert.Equal(expected.Order(StringComparer.Ordinal), await _fixture.SubjectsAsync(query));
    }

    [Fact]
    public async Task Protected_terms_are_not_normalized_in_the_messages_or_in_the_query()
    {
        _fixture.Display.SetProtectedTerms(["张三"]);
        await _fixture.Backfill.UpdateAsync(TestContext.Current.CancellationToken);

        Assert.Null(_fixture.Normalizer.Normalize("张三"));
        Assert.Equal("张三的報告", _fixture.Normalizer.Normalize("张三的报告"));
        Assert.Empty(await _fixture.SubjectsAsync("張三"));
        Assert.Equal(["张三的报告"], await _fixture.SubjectsAsync("张三"));
        Assert.Equal(["张三的报告"], await _fixture.SubjectsAsync("张三的報告"));
    }

    [Fact]
    public async Task With_the_feature_off_only_the_original_text_is_compared_even_before_the_variants_are_cleared()
    {
        _fixture.Display.SetGlobalMode(ChineseConversionMode.Off);

        // 變體還在（背景的清除還沒有執行），查詢也不使用它們
        Assert.NotEmpty(_fixture.VariantRows());
        Assert.Equal(["软件更新通知"], await _fixture.SubjectsAsync("subject:软件"));
        Assert.Equal(["軟體更新通知"], await _fixture.SubjectsAsync("subject:軟體"));
        Assert.Empty(await _fixture.SubjectsAsync("張"));

        await _fixture.Backfill.UpdateAsync(TestContext.Current.CancellationToken);

        Assert.Empty(_fixture.VariantRows());
        Assert.Equal(["軟體更新通知"], await _fixture.SubjectsAsync("subject:軟體"));
    }

    [Fact]
    public async Task The_real_engine_normalizes_the_variants_and_the_query_the_same_way()
    {
        using var installation = OpenCcInstallation.Create();
        using var converter = installation.CreateConverter();
        using var fixture = new SearchVariantFixture(converter);
        fixture.Display.SetGlobalMode(ChineseConversionMode.TaiwanCharacters);
        await converter.EnsureLoadedAsync(TestContext.Current.CancellationToken);
        (AccountId account, FolderId inbox) = await fixture.AccountAsync();
        await fixture.DeliverAsync(account, inbox, "鼠标与网络的信息", "请重新安装软件");
        await fixture.DeliverAsync(account, inbox, "滑鼠與網路的資訊", "請重新安裝軟體");

        Assert.Equal(["滑鼠與網路的資訊", "鼠标与网络的信息"], await fixture.SubjectsAsync("滑鼠"));
        Assert.Equal(["滑鼠與網路的資訊", "鼠标与网络的信息"], await fixture.SubjectsAsync("鼠标"));
        Assert.Equal(["滑鼠與網路的資訊", "鼠标与网络的信息"], await fixture.SubjectsAsync("body:軟體"));
        Assert.Equal(["滑鼠與網路的資訊", "鼠标与网络的信息"], await fixture.SubjectsAsync("body:軟件"));
        Assert.Equal(["滑鼠與網路的資訊", "鼠标与网络的信息"], await fixture.SubjectsAsync("网"));
        Assert.Equal(["滑鼠與網路的資訊", "鼠标与网络的信息"], await fixture.SubjectsAsync("資訊"));
    }
}
