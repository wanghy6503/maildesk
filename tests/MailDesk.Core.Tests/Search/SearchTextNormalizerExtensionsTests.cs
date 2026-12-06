using MailDesk.Core.Search;

namespace MailDesk.Core.Tests.Search;

public sealed class SearchTextNormalizerExtensionsTests
{
    [Fact]
    public void The_query_values_are_the_original_and_the_normalized_value_when_they_differ()
    {
        var normalizer = new MapNormalizer();

        Assert.Equal(["软件", "軟體"], normalizer.QueryValues("软件"));
        Assert.Equal(["软件 更新", "軟體 更新"], normalizer.QueryValues("软件 更新"));
    }

    [Fact]
    public void Without_a_different_normalized_value_only_the_original_is_searched()
    {
        Assert.Equal(["軟體"], new MapNormalizer().QueryValues("軟體"));
        Assert.Equal(["软件"], NoSearchTextNormalizer.Instance.QueryValues("软件"));
    }

    /// <summary>把「软件」換成「軟體」；沒有改變時傳回空，與正規化的契約相同。</summary>
    private sealed class MapNormalizer : ISearchTextNormalizer
    {
        public string? VariantsVersion => "map-1";

        public event EventHandler? VersionChanged
        {
            add { }
            remove { }
        }

        public string? Normalize(string text)
        {
            string result = text.Replace("软件", "軟體", StringComparison.Ordinal);
            return result == text ? null : result;
        }
    }
}
