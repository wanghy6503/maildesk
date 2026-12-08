using MailDesk.Core.Accounts;
using MailDesk.Core.Calendar;
using MailDesk.Core.Content;
using MailDesk.Core.Invites;
using MailDesk.Core.Mailbox;
using MailDesk.Core.Settings;
using MailDesk.Infrastructure.Calendar.Expansion;
using MailDesk.Infrastructure.Calendar.Sync;
using MailDesk.Infrastructure.Compose;
using MailDesk.Infrastructure.Invites;
using MailDesk.Infrastructure.Mime.Composing;
using MailDesk.Infrastructure.Profiles;
using MailDesk.Infrastructure.Sending;
using MailDesk.Infrastructure.Sending.Freezing;
using MailDesk.Infrastructure.Storage;
using MailDesk.Infrastructure.Storage.Identities;
using Microsoft.Data.Sqlite;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;

namespace MailDesk.Integration.Tests.Invites;

/// <summary>
/// 邀請與行事曆以桌面程式的註冊方法組合（邀請先登錄、行事曆的同步與展開之後登錄）時，邀請服務取得行事曆的部分：
/// 行事曆的寫入改變時，邀請卡片收到通知。少了行事曆的服務時，邀請服務照常建立、沒有行事曆的部分。
/// </summary>
public sealed class InviteCalendarCompositionTests : IDisposable
{
    private readonly string _root = Path.Combine(Path.GetTempPath(), "maildesk-invite-composition", Guid.NewGuid().ToString("N"));

    private static CancellationToken Token => TestContext.Current.CancellationToken;

    public void Dispose()
    {
        SqliteConnection.ClearAllPools();
        try
        {
            Directory.Delete(_root, recursive: true);
        }
        catch (IOException)
        {
            // 防毒或索引服務暫時開著檔案時留給系統清理暫存目錄
        }
    }

    [Fact]
    public async Task Invites_registered_before_calendar_sync_and_expansion_still_get_the_calendar_part()
    {
        using IHost host = Build(withCalendar: true);
        IMessageInvites invites = host.Services.GetRequiredService<IMessageInvites>();
        int changes = 0;
        invites.CalendarChanged += (_, _) => Interlocked.Increment(ref changes);

        // 放棄一個不存在的寫入也會通知寫入改變
        await host.Services.GetRequiredService<ICalendarWrites>().DiscardAsync(new CalendarChangeId(1), Token);

        Assert.True(changes > 0);
    }

    [Fact]
    public void Without_calendar_services_the_invites_are_built_without_a_calendar_part()
    {
        using IHost host = Build(withCalendar: false);

        Assert.IsType<StorageMessageInvites>(host.Services.GetRequiredService<IMessageInvites>());
        Assert.Null(host.Services.GetService<ICalendarWrites>());
    }

    private IHost Build(bool withCalendar)
    {
        HostApplicationBuilder builder = Host.CreateEmptyApplicationBuilder(new HostApplicationBuilderSettings { ApplicationName = "MailDesk.Tests" });
        builder.Services.AddSingleton(ProfileLayout.Resolve(_root));
        builder.Services.AddMailboxStorage();
        builder.Services.AddSingleton<IMessageContentService, NoContent>();
        builder.Services.AddIdentityDirectory();
        builder.Services.AddCompose();
        builder.Services.AddMessageAssembly();
        builder.Services.AddSending();
        builder.Services.AddSendFreezing();
        builder.Services.AddInvites();
        builder.Services.AddSingleton<ISettingsStore, MemorySettings>();
        if (withCalendar)
        {
            builder.Services.AddSingleton<IAccountSettingsStore, UnusedAccountSettings>();
            builder.Services.AddSingleton<ISecretStore, UnusedSecrets>();
            builder.Services.AddCalendarSync();
            builder.Services.AddCalendarExpansion();
        }

        IHost host = builder.Build();
        host.Services.GetRequiredService<MigrationRunner>().Migrate();
        return host;
    }

    private sealed class MemorySettings : ISettingsStore
    {
        private readonly Dictionary<string, object?> _sections = [];

        public SettingsRecovery? Recovery => null;

        public T Read<T>(string section, T defaultValue) => _sections.TryGetValue(section, out object? value) && value is T typed ? typed : defaultValue;

        public void Write<T>(string section, T value) => _sections[section] = value;
    }

    private sealed class UnusedAccountSettings : IAccountSettingsStore
    {
        public Task<AccountSettingsReadResult> ReadAsync(AccountId account, CancellationToken cancellationToken = default) => throw new NotSupportedException();

        public Task<bool> WriteAsync(AccountId account, AccountConnectionSettings settings, CancellationToken cancellationToken = default) => throw new NotSupportedException();

        public Task<IReadOnlySet<SecretId>> ListSecretsAsync(AccountId account, CancellationToken cancellationToken = default) => throw new NotSupportedException();
    }

    private sealed class UnusedSecrets : ISecretStore
    {
        public SecretId Create(string value) => throw new NotSupportedException();

        public SecretReadResult Read(SecretId id) => throw new NotSupportedException();

        public void Replace(SecretId id, string value) => throw new NotSupportedException();

        public void Delete(SecretId id) => throw new NotSupportedException();
    }

    private sealed class NoContent : IMessageContentService
    {
        public Task<IReadOnlyList<MessageContentResult>> RequestBodiesAsync(BodyRequest request, CancellationToken cancellationToken = default) =>
            Task.FromResult<IReadOnlyList<MessageContentResult>>([]);

        public Task<ContentOutcome> DownloadPartAsync(MessageId message, string section, Stream destination, IProgress<ContentDownloadProgress>? progress = null, CancellationToken cancellationToken = default) =>
            Task.FromResult(ContentOutcome.NeedsConnection);

        public Task<RawExportResult> ExportRawAsync(MessageId message, Stream destination, IProgress<ContentDownloadProgress>? progress = null, CancellationToken cancellationToken = default) =>
            Task.FromResult(new RawExportResult(ContentOutcome.NeedsConnection, []));
    }
}
