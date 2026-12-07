using System.Text;
using Dapper;
using MailDesk.Core.Content;
using MailDesk.Core.LocalArchive;
using MailDesk.Core.Mailbox;
using MailDesk.Infrastructure.Export;
using MailDesk.Infrastructure.Storage;
using MailDesk.Infrastructure.Storage.Content;
using MailDesk.Infrastructure.Storage.Mail;
using MailDesk.Infrastructure.Tests.Downloads;
using Microsoft.Extensions.Logging.Abstractions;

namespace MailDesk.Infrastructure.Tests.Export;

/// <summary>
/// 匯出原始郵件：與原件逐位元組相同、尚未下載時先下載、離線時不匯出並說明、取消與失敗時不留下寫到一半的檔案；
/// 資料夾匯出為 EML 檔（檔名衝突加序號、無法下載的略過並計數）或 mboxrd（<c>From </c> 行的跳脫）。
/// </summary>
public sealed class MessageExportTests : IAsyncDisposable
{
    private readonly string _output = Path.Combine(Path.GetTempPath(), "maildesk-tests", Guid.NewGuid().ToString("N"));
    private DownloadFixture? _fixture;

    public MessageExportTests() => Directory.CreateDirectory(_output);

    private static CancellationToken Token => TestContext.Current.CancellationToken;

    public async ValueTask DisposeAsync()
    {
        if (_fixture is not null)
        {
            await _fixture.DisposeAsync();
        }

        try
        {
            Directory.Delete(_output, recursive: true);
        }
        catch (IOException)
        {
            // 防毒或索引服務暫時開著檔案時留給系統清理暫存目錄
        }
    }

    [Fact]
    public async Task A_message_without_its_raw_content_is_downloaded_first_and_exported_byte_for_byte()
    {
        DownloadFixture fixture = await FixtureAsync();
        FakePart[] parts = [FakePart.Text("1", "Hello")];
        MessageId message = await fixture.AddAsync(parts);
        string path = Path.Combine(_output, "message.eml");

        RawExportResult result = await Export(fixture).ExportMessageAsync(message, path, Token);

        Assert.Equal(ContentOutcome.Completed, result.Outcome);
        Assert.Equal(DownloadFixture.Raw(1, parts), await File.ReadAllBytesAsync(path, Token));
        Assert.Equal(2, await fixture.DownloadStateAsync(message));
        Assert.Equal(["message.eml"], Names());
    }

    [Fact]
    public async Task Offline_without_the_raw_content_nothing_is_written_and_the_reason_is_returned()
    {
        DownloadFixture fixture = await FixtureAsync();
        MessageId message = await fixture.AddAsync([FakePart.Text("1", "Hello")]);
        fixture.Gateway.Mode = GatewayMode.Offline;

        RawExportResult result = await Export(fixture).ExportMessageAsync(message, Path.Combine(_output, "message.eml"), Token);

        Assert.Equal(ContentOutcome.NeedsConnection, result.Outcome);
        Assert.Equal("1", Assert.Single(result.MissingParts).Section);
        Assert.Empty(Names());
    }

    [Fact]
    public async Task An_existing_file_is_replaced_only_by_a_complete_export()
    {
        DownloadFixture fixture = await FixtureAsync();
        FakePart[] parts = [FakePart.Text("1", "Hello")];
        MessageId message = await fixture.AddAsync(parts);
        string path = Path.Combine(_output, "message.eml");
        await File.WriteAllTextAsync(path, "previous", Token);
        fixture.Gateway.Mode = GatewayMode.Offline;

        await Export(fixture).ExportMessageAsync(message, path, Token);
        Assert.Equal("previous", await File.ReadAllTextAsync(path, Token));

        fixture.Gateway.Mode = GatewayMode.Online;
        await Export(fixture).ExportMessageAsync(message, path, Token);
        Assert.Equal(DownloadFixture.Raw(1, parts), await File.ReadAllBytesAsync(path, Token));
        Assert.Equal(["message.eml"], Names());
    }

    [Fact]
    public async Task An_archived_message_is_exported_from_its_original_file_without_contacting_any_server()
    {
        DownloadFixture fixture = await FixtureAsync();
        byte[] original = Encoding.UTF8.GetBytes("From: alice@example.com\r\nSubject: Archived\r\n\r\nKept exactly as it was.\r\n");
        (MessageId archived, _) = await ArchiveAsync(fixture, original);
        string path = Path.Combine(_output, "archived.eml");

        RawExportResult result = await Export(fixture).ExportMessageAsync(archived, path, Token);

        Assert.Equal(ContentOutcome.Completed, result.Outcome);
        Assert.Equal(original, await File.ReadAllBytesAsync(path, Token));
        Assert.Equal(0, fixture.Gateway.ConnectionAttempts);
    }

