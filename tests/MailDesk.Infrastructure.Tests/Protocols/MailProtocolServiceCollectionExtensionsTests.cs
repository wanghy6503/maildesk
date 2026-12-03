using MailDesk.Core.Accounts;
using MailDesk.Infrastructure.Protocols;
using MailDesk.Infrastructure.Protocols.Imap;
using MailDesk.Infrastructure.Protocols.Smtp;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging.Abstractions;

namespace MailDesk.Infrastructure.Tests.Protocols;

public sealed class MailProtocolServiceCollectionExtensionsTests
{
    [Fact]
    public void Connectors_resolve_as_singletons_with_default_options_when_a_credential_source_is_registered()
    {
        var services = new ServiceCollection();
        services.AddSingleton<Microsoft.Extensions.Logging.ILoggerFactory>(NullLoggerFactory.Instance);
        services.AddSingleton<IMailCredentialSource>(new UnusedCredentialSource());

        services.AddMailProtocols();
        using ServiceProvider provider = services.BuildServiceProvider();

        Assert.Same(provider.GetRequiredService<ImapConnector>(), provider.GetRequiredService<ImapConnector>());
        Assert.Same(provider.GetRequiredService<SmtpConnector>(), provider.GetRequiredService<SmtpConnector>());
        MailConnectionOptions options = provider.GetRequiredService<MailConnectionOptions>();
        Assert.Equal(TimeSpan.FromSeconds(30), options.ConnectTimeout);
        Assert.Equal(TimeSpan.FromSeconds(60), options.CommandTimeout);
        Assert.Equal(TimeSpan.FromMinutes(9), options.IdleRefreshInterval);
        Assert.Equal(TimeSpan.FromSeconds(60), options.IdleDoneTimeout);
        Assert.Null(options.RedirectConnection);
    }

    [Fact]
    public void Registered_options_are_kept()
    {
        var custom = new MailConnectionOptions { IdleRefreshInterval = TimeSpan.FromSeconds(1) };
        var services = new ServiceCollection();
        services.AddSingleton(custom);

        services.AddMailProtocols();

        Assert.Same(custom, services.BuildServiceProvider().GetRequiredService<MailConnectionOptions>());
    }

    private sealed class UnusedCredentialSource : IMailCredentialSource
    {
        public ValueTask<MailCredential> GetAsync(AccountConnectionSettings settings, MailService service, CancellationToken cancellationToken = default) =>
            throw new NotSupportedException();

        public void Reject(AccountConnectionSettings settings, MailService service, MailCredential rejected) => throw new NotSupportedException();
    }
}
