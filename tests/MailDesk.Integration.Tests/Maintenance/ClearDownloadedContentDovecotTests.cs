using MailDesk.Core.Content;
using MailDesk.Core.Mailbox;
using MailDesk.Core.Maintenance;
using MailDesk.Core.Reading;
using MailDesk.Infrastructure.Downloads;
using MailDesk.Infrastructure.Maintenance;
using MailDesk.Infrastructure.Mime;
using MailDesk.Infrastructure.Storage.Mail;
using MailDesk.Infrastructure.Storage.Reading;
using MailDesk.Integration.Tests.Downloads;
using MailDesk.Integration.Tests.MailKit;
using MailDesk.Integration.Tests.Mime;
using MailDesk.Integration.Tests.Sync;
using MailDesk.ProtocolTesting.Messages;
using Microsoft.Extensions.Logging.Abstractions;

namespace MailDesk.Integration.Tests.Maintenance;

/// <summary>
/// 清除已下載的郵件內容之後重新開信：內文標回未下載，閱讀時讀到「尚未下載」而向真實的 IMAP 伺服器重新下載，下載後內文與原本相同。
/// 清除本身不送出任何命令。
/// </summary>
[Collection(nameof(ProcessWideMimeSettings))]
public sealed class ClearDownloadedContentDovecotTests(DovecotFixture fixture)
{
    private readonly CancellationToken _cancellationToken = TestContext.Current.CancellationToken;

    [Fact]
    public async Task After_clearing_the_downloaded_content_opening_the_message_downloads_its_body_again_from_the_server()
    {
        const string Text = "清除之後重新下載的內文。";
        await using SyncHarness harness = await SyncHarness.CreateAsync(fixture);
        await harness.Account.SeedAsync("INBOX", [new TestMessageBuilder(1).WithTextBody(Text).Build()], _cancellationToken);
        harness.StartActor();
        await harness.WaitForSyncedAsync();
        MessageId message = await DownloadIntegration.MessageAsync(harness, "seed-1@example.com");
        MessageContentDownloader downloader = DownloadIntegration.Downloader(harness);
        var bodies = new StorageBodySource(harness.Reader, harness.Writer, harness.Store, harness.Content, new BodyTextDecoder(NullLogger<BodyTextDecoder>.Instance), NullLogger<StorageBodySource>.Instance);
        Assert.Equal(ContentOutcome.Completed, Assert.Single(await downloader.RequestBodiesAsync(new BodyRequest([message]), _cancellationToken)).Outcome);
        Assert.Equal(BodyReadState.Available, (await bodies.ReadBodiesAsync(message, _cancellationToken)).State);
        int fetchesBefore = BodyFetches(harness);
        int commandsBefore = harness.Commands().Count;

        var maintenance = new StorageMaintenanceService(
            Path.Combine(harness.Root, "mail.db"),
            Path.Combine(harness.Root, "content"),
            harness.Reader,
            harness.Writer,
            harness.Store,
            harness.Content,
            [new MessagePartContentSource(), new RawMessageContentSource()],
            ai: null,
            NullLogger<StorageMaintenanceService>.Instance);
        CacheClearResult cleared = await maintenance.ClearAsync(CacheKind.DownloadedMail, _cancellationToken);

        Assert.Equal(1, cleared.RemovedEntries);
        Assert.Equal(0, await DownloadIntegration.DownloadStateAsync(harness, message));
        Assert.Equal(commandsBefore, harness.Commands().Count);
        Assert.Equal(BodyReadState.NotDownloaded, (await bodies.ReadBodiesAsync(message, _cancellationToken)).State);

        // 閱讀區讀到尚未下載時請求下載：再次從伺服器抓取內文
        Assert.Equal(ContentOutcome.Completed, Assert.Single(await downloader.RequestBodiesAsync(new BodyRequest([message]), _cancellationToken)).Outcome);
        BodyReadResult again = await bodies.ReadBodiesAsync(message, _cancellationToken);

        Assert.Equal(BodyReadState.Available, again.State);
        Assert.Equal(Text, Assert.Single(again.Bodies).Text.TrimEnd());
        Assert.True(BodyFetches(harness) > fetchesBefore, "The body was not fetched from the server again.");
        harness.AssertOnlyReadCommands();
    }

    private static int BodyFetches(SyncHarness harness) =>
        harness.Commands().Count(command => command.Contains("BODY.PEEK[1]", StringComparison.Ordinal) || command.Contains("BODY.PEEK[TEXT]", StringComparison.Ordinal));
}
