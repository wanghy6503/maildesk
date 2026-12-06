using MailDesk.Core.Ai.Access;
using MailDesk.Core.Ai.Proposals;
using MailDesk.Core.Compose.Identities;
using MailDesk.Core.Compose.Recipients;
using MailDesk.Core.Mailbox;
using MailDesk.Core.Reading;
using MailDesk.Core.Settings;
using MailDesk.Infrastructure.Ai.Access;
using MailDesk.Infrastructure.Mime;
using MailDesk.Infrastructure.Rendering;
using MailDesk.Infrastructure.Storage;
using MailDesk.Infrastructure.Storage.Content;
using MailDesk.Infrastructure.Storage.Identities;
using MailDesk.Infrastructure.Storage.Reading;
using MailDesk.Infrastructure.Tests.Rendering;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Abstractions;

namespace MailDesk.Infrastructure.Tests.Ai.Access;

public sealed class MailboxAccessCompositionTests : IDisposable
{
    private readonly MailboxAccessFixture _fixture = new();

    public void Dispose() => _fixture.Dispose();

    [Fact]
    public async Task The_registration_provides_one_policy_the_audit_and_working_tools()
    {
        using ServiceProvider provider = Services(withProposalSink: true).AddMailboxAccess().BuildServiceProvider();

        IMailboxAccessPolicy policy = provider.GetRequiredService<IMailboxAccessPolicy>();
        IMailboxTools tools = provider.GetRequiredService<IMailboxTools>();
        ImapAccount account = await _fixture.ImapAccountAsync();
        policy.SetGrant(AiClientKind.Assistant, new MailboxGrant(MailboxAccessLevel.ReadOnly, [MailboxAccessFixture.Open(account.Id)]));
        MailboxToolResult result = await tools.InvokeAsync(new AiProposalOrigin(AiClientKind.Assistant, "s1", "Test"), MailboxToolNames.ListAccounts, "{}", MailboxAccessFixture.Token);

        Assert.Same(policy, provider.GetRequiredService<IMailboxGrantDefaults>());
        Assert.Same(provider.GetRequiredService<AiAccessAuditStore>(), provider.GetRequiredService<IAiAccessAudit>());
        Assert.Equal(MailboxToolOutcome.Allowed, result.Outcome);
        Assert.Equal(1, result.ItemCount);
        Assert.Single((await provider.GetRequiredService<IAiAccessAudit>().ReadAsync(new AiAccessAuditQuery(), MailboxAccessFixture.Token)).Entries);
    }

    [Fact]
    public void The_tools_are_not_built_without_a_proposal_entry()
    {
        using ServiceProvider provider = Services(withProposalSink: false).AddMailboxAccess().BuildServiceProvider();

        Assert.Throws<InvalidOperationException>(() => provider.GetRequiredService<IMailboxTools>());
    }

    private ServiceCollection Services(bool withProposalSink)
    {
        var services = new ServiceCollection();
        var decoder = new BodyTextDecoder(NullLogger<BodyTextDecoder>.Instance);
        services.AddSingleton<ILoggerFactory>(NullLoggerFactory.Instance);
        services.AddSingleton(typeof(ILogger<>), typeof(Logger<>));
        services.AddSingleton<TimeProvider>(_fixture.Time);
        services.AddSingleton<ISettingsStore>(_fixture.Settings);
        services.AddSingleton<IStorageReader>(_fixture.Storage);
        services.AddSingleton<IStorageWriter>(_fixture.Storage);
        services.AddSingleton<IChangeSetFeed>(_fixture.Storage);
        services.AddSingleton<IThreadReader>(_fixture.Threads);
        services.AddSingleton<IMessageBodySource>(new StorageBodySource(_fixture.Storage, _fixture.Storage, _fixture.Store, _fixture.Content, decoder, NullLogger<StorageBodySource>.Instance));
        services.AddSingleton<IMessageTextSource>(new MessageRenderer(new FakePartContent(), new FakeRemoteImageFetcher(), NullLogger<MessageRenderer>.Instance));
        services.AddSingleton(_fixture.Content);
        services.AddSingleton(decoder);
        services.AddSingleton<IIdentityDirectory>(new StorageIdentityDirectory(_fixture.Storage));
        services.AddSingleton<IRecipientSuggestions>(_fixture.Contacts);
        if (withProposalSink)
        {
            services.AddSingleton<IAiProposalSink>(_fixture.Proposals);
        }

        return services;
    }
}
