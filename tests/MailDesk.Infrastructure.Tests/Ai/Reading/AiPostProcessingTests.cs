using MailDesk.Core.Ai.Reading;
using MailDesk.Core.Mailbox;
using MailDesk.Infrastructure.Ai.PostProcessing;

namespace MailDesk.Infrastructure.Tests.Ai.Reading;

public sealed class AiPostProcessingTests
{
    private const string Source = "Hi Bob,\n\nThe invoice total is NT$1,250,000 and the  deposit of USD 300.00 is due.\nＰｌｅａｓｅ　reply\u200B by Friday.\n報價是 1,200 元，數量 25 個。";

    [Theory]
    [InlineData("invoice total is NT$1250000")]
    [InlineData("THE INVOICE TOTAL")]
    [InlineData("the deposit of usd 300.00")]
    [InlineData("please reply by friday")]
    [InlineData("「please reply by Friday」")]
    [InlineData("\"Please reply by Friday.\"")]
    [InlineData("報價是 1200 元")]
    public void A_value_occurs_when_it_matches_after_normalization(string value) => Assert.True(AiTextMatch.OccursIn(value, Source));

    [Theory]
    [InlineData("please reply by Monday")]
    [InlineData("invoice total is NT$1,250,001")]
    [InlineData("")]
    [InlineData("   ")]
    [InlineData(null)]
    public void A_value_that_is_not_in_the_text_does_not_occur(string? value) => Assert.False(AiTextMatch.OccursIn(value, Source));

    [Theory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData("null")]
    [InlineData("None")]
    [InlineData("N/A")]
    [InlineData("unknown")]
    [InlineData("Not provided")]
    [InlineData("未提供")]
    [InlineData("無")]
    [InlineData("\"-\"")]
    public void Words_that_mean_no_value_are_recognized(string? value) => Assert.True(AiTextMatch.IsNoValue(value));

    [Theory]
    [InlineData("NT$1,250,000", "NT$1,250,000")]
    [InlineData("NT$1250000", "NT$1250000")]
    [InlineData("USD 300.00", "USD 300.00")]
    [InlineData("300.00", "300.00")]
    [InlineData("1,200 元", "1,200 元")]
    [InlineData(" \"NT$1,250,000\" ", "NT$1,250,000")]
    public void An_amount_that_looks_like_money_and_occurs_in_the_text_is_kept(string value, string expected) =>
        Assert.Equal(expected, AiAmountFilter.Accept(value, Source));

    [Theory]
    [InlineData("25")]
    [InlineData("1250000")]
    [InlineData("NT$999")]
    [InlineData("$25/hr")]
    [InlineData("$150K/yr")]
    [InlineData("null")]
    [InlineData(null)]
    public void An_amount_that_does_not_look_like_money_or_is_not_in_the_text_is_dropped(string? value) =>
        Assert.Null(AiAmountFilter.Accept(value, Source + " Rate: $25/hr, salary $150K/yr."));

    [Theory]
    [InlineData("$12", true)]
    [InlineData("€ 1.234", true)]
    [InlineData("£5", true)]
    [InlineData("¥3000", true)]
    [InlineData("3000 JPY", true)]
    [InlineData("TWD1,200", true)]
    [InlineData("新台幣 5,000", true)]
    [InlineData("12.50", true)]
    [InlineData("12.5", false)]
    [InlineData("12", false)]
    [InlineData("order 12345", false)]
    [InlineData("$3 per month", false)]
    [InlineData("$1.5M", false)]
    [InlineData("2026-12-15", false)]
    public void Amounts_need_a_currency_or_two_decimals_and_are_not_rates(string value, bool expected) =>
        Assert.Equal(expected, AiAmountFilter.LooksLikeAmount(value));

    [Theory]
    [InlineData("m1", "m1")]
    [InlineData(" [M2] ", "m2")]
    [InlineData("m1#2", "m1")]
    [InlineData("\"m03\"", "m3")]
    [InlineData("m:1", null)]
    [InlineData("message 1", null)]
    [InlineData("t:5", null)]
    [InlineData("", null)]
    public void Source_codes_are_normalized(string code, string? expected) => Assert.Equal(expected, AiSourceCodes.Normalize(code));

    [Fact]
    public void Fabricated_source_codes_are_removed_and_marked()
    {
        AiReadingSource[] sources = [Source1, Source2];

        (IReadOnlyList<AiCitation> citations, AiItemMarks marks) = AiSourceCodes.Resolve(["m2", "m9", "m1#1", "m2", "m:4"], sources);

        Assert.Equal([new AiCitation("m2", new MessageId(20)), new AiCitation("m1", new MessageId(10))], citations);
        Assert.Equal(AiItemMarks.InvalidSourceRemoved, marks);
    }

    [Fact]
    public void An_item_without_a_valid_source_is_marked()
    {
        AiReadingSource[] sources = [Source1, Source2];

        Assert.Equal(AiItemMarks.NoSource, AiSourceCodes.Resolve([], sources).Marks);
        Assert.Equal(AiItemMarks.NoSource, AiSourceCodes.Resolve(null, sources).Marks);
        Assert.Equal(AiItemMarks.NoSource | AiItemMarks.InvalidSourceRemoved, AiSourceCodes.Resolve(["m7"], sources).Marks);
    }

    [Fact]
    public void Citations_in_free_text_are_split_into_valid_and_invalid_codes()
    {
        (IReadOnlyList<AiCitation> citations, IReadOnlyList<string> invalid) = AiSourceCodes.FromText(
            "Alice agreed [m2]. The budget was raised [m1, m9] and again [m1#2]; see [m5]. Not a citation: m3 or [x1].",
            [Source1, Source2]);

        Assert.Equal([new AiCitation("m2", new MessageId(20)), new AiCitation("m1", new MessageId(10))], citations);
        Assert.Equal(["m9", "m5"], invalid);
    }

    private static readonly AiReadingSource Source1 = new("m1", new MessageId(10), new EmailAddress("Alice", "alice@example.com"), DateTimeOffset.UnixEpoch, "one");

    private static readonly AiReadingSource Source2 = new("m2", new MessageId(20), new EmailAddress("Bob", "bob@example.com"), DateTimeOffset.UnixEpoch, "two");
}
