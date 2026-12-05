using MailDesk.Core.Accounts;
using MailDesk.Infrastructure.Profiles;
using MailDesk.Infrastructure.Sending;
using MailDesk.Infrastructure.Sending.Transport;
using MailDesk.Infrastructure.Storage;
using MailDesk.Infrastructure.Sync;
using MailDesk.Infrastructure.Tests.Storage.Core;
using Microsoft.Data.Sqlite;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;

namespace MailDesk.Infrastructure.Tests.Sending.Transport;

/// <summary>以註冊方法與主機組合 SMTP 寄送：傳輸是產品的實作，工作者登錄為主機服務，主機的啟動與停止會啟動與停止它。</summary>
public sealed class SmtpSendingCompositionTests : IDisposable
{
    private readonly StorageScratch _scratch = new();

    private static CancellationToken Token => TestContext.Current.CancellationToken;

    public void Dispose() => _scratch.Dispose();

    [Fact]
    public async Task The_registered_worker_is_a_hosted_service_that_starts_and_stops_with_the_host()
    {
        HostApplicationBuilder builder = Host.CreateEmptyApplicationBuilder(new HostApplicationBuilderSettings { ApplicationName = "MailDesk.Tests" });
        builder.Services.AddSingleton(ProfileLayout.Resolve(_scratch.Root));
        builder.Services.AddMailboxStorage();
        builder.Services.AddSingleton<IDraftSubmissionParticipant>(new FakeDraftParticipant());
        builder.Services.AddSingleton<IMailCredentialSource>(new UnusedCredentials());
        builder.Services.AddSingleton<IAccountSettingsStore>(new FakeSettingsStore());
        builder.Services.AddSingleton<INetworkAvailability>(new FakeNetwork());
        builder.Services.AddSending();
        builder.Services.AddSmtpSending();
        using IHost host = builder.Build();
        IServiceProvider services = host.Services;
        services.GetRequiredService<MigrationRunner>().Migrate();

        Assert.IsType<SmtpSubmissionTransport>(services.GetRequiredService<ISubmissionTransport>());
        SendingWorker worker = services.GetRequiredService<SendingWorker>();
        Assert.Contains(services.GetServices<IHostedService>(), service => ReferenceEquals(service, worker));

        await host.StartAsync(Token);
        await host.StopAsync(Token);
        SqliteConnection.ClearAllPools();
    }

    /// <summary>沒有寄送時不會連線，所以不會取得憑證。</summary>
    private sealed class UnusedCredentials : IMailCredentialSource
    {
        public ValueTask<MailCredential> GetAsync(AccountConnectionSettings settings, MailService service, CancellationToken cancellationToken = default) =>
            throw new InvalidOperationException("No connection is expected.");

        public void Reject(AccountConnectionSettings settings, MailService service, MailCredential rejected) =>
            throw new InvalidOperationException("No connection is expected.");
    }
}
