using MailDesk.Core.Mailbox;
using MailDesk.Core.Rules;

namespace MailDesk.Core.Tests.Rules;

/// <summary>
/// 條件的比對：每個欄位取哪些值、每種比較方式、位址欄位的名稱與位址、「不包含」要每個值都不包含、
/// NFKC 正規化與不分大小寫、內文是給定的純文字，以及正規表示式。
/// </summary>
public sealed class RuleConditionTests
{
    private static readonly RuleMessage Sample = new()
    {
        Subject = "Quarterly Report 第三季",
        From = [new EmailAddress("Alice Chen", "alice@example.com")],
        To = [new EmailAddress(null, "me@example.org"), new EmailAddress("Team", "team@example.org")],
        Cc = [new EmailAddress("Bob", "bob@example.net")],
        Bcc = [new EmailAddress(null, "hidden@example.net")],
        ReplyTo = [new EmailAddress(null, "replies@example.com")],
        Body = "Hello team, the invoice is attached.",
        AttachmentNames = ["invoice-2026.pdf", "notes.txt"],
        HasAttachments = true,
    };

    public static TheoryData<RuleField, RuleComparison, string, bool> SampleRows => new()
    {
        // 寄件者：名稱與位址各是一個值
        { RuleField.From, RuleComparison.Contains, "alice", true },
        { RuleField.From, RuleComparison.Contains, "Chen", true },
        { RuleField.From, RuleComparison.EqualTo, "ALICE@EXAMPLE.COM", true },
        { RuleField.From, RuleComparison.EqualTo, "alice chen", true },
        { RuleField.From, RuleComparison.EqualTo, "Alice Chen <alice@example.com>", false },
        { RuleField.From, RuleComparison.BeginsWith, "alice@", true },
        { RuleField.From, RuleComparison.EndsWith, "@example.com", true },
        { RuleField.From, RuleComparison.EndsWith, "chen", true },
        { RuleField.From, RuleComparison.DoesNotContain, "bob", true },
        { RuleField.From, RuleComparison.DoesNotContain, "alice", false },
        { RuleField.From, RuleComparison.DoesNotContain, "Chen", false },

        // 收件者：To、Cc 與 Bcc
        { RuleField.Recipients, RuleComparison.Contains, "team@", true },
        { RuleField.Recipients, RuleComparison.Contains, "bob", true },
        { RuleField.Recipients, RuleComparison.Contains, "hidden", true },
        { RuleField.Recipients, RuleComparison.EqualTo, "team", true },
        { RuleField.Recipients, RuleComparison.Contains, "alice", false },
        { RuleField.Recipients, RuleComparison.DoesNotContain, "example.org", false },
        { RuleField.Recipients, RuleComparison.DoesNotContain, "hidden", false },
        { RuleField.Recipients, RuleComparison.DoesNotContain, "nobody", true },

        // 副本只有 Cc
        { RuleField.Cc, RuleComparison.Contains, "bob", true },
        { RuleField.Cc, RuleComparison.Contains, "team", false },
        { RuleField.Cc, RuleComparison.DoesNotContain, "team", true },

        // 回覆地址
        { RuleField.ReplyTo, RuleComparison.EqualTo, "replies@example.com", true },
        { RuleField.ReplyTo, RuleComparison.Contains, "alice", false },

        // 主旨
        { RuleField.Subject, RuleComparison.Contains, "report", true },
        { RuleField.Subject, RuleComparison.Contains, "第三季", true },
        { RuleField.Subject, RuleComparison.BeginsWith, "quarterly", true },
        { RuleField.Subject, RuleComparison.EndsWith, "第三季", true },
        { RuleField.Subject, RuleComparison.EqualTo, "Quarterly", false },
        { RuleField.Subject, RuleComparison.EqualTo, "quarterly report 第三季", true },
        { RuleField.Subject, RuleComparison.DoesNotContain, "invoice", true },
        { RuleField.Subject, RuleComparison.DoesNotContain, "REPORT", false },

        // 內文
        { RuleField.Body, RuleComparison.Contains, "INVOICE", true },
        { RuleField.Body, RuleComparison.BeginsWith, "hello", true },
        { RuleField.Body, RuleComparison.DoesNotContain, "invoice", false },
        { RuleField.Body, RuleComparison.DoesNotContain, "refund", true },

        // 附件檔名：任一個符合
        { RuleField.AttachmentName, RuleComparison.EndsWith, ".PDF", true },
        { RuleField.AttachmentName, RuleComparison.EqualTo, "notes.txt", true },
        { RuleField.AttachmentName, RuleComparison.BeginsWith, "notes", true },
        { RuleField.AttachmentName, RuleComparison.EqualTo, "notes", false },
        { RuleField.AttachmentName, RuleComparison.DoesNotContain, ".exe", true },
        { RuleField.AttachmentName, RuleComparison.DoesNotContain, "invoice", false },

        // 有附件
        { RuleField.HasAttachment, RuleComparison.EqualTo, RuleCondition.True, true },
        { RuleField.HasAttachment, RuleComparison.EqualTo, RuleCondition.False, false },

        // 正規表示式：不分大小寫
        { RuleField.Subject, RuleComparison.MatchesRegex, @"q[a-z]+ly\s+report", true },
        { RuleField.From, RuleComparison.MatchesRegex, @"^alice@example\.(com|org)$", true },
        { RuleField.From, RuleComparison.MatchesRegex, @"^chen$", false },
        { RuleField.Body, RuleComparison.MatchesRegex, @"[0-9]{4}", false },
        { RuleField.AttachmentName, RuleComparison.MatchesRegex, @"^invoice-[0-9]{4}\.pdf$", true },
        { RuleField.Recipients, RuleComparison.MatchesRegex, @"^hidden@", true },
    };

