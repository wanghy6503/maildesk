using MailDesk.Core.Compose;
using MailDesk.Core.Compose.Drafts;
using MailDesk.Core.Content;
using MailDesk.Core.Mailbox;
using MailDesk.Infrastructure.Compose;
using MailDesk.Infrastructure.Profiles;
using MailDesk.Infrastructure.Sending;
using MailDesk.Infrastructure.Storage;
using MailDesk.Infrastructure.Storage.Drafts;
using MailDesk.Infrastructure.Storage.Mail;
using MailDesk.Infrastructure.Tests.Storage.Core;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;

namespace MailDesk.Infrastructure.Tests.Compose;

/// <summary>
/// 以註冊方法與主機組合草稿的元件：介面的服務、寄送的參與者與附件的內容參照來源都是同一套儲存，
/// 經由真正的寫入者建立的新信出現在討論串內容中、帶有草稿的識別碼。
/// </summary>
public sealed class ComposeCompositionTests : IDisposable
{
    private readonly StorageScratch _scratch = new();

    private static CancellationToken Token => TestContext.Current.CancellationToken;

    public void Dispose() => _scratch.Dispose();

    [Fact]
    public async Task The_registered_draft_service_writes_through_the_storage_writer()
    {
        HostApplicationBuilder builder = Host.CreateEmptyApplicationBuilder(new HostApplicationBuilderSettings { ApplicationName = "MailDesk.Tests" });
        builder.Services.AddSingleton(ProfileLayout.Resolve(_scratch.Root));
        builder.Services.AddMailboxStorage();

        // 內容的下載需要同步的元件；這裡只確認註冊，不會用到它
        builder.Services.AddSingleton<IMessageContentService>(new UnusedContentService());
        builder.Services.AddCompose();
        using IHost host = builder.Build();
        IServiceProvider services = host.Services;
        services.GetRequiredService<MigrationRunner>().Migrate();

        DraftStore store = services.GetRequiredService<DraftStore>();
        Assert.Same(store, services.GetRequiredService<IDraftSubmissionParticipant>());
        Assert.Same(services.GetRequiredService<DraftService>(), services.GetRequiredService<IDraftService>());
        Assert.Contains(services.GetServices<IContentReferenceSource>(), source => source is DraftAttachmentContentSource { IsEvictable: false });

        MailStore mail = services.GetRequiredService<MailStore>();
        await services.GetRequiredService<IStorageWriter>().ExecuteAsync(
            WritePriority.Interactive,
            ChangeOrigin.LocalAction,
            t =>
            {
                AccountId account = mail.AddAccount(t, new NewAccount("me@example.com", "Me", AccountProvider.Imap));
                mail.UpsertCollection(t, account, CollectionKind.Folder, "Drafts", "/", CollectionRole.Drafts);
            },
            Token);

        IDraftService drafts = services.GetRequiredService<IDraftService>();
        DraftCreateResult created = await drafts.CreateAsync(new DraftCreateRequest(DraftKind.New, DraftFormat.Html), Token);
        DraftEditState state = (await drafts.GetAsync(created.Draft!.Value, Token))!;

        ThreadContent content = (await services.GetRequiredService<IThreadReader>().GetThreadAsync(state.Thread!.Value, Token))!;
        ThreadMessage local = Assert.Single(content.Messages);
        Assert.Equal((state.LocalMessage, created.Draft, true), (local.Id, local.Draft, local.IsDraft));
        Assert.Empty(await drafts.RecoverAfterCrashAsync(Token));
        await services.GetRequiredService<DraftAttachmentWorker>().WhenIdleAsync();
    }

    private sealed class UnusedContentService : IMessageContentService
    {
        public Task<IReadOnlyList<MessageContentResult>> RequestBodiesAsync(BodyRequest request, CancellationToken cancellationToken = default) =>
            throw new NotSupportedException();

        public Task<ContentOutcome> DownloadPartAsync(MessageId message, string section, Stream destination, IProgress<ContentDownloadProgress>? progress = null, CancellationToken cancellationToken = default) =>
            throw new NotSupportedException();

        public Task<RawExportResult> ExportRawAsync(MessageId message, Stream destination, IProgress<ContentDownloadProgress>? progress = null, CancellationToken cancellationToken = default) =>
            throw new NotSupportedException();
    }
}