    [Fact]
    public async Task Cancelling_while_the_raw_content_is_downloading_leaves_no_partial_file()
    {
        DownloadFixture fixture = await FixtureAsync();
        MessageId message = await fixture.AddAsync([FakePart.Text("1", "Hello"), FakePart.Bytes("2", PartRole.Attachment, 3 * FakeMailServer.ChunkSize, seed: 1)]);
        using var cancellation = CancellationTokenSource.CreateLinkedTokenSource(Token);
        fixture.Server.AfterChunk = (_, _, _) =>
        {
            cancellation.Cancel();
            return Task.CompletedTask;
        };

        await Assert.ThrowsAnyAsync<OperationCanceledException>(
            () => Export(fixture).ExportMessageAsync(message, Path.Combine(_output, "message.eml"), cancellation.Token));

        Assert.Empty(Names());
    }

    [Fact]
    public async Task A_folder_is_exported_as_eml_files_skipping_and_counting_messages_that_cannot_be_downloaded()
    {
        DownloadFixture fixture = await FixtureAsync();
        FakePart[] third = [FakePart.Text("1", "Three")];
        MessageId first = await fixture.AddAsync([FakePart.Text("1", "One")], received: DownloadFixture.Now.AddMinutes(1));
        await fixture.AddAsync([FakePart.Text("1", "Two")], received: DownloadFixture.Now.AddMinutes(2));
        await fixture.AddAsync(third, received: DownloadFixture.Now.AddMinutes(3));
        await fixture.Downloader.ExportRawAsync(first, Stream.Null, cancellationToken: Token);
        await File.WriteAllTextAsync(Path.Combine(_output, "Message 2.eml"), "someone else's file", Token);
        fixture.Gateway.Mode = GatewayMode.Offline;
        var progress = new List<FolderExportProgress>();

        FolderExportResult offline = await Export(fixture).ExportFolderAsync(
            fixture.Folder("INBOX"), FolderExportFormat.EmlFiles, _output, "Mail", new Recorder(progress), Token);

        Assert.Equal((1, 2, false), (offline.Exported, offline.Skipped, offline.Cancelled));
        Assert.Equal([Path.Combine(_output, "Message 1.eml")], offline.Files);
        Assert.Equal([new FolderExportProgress(1, 3), new FolderExportProgress(2, 3), new FolderExportProgress(3, 3)], progress);
        Assert.Equal(["Message 1.eml", "Message 2.eml"], Names());

        fixture.Gateway.Mode = GatewayMode.Online;
        FolderExportResult online = await Export(fixture).ExportFolderAsync(
            fixture.Folder("INBOX"), FolderExportFormat.EmlFiles, _output, "Mail", null, Token);

        Assert.Equal((3, 0, false), (online.Exported, online.Skipped, online.Cancelled));
        Assert.Equal(["Message 1 (2).eml", "Message 1.eml", "Message 2 (2).eml", "Message 2.eml", "Message 3.eml"], Names());
        Assert.Equal("someone else's file", await File.ReadAllTextAsync(Path.Combine(_output, "Message 2.eml"), Token));
        Assert.Equal(DownloadFixture.Raw(3, third), await File.ReadAllBytesAsync(Path.Combine(_output, "Message 3.eml"), Token));
    }

    [Fact]
    public async Task Messages_with_the_same_subject_get_numbered_names_and_an_empty_subject_uses_the_fallback()
    {
        DownloadFixture fixture = await FixtureAsync();
        byte[][] originals =
        [
            Encoding.UTF8.GetBytes("Subject: Same\r\n\r\nfirst\r\n"),
            Encoding.UTF8.GetBytes("Subject: Same\r\n\r\nsecond\r\n"),
            Encoding.UTF8.GetBytes("\r\nthird\r\n"),
        ];
        (_, FolderId folder) = await ArchiveAsync(fixture, originals[0], subject: "Same");
        await ArchiveAsync(fixture, originals[1], subject: "Same");
        await ArchiveAsync(fixture, originals[2], subject: string.Empty);

        FolderExportResult result = await Export(fixture).ExportFolderAsync(folder, FolderExportFormat.EmlFiles, _output, "Mail", null, Token);

        Assert.Equal(3, result.Exported);
        Assert.Equal(["Same.eml", "Same (2).eml", "Mail.eml"], result.Files.Select(file => Path.GetFileName(file)));
        Assert.Equal(originals, await Task.WhenAll(result.Files.Select(file => File.ReadAllBytesAsync(file, Token))));
    }

