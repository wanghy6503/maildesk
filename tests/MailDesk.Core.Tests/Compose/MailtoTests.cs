using MailDesk.Core.Compose;
using static MailDesk.Core.Tests.Compose.ComposeFixtures;

namespace MailDesk.Core.Tests.Compose;

public sealed class MailtoTests
{
    [Fact]
    public void Path_and_to_parameters_are_recipients()
    {
        MailtoMessage message = Parse("mailto:a@example.com,b@example.com?to=c@example.com&To=d@example.com");

        Assert.Equal(["a@example.com", "b@example.com", "c@example.com", "d@example.com"], Addresses(message.To));
        Assert.Empty(message.Cc);
        Assert.Empty(message.Bcc);
        Assert.Null(message.Subject);
        Assert.Empty(message.BodyLines);
    }

    [Fact]
    public void Parameter_names_and_the_scheme_are_case_insensitive()
    {
        MailtoMessage message = Parse("MAILTO:a@example.com?CC=b@example.com&Bcc=c@example.com&SUBJECT=Hi&BoDy=Text");

        Assert.Equal(["b@example.com"], Addresses(message.Cc));
        Assert.Equal(["c@example.com"], Addresses(message.Bcc));
        Assert.Equal("Hi", message.Subject);
        Assert.Equal(["Text"], message.BodyLines);
    }

    [Fact]
    public void Values_are_percent_decoded_as_utf8_and_plus_is_not_a_space()
    {
        MailtoMessage message = Parse("mailto:%22Wang%2C%20A%22%20%3Ca%40example.com%3E?subject=%E5%A0%B1%E5%91%8A%20Q1+Q2");

        Assert.Equal([A("a@example.com", "Wang, A")], message.To);
        Assert.Equal("報告 Q1+Q2", message.Subject);
    }

    [Theory]
    [InlineData("mailto:a@example.com?subject=100%", "100%")]
    [InlineData("mailto:a@example.com?subject=%ZZbad", "%ZZbad")]
    [InlineData("mailto:a@example.com?subject=%E5%A0", "%E5%A0")]
    [InlineData("mailto:a@example.com?subject=%FFx", "%FFx")]
    public void Values_that_fail_to_decode_are_kept_as_written(string uri, string subject)
    {
        Assert.Equal(subject, Parse(uri).Subject);
    }

    [Fact]
    public void Body_lines_become_separate_lines()
    {
        MailtoMessage message = Parse("mailto:a@example.com?body=First%0D%0ASecond%0AThird%0D%0DFifth");

        Assert.Equal(["First", "Second", "Third", string.Empty, "Fifth"], message.BodyLines);
    }

    [Fact]
    public void From_attach_and_unknown_parameters_are_ignored()
    {
        MailtoMessage message = Parse("mailto:a@example.com?from=evil@example.net&attach=C:%5Csecret.txt&in-reply-to=%3Cx%40example.net%3E&x=1&novalue");

        Assert.Equal(["a@example.com"], Addresses(message.To));
        Assert.Empty(message.Cc);
        Assert.Null(message.Subject);
        Assert.Empty(message.BodyLines);
    }

    [Fact]
    public void Only_the_first_subject_and_body_are_used()
    {
        MailtoMessage message = Parse("mailto:?subject=One&subject=Two&body=A&body=B");

        Assert.Empty(message.To);
        Assert.Equal("One", message.Subject);
        Assert.Equal(["A"], message.BodyLines);
    }

    [Fact]
    public void Unparsable_addresses_are_kept_as_invalid_text()
    {
        MailtoMessage message = Parse("mailto:not%20an%20address,b@example.com");

        Assert.Equal(["not an address", "b@example.com"], Addresses(message.To));
    }

    [Fact]
    public void Uris_longer_than_the_limit_are_truncated()
    {
        string body = new('x', 9000);

        MailtoMessage message = Parse($"mailto:a@example.com?body={body}");

        Assert.Equal(Mailto.MaxLength - "mailto:a@example.com?body=".Length, message.BodyLines.Single().Length);
    }

    [Theory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData("   ")]
    [InlineData("https://example.com")]
    [InlineData("mail:a@example.com")]
    [InlineData("a@example.com")]
    public void Anything_but_a_mailto_uri_fails_without_throwing(string? uri)
    {
        Assert.False(Mailto.TryParse(uri, out MailtoMessage? message));
        Assert.Null(message);
    }

    private static MailtoMessage Parse(string uri)
    {
        Assert.True(Mailto.TryParse(uri, out MailtoMessage? message));
        return message;
    }
}
