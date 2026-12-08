using MailDesk.Core.Compose;
using MailDesk.Core.Mailbox;
using MailDesk.Infrastructure.Mime.Composing;
using MailDesk.Infrastructure.Tests.Mime.Composing;
using MimeKit;
using static MailDesk.Infrastructure.Tests.Mime.Composing.AssemblyTesting;

namespace MailDesk.Infrastructure.Tests.Security;

/// <summary>
/// <c>mailto:</c> 網址可以把百分比編碼的換行放進主旨與收件者的顯示名稱（例如 <c>subject=Hi%0D%0ABcc:%20...</c>）。
/// 換行留在文字之中直到寄出；組裝郵件時不能讓它變成另一個標頭，否則外部網頁可以替使用者加上收件者。
/// </summary>
public sealed class HeaderInjectionTests : IDisposable
{
    private const string InjectedSubject = "Hello\r\nBcc: attacker@example.net\r\nX-Injected: yes";

    private readonly AssemblyFixture _fixture = new();

    public void Dispose() => _fixture.Dispose();

    [Fact]
    public void A_mailto_subject_keeps_the_encoded_line_breaks_as_text()
    {
        Assert.True(Mailto.TryParse("mailto:a@example.com?subject=Hello%0D%0ABcc:%20attacker@example.net%0D%0AX-Injected:%20yes", out MailtoMessage? message));

        Assert.Equal(InjectedSubject, message.Subject);
    }

    [Theory]
    [InlineData(MessageAssemblyPurpose.Submission)]
    [InlineData(MessageAssemblyPurpose.DraftCopy)]
    public void Line_breaks_in_the_subject_do_not_become_headers_of_the_assembled_message(MessageAssemblyPurpose purpose)
    {
        MessageAssembly message = Reply() with { Subject = InjectedSubject, Purpose = purpose, DraftRevision = purpose == MessageAssemblyPurpose.DraftCopy ? 1 : 0 };

        AssembledMessage assembled = _fixture.Assembler.Assemble(message, AssemblyFixture.Token);

        using MimeMessage parsed = Parse(assembled.Bytes);
        Assert.DoesNotContain(parsed.Bcc.Mailboxes, mailbox => mailbox.Address == "attacker@example.net");
        Assert.Null(parsed.Headers["X-Injected"]);
        Assert.Single(parsed.Headers, header => header.Id == HeaderId.Subject);
        Assert.DoesNotContain("attacker@example.net", assembled.Envelope?.Recipients ?? [], StringComparer.OrdinalIgnoreCase);
    }

    /// <summary>收件者的顯示名稱同樣來自網址（例如 <c>to=%22Name%0D%0ABcc:...%22%3Ca@example.com%3E</c>），換行也不能變成標頭或收件者。</summary>
    [Theory]
    [InlineData(MessageAssemblyPurpose.Submission)]
    [InlineData(MessageAssemblyPurpose.DraftCopy)]
    public void Line_breaks_in_a_display_name_do_not_become_headers_or_recipients(MessageAssemblyPurpose purpose)
    {
        MessageAssembly message = Reply() with
        {
            Recipients = new DraftAddresses([new EmailAddress(InjectedSubject, "someone@example.org")], [], []),
            Purpose = purpose,
            DraftRevision = purpose == MessageAssemblyPurpose.DraftCopy ? 1 : 0,
        };

        AssembledMessage assembled = _fixture.Assembler.Assemble(message, AssemblyFixture.Token);

        using MimeMessage parsed = Parse(assembled.Bytes);
        Assert.Empty(parsed.Bcc);
        Assert.Null(parsed.Headers["X-Injected"]);
        MailboxAddress to = Assert.Single(parsed.To.Mailboxes);
        Assert.Equal("someone@example.org", to.Address);
        if (assembled.Envelope is { } envelope)
        {
            Assert.Equal(["someone@example.org"], envelope.Recipients);
        }
    }
}