    [Fact]
    public async Task A_folder_is_exported_as_mboxrd_with_from_lines_quoted()
    {
        DownloadFixture fixture = await FixtureAsync();
        byte[] first = Encoding.UTF8.GetBytes("From: alice@example.com\r\nSubject: One\r\n\r\nFrom the start\r\n>From quoted\r\nFromage\r\n");
        byte[] second = Encoding.UTF8.GetBytes("Subject: Two\r\n\r\nno newline at the end");
        (_, FolderId folder) = await ArchiveAsync(fixture, first, from: "alice@example.com");
        await ArchiveAsync(fixture, second);
        string path = Path.Combine(_output, "archive.mbox");

        FolderExportResult result = await Export(fixture).ExportFolderAsync(folder, FolderExportFormat.Mbox, path, "Mail", null, Token);

        Assert.Equal((2, 0, false), (result.Exported, result.Skipped, result.Cancelled));
        Assert.Equal([path], result.Files);
        Assert.Equal(
            "From alice@example.com Tue Dec  1 00:00:00 2026\r\nFrom: alice@example.com\r\nSubject: One\r\n\r\n>From the start\r\n>>From quoted\r\nFromage\r\n\r\n"
            + "From MAILER-DAEMON Tue Dec  1 00:00:00 2026\r\nSubject: Two\r\n\r\nno newline at the end\r\n\r\n",
            await File.ReadAllTextAsync(path, Token));
        Assert.Equal(["archive.mbox"], Names());
    }

    [Fact]
    public async Task Cancelling_an_mbox_export_leaves_no_file_and_cancelling_eml_files_keeps_only_complete_ones()
    {
        DownloadFixture fixture = await FixtureAsync();
        await fixture.AddAsync([FakePart.Text("1", "One")], received: DownloadFixture.Now.AddMinutes(1));
        await fixture.AddAsync([FakePart.Text("1", "Two")], received: DownloadFixture.Now.AddMinutes(2));

        using (var cancellation = CancellationTokenSource.CreateLinkedTokenSource(Token))
        {
            FolderExportResult mbox = await Export(fixture).ExportFolderAsync(
                fixture.Folder("INBOX"), FolderExportFormat.Mbox, Path.Combine(_output, "inbox.mbox"), "Mail", new CancelAfter(1, cancellation), cancellation.Token);

            Assert.True(mbox.Cancelled);
            Assert.Empty(mbox.Files);
            Assert.Empty(Names());
        }

        using (var cancellation = CancellationTokenSource.CreateLinkedTokenSource(Token))
        {
            FolderExportResult files = await Export(fixture).ExportFolderAsync(
                fixture.Folder("INBOX"), FolderExportFormat.EmlFiles, _output, "Mail", new CancelAfter(1, cancellation), cancellation.Token);

            Assert.True(files.Cancelled);
            Assert.Equal(1, files.Exported);
            Assert.Equal(["Message 1.eml"], Names());
        }
    }

    private async Task<DownloadFixture> FixtureAsync() => _fixture = await DownloadFixture.CreateAsync();

    private static MessageExport Export(DownloadFixture fixture) =>
        new(fixture.Reader, fixture.Downloader, NullLogger<MessageExport>.Instance);

    /// <summary>輸出資料夾中的檔名（含暫存檔），依序數排序。</summary>
    private string[] Names() => [.. Directory.GetFiles(_output).Select(file => Path.GetFileName(file)).Order(StringComparer.Ordinal)];

    /// <summary>以匯入的方式把原始內容放進本機封存的第一個資料夾：原始內容寫入內容檔案區、郵件寫入資料庫。</summary>
    private static async Task<(MessageId Message, FolderId Folder)> ArchiveAsync(DownloadFixture fixture, byte[] raw, string subject = "Archived", string? from = null)
    {
        StoredContent stored = await fixture.Content.WriteAsync(raw, Token);
        return await fixture.Writer.ExecuteAsync(
            WritePriority.Interactive,
            ChangeOrigin.LocalAction,
            transaction =>
            {
                LocalArchiveAccount archive = fixture.Store.EnsureLocalArchive(transaction, "Archive", "Imported");
                var folder = new FolderId(archive.Folder?.Value ?? transaction.Connection.ExecuteScalar<long>(
                    "SELECT min(id) FROM folder WHERE account_id = @Account AND kind = 'folder'", new { Account = archive.Account.Value }, transaction.Transaction));
                var message = new IncomingMessage
                {
                    Subject = subject,
                    Addresses = new MessageAddresses { From = from is null ? [] : [new EmailAddress(null, from)] },
                    Date = DownloadFixture.Now,
                    ReceivedAt = DownloadFixture.Now,
                    Size = raw.Length,
                };
                return (fixture.Store.WriteArchiveMessage(transaction, folder, message, stored.Hash.Value, PlacementFlagSet.Seen).Message, folder);
            },
            Token);
    }

    private sealed class Recorder(List<FolderExportProgress> progress) : IProgress<FolderExportProgress>
    {
        public void Report(FolderExportProgress value) => progress.Add(value);
    }

    /// <summary>處理完指定數量的郵件時要求取消。</summary>
    private sealed class CancelAfter(int processed, CancellationTokenSource cancellation) : IProgress<FolderExportProgress>
    {
        public void Report(FolderExportProgress value)
        {
            if (value.Processed >= processed)
            {
                cancellation.Cancel();
            }
        }
    }
}
