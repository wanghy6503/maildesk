using MailDesk.Core.Mailbox;
using MailDesk.Infrastructure.LocalArchive;
using MailDesk.Infrastructure.Storage.Mail;
using MailDesk.Infrastructure.Tests.Storage.Mail;

namespace MailDesk.Infrastructure.Tests.LocalArchive;

public sealed class LocalArchiveMessageCounterTests
{
    [Fact]
    public async Task Only_the_messages_of_the_local_archive_are_counted()
    {
        using var fixture = new ArchiveFixture();
        AccountId server = await fixture.Mail.AddAccountAsync();
        FolderId inbox = await fixture.Mail.CollectionAsync(server, "INBOX", CollectionRole.Inbox);
        await fixture.Mail.DeliverAsync(server, inbox, TestMail.Message("<server@example.com>"), uid: 1);
        var counter = new LocalArchiveMessageCounter();
        Assert.Equal(0, await CountAsync(fixture, counter));

        await fixture.ImportAsync(fixture.File("a.eml", Eml.Plain("a@example.com")), fixture.File("b.eml", Eml.Plain("b@example.com")));

        Assert.Equal(2, await CountAsync(fixture, counter));
    }

    private static async Task<int> CountAsync(ArchiveFixture fixture, LocalArchiveMessageCounter counter) =>
        await fixture.Mail.Storage.ReadAsync((connection, transaction) => counter.Count(connection, transaction), TestContext.Current.CancellationToken);
}
