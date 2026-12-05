using System.Text;
using MailDesk.Infrastructure.Mime.Composing;

namespace MailDesk.Infrastructure.Tests.Mime.Composing;

/// <summary>規範形式的檢查找出 MailKit 會改寫或無法原樣保存的位元組。</summary>
public sealed class CanonicalMimeTests
{
    private const string Header = "From: a@example.com\r\nTo: b@example.org\r\nSubject: s\r\nMIME-Version: 1.0\r\nContent-Type: text/plain; charset=utf-8\r\nContent-Transfer-Encoding: quoted-printable\r\n\r\n";

    [Fact]
    public void Seven_bit_crlf_message_ending_with_a_newline_is_canonical()
    {
        Assert.True(CanonicalMime.IsCanonical(Bytes(Header + "body\r\n"), out string? problem, TestContext.Current.CancellationToken), problem);
    }

    [Theory]
    [InlineData("body", "CRLF")]
    [InlineData("first\nsecond\r\n", "bare LF")]
    [InlineData("first\rsecond\r\n", "bare CR")]
    [InlineData("café\r\n", "7-bit")]
    public void Message_that_mailkit_could_rewrite_is_not_canonical(string body, string expected)
    {
        Assert.False(CanonicalMime.IsCanonical(Bytes(Header + body), out string? problem, TestContext.Current.CancellationToken));
        Assert.Contains(expected, problem, StringComparison.Ordinal);
    }

    [Fact]
    public void Line_longer_than_998_bytes_is_not_canonical_but_998_is()
    {
        Assert.True(CanonicalMime.IsCanonical(Bytes(Header + new string('x', 998) + "\r\n"), out _, TestContext.Current.CancellationToken));
        Assert.False(CanonicalMime.IsCanonical(Bytes(Header + new string('x', 999) + "\r\n"), out string? problem, TestContext.Current.CancellationToken));
        Assert.Contains("longer than 998", problem, StringComparison.Ordinal);
    }

    private static byte[] Bytes(string text) => Encoding.UTF8.GetBytes(text);
}
