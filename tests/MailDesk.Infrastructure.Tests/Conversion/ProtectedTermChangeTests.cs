using MailDesk.Core.Conversion;
using MailDesk.Core.Mailbox;
using MailDesk.Core.Search;
using MailDesk.Infrastructure.Conversion;
using MailDesk.Infrastructure.Tests.Storage.Search;

namespace MailDesk.Infrastructure.Tests.Conversion;

/// <summary>
/// 設定頁新增或刪除一個保護詞（以既有的清單加上或去掉那個詞，整個取代）之後，一次變更通知就讓顯示與搜尋反映新的清單：
/// 清單與閱讀區據以重新取得文字、短文字的轉換立即套用、搜尋的查詢值立即使用，變體由背景工作以新的版本重寫。
/// </summary>
public sealed class ProtectedTermChangeTests : IDisposable
{
    private readonly SearchVariantFixture _fixture = new();

    public void Dispose() => _fixture.Dispose();

    [Fact]
    public async Task Adding_and_removing_a_term_reaches_display_text_query_values_and_variants_through_one_notification_each()
    {
        DisplayConversionService display = _fixture.Display;
        display.SetGlobalMode(ChineseConversionMode.TaiwanPhrases);
        display.SetProtectedTerms(["李四"]);
        (AccountId account, FolderId inbox) = await _fixture.AccountAsync();
        MessageId message = await _fixture.DeliverAsync(account, inbox, "张三的软件");
        Assert.Equal("張三的軟體", display.ConvertText("张三的软件", ChineseConversionMode.TaiwanPhrases));
        var changes = new List<DisplayConversionChangedEventArgs>();
        display.Changed += (_, e) => changes.Add(e);

        display.SetProtectedTerms([.. display.Current.Settings.ProtectedTerms, "张三"]);

        DisplayConversionChangedEventArgs added = Assert.Single(changes);
        Assert.Equal(DisplayConversionChanges.ProtectedTerms, added.Changes);
        Assert.True(added.AffectsLists);
        Assert.True(added.AffectsReading);
        Assert.False(added.EnabledChanged);
        Assert.Equal(2, display.Current.ProtectedTermsVersion);
        Assert.Equal("张三的軟體", display.ConvertText("张三的软件", ChineseConversionMode.TaiwanPhrases));
        Assert.Equal(["张三的軟體"], _fixture.Normalizer.QueryValues("张三的軟體"));
        Assert.Equal(["张三的软件", "张三的軟體"], _fixture.Normalizer.QueryValues("张三的软件"));
        Assert.EndsWith("|2", _fixture.Normalizer.VariantsVersion, StringComparison.Ordinal);
        Assert.Equal(1, await _fixture.Backfill.UpdateAsync(SearchVariantFixture.Token));
        Assert.Equal("张三的軟體", _fixture.VariantText(message, "subject"));

        changes.Clear();
        display.SetProtectedTerms(display.Current.Settings.ProtectedTerms.Where(term => term != "张三"));

        DisplayConversionChangedEventArgs removed = Assert.Single(changes);
        Assert.True(removed.AffectsLists);
        Assert.Equal(["李四"], display.Current.Settings.ProtectedTerms);
        Assert.Equal("張三的軟體", display.ConvertText("张三的软件", ChineseConversionMode.TaiwanPhrases));
        Assert.Equal(["张三的软件", "張三的軟體"], _fixture.Normalizer.QueryValues("张三的软件"));
        Assert.Equal(1, await _fixture.Backfill.UpdateAsync(SearchVariantFixture.Token));
        Assert.Equal("張三的軟體", _fixture.VariantText(message, "subject"));
    }
}
