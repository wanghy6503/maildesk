using MailDesk.Core.LocalArchive;
using MailDesk.Core.Mailbox;
using MailDesk.Core.Operations;
using MailDesk.Infrastructure.LocalArchive;
using MailDesk.Infrastructure.Mime;
using MailDesk.Infrastructure.Storage;
using MailDesk.Infrastructure.Sync.Outbound;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Abstractions;

namespace MailDesk.Infrastructure.Tests.LocalArchive;

/// <summary>
/// 本機封存的註冊：匯入、上傳與它的寄出類工作來源、不可回收的內容來源，活動明細只包裝原本的操作日誌活動一次；
/// 郵件儲存還沒註冊時明確拒絕。
/// </summary>
public sealed class LocalArchiveCompositionTests : IDisposable
{
    private readonly ArchiveFixture _fixture = new();

    public void Dispose() => _fixture.Dispose();

    [Fact]
    public async Task The_registration_wraps_the_operation_activity_once_and_adds_the_upload_work_and_the_archive_content()
    {
        var operations = new Operations();
        ServiceCollection services = Services();
        services.AddSingleton<IOperationActivity>(_ => operations);

        services.AddLocalArchive().AddLocalArchive();
        await using (ServiceProvider provider = services.BuildServiceProvider())
        {
            ArchiveUploadActivity activity = Assert.IsType<ArchiveUploadActivity>(provider.GetRequiredService<IOperationActivity>());
            Assert.Single(services, descriptor => descriptor.ServiceType == typeof(IOperationActivity));
            Assert.Same(provider.GetRequiredService<ArchiveUploadWorkSource>(), Assert.Single(provider.GetServices<IOutboundWorkSource>()));
            Assert.Single(provider.GetServices<IContentReferenceSource>().OfType<LocalArchiveContentSource>());
            Assert.IsType<ArchiveUploadService>(provider.GetRequiredService<IArchiveUpload>());
            Assert.IsType<LocalArchiveService>(provider.GetRequiredService<ILocalArchive>());
            Assert.Equal(3, await activity.CountUnfinishedAsync(new AccountId(1), TestContext.Current.CancellationToken));
        }

        // 包裝的活動由容器釋放時一併釋放原本的活動
        Assert.True(operations.Disposed);
    }

    [Fact]
    public void Registering_before_the_mailbox_storage_is_refused() =>
        Assert.Throws<InvalidOperationException>(() => Services().AddLocalArchive());

    private ServiceCollection Services()
    {
        var services = new ServiceCollection();
        services.AddSingleton<ILoggerFactory>(NullLoggerFactory.Instance);
        services.AddSingleton(typeof(ILogger<>), typeof(Logger<>));
        services.AddSingleton<TimeProvider>(_fixture.Mail.Time);
        services.AddSingleton<IStorageReader>(_fixture.Mail.Storage);
        services.AddSingleton<IStorageWriter>(_fixture.Mail.Storage);
        services.AddSingleton(_fixture.Mail.Store);
        services.AddSingleton(_fixture.Content);
        services.AddSingleton(new BodyTextDecoder(NullLogger<BodyTextDecoder>.Instance));
        return services;
    }

    private sealed class Operations : IOperationActivity, IDisposable
    {
        public event EventHandler? Changed
        {
            add { }
            remove { }
        }

        public bool Disposed { get; private set; }

        public ValueTask<IReadOnlyList<ActivityBatch>> GetBatchesAsync(CancellationToken cancellationToken) => ValueTask.FromResult<IReadOnlyList<ActivityBatch>>([]);

        public ValueTask<IReadOnlyList<ActivityBatch>> GetFailedBatchesAsync(ThreadId thread, CancellationToken cancellationToken) => ValueTask.FromResult<IReadOnlyList<ActivityBatch>>([]);

        public ValueTask<int> CountUnfinishedAsync(AccountId account, CancellationToken cancellationToken) => ValueTask.FromResult(3);

        public ValueTask RetryAsync(long batch, CancellationToken cancellationToken) => ValueTask.CompletedTask;

        public ValueTask AbandonAsync(long batch, CancellationToken cancellationToken) => ValueTask.CompletedTask;

        public void Dispose() => Disposed = true;
    }
}
