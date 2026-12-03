using System.Globalization;
using System.Security.Cryptography;
using System.Text;
using MailDesk.Core.Mail;

namespace MailDesk.Core.Tests.Mail;

/// <summary>
/// 識別鍵決定兩份副本是不是同一封郵件，每一項規則各有案例。Bcc 不列入識別鍵：輸入中沒有它，
/// 寄件備份與收件者的副本是同一封郵件，由郵件儲存的測試以實際寫入證明。
/// </summary>
public sealed class MessageIdentityTests
{
    private static readonly DateTimeOffset Date = new(2026, 12, 1, 8, 30, 15, TimeSpan.FromHours(8));

    [Theory]
    [InlineData("<abc@example.com>", "abc@example.com")]
    [InlineData("  <abc@example.com>  ", "abc@example.com")]
    [InlineData("abc@example.com", "abc@example.com")]
    [InlineData("\t abc@example.com \r\n", "abc@example.com")]
    [InlineData("< abc@example.com >", "abc@example.com")]
    [InlineData("<<abc@example.com>>", "<abc@example.com>")]
    [InlineData("<abc@example.com", "<abc@example.com")]
    [InlineData("<>", "")]
    [InlineData("   ", "")]
    [InlineData(null, "")]
    [InlineData("<ABC@Example.com>", "ABC@Example.com")]
    public void Message_id_loses_surrounding_whitespace_and_one_pair_of_angle_brackets_but_keeps_its_case(string? value, string expected)
    {
        Assert.Equal(expected, MessageIdentity.NormalizeMessageId(value));
    }

    [Fact]
    public void Gmail_message_id_is_the_key_of_an_account_that_uses_labels()
    {
        Assert.Equal("gm:1234567890123456789", Key(usesLabels: true, providerMessageId: "1234567890123456789"));
    }

    [Fact]
    public void Gmail_message_id_is_ignored_by_an_account_that_does_not_use_labels()
    {
        Assert.Equal(Key(), Key(usesLabels: false, providerMessageId: "1234567890123456789"));
    }

    [Fact]
    public void An_account_that_uses_labels_falls_back_to_the_header_hash_without_a_gmail_message_id()
    {
        Assert.Equal(Key(), Key(usesLabels: true, providerMessageId: null));
        Assert.Equal(Key(), Key(usesLabels: true, providerMessageId: " "));
    }

    [Fact]
    public void Header_hash_is_the_first_16_bytes_of_sha256_over_the_newline_joined_fields_in_lowercase_hex()
    {
        string text = string.Join(
            '\n',
            "abc@example.com",
            Date.ToUnixTimeSeconds().ToString(CultureInfo.InvariantCulture),
            "Hello",
            "alice@example.com",
            "bob@example.com,carol@example.com");
        string expected = "h:" + Convert.ToHexStringLower(SHA256.HashData(Encoding.UTF8.GetBytes(text)).AsSpan(0, 16));

        string key = Key(to: ["Carol@Example.com"], cc: ["bob@example.com"]);

        Assert.Equal(expected, key);
        Assert.Matches("^h:[0-9a-f]{32}$", key);
    }

    [Fact]
    public void Angle_brackets_and_whitespace_around_the_message_id_do_not_change_the_key()
    {
        Assert.Equal(Key(messageId: "abc@example.com"), Key(messageId: "  <abc@example.com> "));
    }

    [Fact]
    public void Message_id_case_changes_the_key()
    {
        Assert.NotEqual(Key(messageId: "abc@example.com"), Key(messageId: "ABC@example.com"));
    }

    [Fact]
    public void Missing_message_id_hashes_as_an_empty_field()
    {
        Assert.Equal(Key(messageId: null), Key(messageId: "<>"));
        Assert.NotEqual(Key(messageId: null), Key());
    }

    [Fact]
    public void Missing_date_hashes_as_an_empty_field_and_differs_from_any_date()
    {
        string text = string.Join('\n', "abc@example.com", string.Empty, "Hello", "alice@example.com", "bob@example.com,carol@example.com");
        string expected = "h:" + Convert.ToHexStringLower(SHA256.HashData(Encoding.UTF8.GetBytes(text)).AsSpan(0, 16));

        Assert.Equal(expected, Key(withDate: false));
        Assert.NotEqual(Key(withDate: false), Key());
    }

    [Fact]
    public void Date_uses_unix_seconds_so_the_offset_and_milliseconds_do_not_matter()
    {
        Assert.Equal(Key(), Key(date: Date.ToUniversalTime().AddMilliseconds(999)));
        Assert.NotEqual(Key(), Key(date: Date.AddSeconds(1)));
    }

    [Fact]
    public void Subject_surrounding_whitespace_does_not_change_the_key_but_its_case_does()
    {
        Assert.Equal(Key(), Key(subject: "  Hello \t"));
        Assert.NotEqual(Key(), Key(subject: "hello"));
    }

    [Fact]
    public void Address_case_and_order_do_not_change_the_key()
    {
        Assert.Equal(
            Key(from: ["alice@example.com", "bob@example.com"], to: ["carol@example.com", "dave@example.com"]),
            Key(from: ["BOB@example.com", "Alice@Example.com"], to: ["DAVE@example.com", "carol@example.com"]));
    }

    [Fact]
    public void To_and_cc_are_merged_and_deduplicated()
    {
        string expected = Key(to: ["bob@example.com", "carol@example.com"], cc: []);

        Assert.Equal(expected, Key(to: ["bob@example.com"], cc: ["carol@example.com"]));
        Assert.Equal(expected, Key(to: ["bob@example.com", "carol@example.com"], cc: ["Bob@Example.com"]));
        Assert.Equal(expected, Key(to: [], cc: ["carol@example.com", "bob@example.com", "CAROL@example.com"]));
    }

    [Fact]
    public void From_is_part_of_the_key_and_is_not_deduplicated()
    {
        Assert.NotEqual(Key(), Key(from: ["mallory@example.com"]));
        Assert.NotEqual(Key(), Key(from: ["alice@example.com", "Alice@example.com"]));
    }

    [Fact]
    public void Two_messages_without_message_id_or_date_and_with_the_same_subject_and_addresses_share_a_key()
    {
        Assert.Equal(Key(messageId: null, withDate: false), Key(messageId: "  ", withDate: false));
    }

    private static string Key(
        bool usesLabels = false,
        string? providerMessageId = null,
        string? messageId = "<abc@example.com>",
        bool withDate = true,
        DateTimeOffset? date = null,
        string subject = "Hello",
        string[]? from = null,
        string[]? to = null,
        string[]? cc = null) =>
        MessageIdentity.ComputeKey(
            usesLabels,
            providerMessageId,
            messageId,
            withDate ? date ?? Date : null,
            subject,
            from ?? ["alice@example.com"],
            to ?? ["bob@example.com"],
            cc ?? ["carol@example.com"]);
}