    [Theory]
    [MemberData(nameof(SampleRows))]
    public void A_condition_on_the_sample_message_matches_as_tabulated(RuleField field, RuleComparison comparison, string value, bool expected) =>
        Assert.Equal(expected, RuleConditions.Matches(new RuleCondition(field, comparison, value), Sample));

    public static TheoryData<RuleField, RuleComparison, string, bool> EmptyFieldRows => new()
    {
        { RuleField.Cc, RuleComparison.Contains, "x", false },
        { RuleField.Cc, RuleComparison.DoesNotContain, "x", true },
        { RuleField.Cc, RuleComparison.EqualTo, "x", false },
        { RuleField.ReplyTo, RuleComparison.DoesNotContain, "x", true },
        { RuleField.AttachmentName, RuleComparison.DoesNotContain, "x", true },
        { RuleField.AttachmentName, RuleComparison.Contains, "x", false },
        { RuleField.HasAttachment, RuleComparison.EqualTo, RuleCondition.False, true },
        { RuleField.Subject, RuleComparison.DoesNotContain, "x", true },
        { RuleField.Body, RuleComparison.DoesNotContain, "x", true },
    };

    [Theory]
    [MemberData(nameof(EmptyFieldRows))]
    public void A_field_without_values_matches_only_does_not_contain(RuleField field, RuleComparison comparison, string value, bool expected)
    {
        var message = new RuleMessage { From = [new EmailAddress(null, "alice@example.com")], Body = string.Empty };

        Assert.Equal(expected, RuleConditions.Matches(new RuleCondition(field, comparison, value), message));
    }

    [Theory]
    [InlineData(RuleComparison.Contains)]
    [InlineData(RuleComparison.DoesNotContain)]
    [InlineData(RuleComparison.EqualTo)]
    [InlineData(RuleComparison.MatchesRegex)]
    public void A_body_condition_does_not_match_a_message_whose_body_is_not_downloaded(RuleComparison comparison)
    {
        RuleMessage message = Sample with { Body = null };

        Assert.False(RuleConditions.Matches(new RuleCondition(RuleField.Body, comparison, "invoice"), message));
    }

    [Fact]
    public void A_blank_display_name_is_not_a_value_but_the_address_still_is()
    {
        var message = new RuleMessage { From = [new EmailAddress("  ", "alice@example.com")] };

        Assert.False(RuleConditions.Matches(new RuleCondition(RuleField.From, RuleComparison.EqualTo, "  "), message));
        Assert.True(RuleConditions.Matches(new RuleCondition(RuleField.From, RuleComparison.DoesNotContain, "  "), message));
        Assert.True(RuleConditions.Matches(new RuleCondition(RuleField.From, RuleComparison.EqualTo, "alice@example.com"), message));
    }

    public static TheoryData<string, RuleComparison, string, bool> NormalizationRows => new()
    {
        // 全形英數字與半形相同
        { "Ｉｎｖｏｉｃｅ　１２３", RuleComparison.Contains, "invoice 123", true },
        { "Invoice 123", RuleComparison.Contains, "ＩＮＶＯＩＣＥ", true },
        { "Invoice 123", RuleComparison.EqualTo, "ｉｎｖｏｉｃｅ　１２３", true },

        // 相容字元（合字、半形片假名）正規化後比較
        { "ﬁle report", RuleComparison.BeginsWith, "file", true },
        { "ｶﾀｶﾅ", RuleComparison.EqualTo, "カタカナ", true },

        // 正規表示式比對的是正規化後的文字：全形數字成為 ASCII 數字
        { "訂單 １２３４", RuleComparison.MatchesRegex, "[0-9]{4}", true },
        { "ＲＥＰＯＲＴ", RuleComparison.MatchesRegex, "^report$", true },

        // 不分大小寫，但不同的字仍然不同
        { "STRASSE", RuleComparison.EqualTo, "strasse", true },
        { "Résumé", RuleComparison.EqualTo, "resume", false },
    };

    [Theory]
    [MemberData(nameof(NormalizationRows))]
    public void Text_is_compared_after_NFKC_normalization_and_without_case(string subject, RuleComparison comparison, string value, bool expected) =>
        Assert.Equal(expected, RuleConditions.Matches(new RuleCondition(RuleField.Subject, comparison, value), new RuleMessage { Subject = subject }));

    [Fact]
    public void Markup_in_the_given_body_text_is_compared_as_text()
    {
        // 內文由萃取轉成純文字之後才交給比對，所以比對本身不知道 HTML：這裡給的文字中出現的角括號就只是文字
        var message = new RuleMessage { Body = "Use <b> for bold" };

        Assert.True(RuleConditions.Matches(new RuleCondition(RuleField.Body, RuleComparison.Contains, "<b>"), message));
        Assert.False(RuleConditions.Matches(new RuleCondition(RuleField.Body, RuleComparison.Contains, "<i>"), message));
    }
}
