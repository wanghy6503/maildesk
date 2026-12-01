using MailDesk.ProtocolTesting.Imap;
using MailDesk.ProtocolTesting.Messages;
using MailKit;
using MailKit.Net.Imap;

namespace MailDesk.Integration.Tests.Imap;

public sealed class DovecotServerTests(DovecotFixture fixture)
{
    private readonly CancellationToken _cancellationToken = TestContext.Current.CancellationToken;

    [Fact]
    public async Task Server_advertises_the_extensions_the_sync_engine_relies_on()
    {
        using ImapClient client = await fixture.CreateAccount().ConnectAsync(_cancellationToken);

        TestContext.Current.TestOutputHelper?.WriteLine("Capabilities: " + string.Join(' ', client.Capabilities.Names));
        ImapCapability[] required =
        [
            ImapCapability.CondStore,
            ImapCapability.QuickResync,
            ImapCapability.Idle,
            ImapCapability.Move,
            ImapCapability.UidPlus,
            ImapCapability.SpecialUse,
            ImapCapability.Enable,
            ImapCapability.LiteralPlus,
            ImapCapability.Id,
            ImapCapability.Namespace,
            ImapCapability.ListExtended,
        ];
        Assert.All(required, capability => Assert.True(client.Capabilities.Contains(capability), $"{capability} is not advertised."));
    }

    [Fact]
    public async Task Every_new_account_has_special_use_folders()
    {
        using ImapClient client = await fixture.CreateAccount().ConnectAsync(_cancellationToken);

        (SpecialFolder Role, string Name, FolderAttributes Attribute)[] expected =
        [
            (SpecialFolder.Drafts, "Drafts", FolderAttributes.Drafts),
            (SpecialFolder.Sent, "Sent", FolderAttributes.Sent),
            (SpecialFolder.Trash, "Trash", FolderAttributes.Trash),
            (SpecialFolder.Junk, "Junk", FolderAttributes.Junk),
            (SpecialFolder.Archive, "Archive", FolderAttributes.Archive),
        ];
        Assert.All(expected, e =>
        {
            IMailFolder? folder = client.GetFolder(e.Role);
            Assert.NotNull(folder);
            Assert.Equal(e.Name, folder.FullName);
            Assert.True(folder.Attributes.HasFlag(e.Attribute), $"{e.Name} lacks the {e.Attribute} attribute.");
        });
    }

    [Fact]
    public async Task Each_account_starts_with_an_empty_isolated_mail_store()
    {
        ImapTestAccount first = fixture.CreateAccount();
        ImapTestAccount second = fixture.CreateAccount();
        await using (ImapSeeder seeder = await ImapSeeder.ConnectAsync(first, _cancellationToken))
        {
            await seeder.AppendAsync("INBOX", [new TestMessageBuilder(1).Build()], _cancellationToken);
        }

        await using ImapSeeder firstState = await ImapSeeder.ConnectAsync(first, _cancellationToken);
        await using ImapSeeder secondState = await ImapSeeder.ConnectAsync(second, _cancellationToken);
        Assert.Single((await firstState.GetFolderStateAsync("INBOX", _cancellationToken)).Messages);
        Assert.Empty((await secondState.GetFolderStateAsync("INBOX", _cancellationToken)).Messages);
    }
}
