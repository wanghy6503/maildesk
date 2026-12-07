using System.Text;
using MailDesk.Core.LocalArchive;
using MailDesk.Core.Mailbox;

namespace MailDesk.Infrastructure.Tests.LocalArchive;

/// <summary>
/// 匯入 EML 檔：第一次匯入建立本機封存與預設資料夾；每個檔案先驗證，不是郵件、太大、不存在的略過並說明；
/// 原始內容相同的不重複匯入並說明它在哪個資料夾；原始內容與每個部分都寫入內容檔案區，郵件是已讀的而且有摘要。
/// 以及資料夾與帳號名稱的管理。
/// </summary>
public sealed class LocalArchiveServiceTests
{
    [Fact]
    public async Task The_first_import_creates_the_archive_and_stores_the_message_with_its_raw_content_and_parts()
    {
        using var fixture = new ArchiveFixture();
        string raw = Eml.Rich("rich@example.com");
        string path = fixture.File("rich.eml", raw);

        ArchiveImportResult result = await fixture.ImportAsync(path);

        ArchiveImportItemResult item = Assert.Single(result.Items);
        Assert.Equal(("rich.eml", ArchiveImportOutcome.Imported), (item.Name, item.Outcome));
        Assert.NotNull(result.Archive);
        Assert.NotNull(result.Folder);
        Assert.False(result.Cancelled);
        Assert.Equal(
            ("Local archive", "local_archive"),
            fixture.Mail.Query<(string, string)>("SELECT display_name, kind FROM account").Single());
        Assert.Equal("Imported", fixture.Mail.Scalar<string>("SELECT path FROM folder WHERE id = @id", new { id = result.Folder!.Value.Value }));

        (string rawHash, long state, long unread, string? snippet) = fixture.Mail.Query<(string, long, long, string?)>(
            "SELECT raw_content_hash, download_state, is_unread, snippet FROM message").Single();
        Assert.Equal(Encoding.UTF8.GetBytes(raw), fixture.Read(rawHash));
        Assert.Equal(2, state);
        Assert.Equal(0, unread);
        Assert.Equal("HTML version", snippet);
        Assert.Equal(Eml.Png, fixture.Read(fixture.Mail.Scalar<string>("SELECT content_hash FROM message_part WHERE section = '1.2.2'")));
        Assert.Equal(Eml.Pdf, fixture.Read(fixture.Mail.Scalar<string>("SELECT content_hash FROM message_part WHERE section = '2'")));
        Assert.Equal(0, fixture.Mail.Scalar<long>("SELECT count(*) FROM message_part WHERE content_hash IS NULL"));
        Assert.Equal(1, fixture.Mail.Scalar<long>("SELECT has_attachments FROM message"));
        fixture.Mail.AssertConsistent();
    }

    [Fact]
    public async Task A_message_already_in_the_archive_is_not_imported_again_and_its_folder_is_reported()
    {
        using var fixture = new ArchiveFixture();
        string first = fixture.File("first.eml", Eml.Plain("a@example.com"));
        await fixture.ImportAsync(first);
        FolderId other = await fixture.Service.CreateFolderAsync("Projects", ArchiveFixture.Names, TestContext.Current.CancellationToken);
        string copy = fixture.File("copy.eml", Eml.Plain("a@example.com"));

        ArchiveImportResult result = await fixture.Service.ImportAsync([ArchiveImportItem.FromFile(copy)], other, ArchiveFixture.Names, cancellationToken: TestContext.Current.CancellationToken);

        ArchiveImportItemResult item = Assert.Single(result.Items);
        Assert.Equal(("copy.eml", ArchiveImportOutcome.Duplicate, "Imported"), (item.Name, item.Outcome, item.ExistingFolder));
        Assert.NotNull(item.Message);
        Assert.Equal(1, fixture.Mail.Scalar<long>("SELECT count(*) FROM message"));
        Assert.Equal((1, 0, 1), (result.DuplicateCount, result.ImportedCount, result.Items.Count));
    }

    [Fact]
    public async Task Files_that_are_not_mail_too_large_or_missing_are_skipped_with_a_reason()
    {
        using var fixture = new ArchiveFixture();
        string good = fixture.File("good.eml", Eml.Plain("good@example.com"));
        string text = fixture.File("notes.eml", "Shopping list: milk\r\nand bread");
        string large = Path.Combine(fixture.Root, "large.eml");
        await using (var stream = new FileStream(large, FileMode.CreateNew))
        {
            stream.SetLength(50L * 1024 * 1024 + 1);
        }

        ArchiveImportResult result = await fixture.ImportAsync(text, large, Path.Combine(fixture.Root, "missing.eml"), good);

        Assert.Equal(
            [ArchiveImportOutcome.NotMail, ArchiveImportOutcome.TooLarge, ArchiveImportOutcome.NotFound, ArchiveImportOutcome.Imported],
            result.Items.Select(item => item.Outcome));
        Assert.Equal((1, 3), (result.ImportedCount, result.SkippedCount));
        Assert.Equal(1, fixture.Mail.Scalar<long>("SELECT count(*) FROM message"));
    }

    [Fact]
    public async Task Content_already_in_memory_is_imported_into_the_chosen_folder()
    {
        using var fixture = new ArchiveFixture();
        await fixture.ImportAsync(fixture.File("seed.eml", Eml.Plain("seed@example.com")));
        FolderId projects = await fixture.Service.CreateFolderAsync("Projects", ArchiveFixture.Names, TestContext.Current.CancellationToken);

        ArchiveImportResult result = await fixture.Service.ImportAsync(
            [ArchiveImportItem.FromContent("opened.eml", Encoding.UTF8.GetBytes(Eml.Plain("opened@example.com")))],
            projects,
            ArchiveFixture.Names,
            cancellationToken: TestContext.Current.CancellationToken);

        Assert.Equal(projects, result.Folder);
        Assert.Equal(ArchiveImportOutcome.Imported, Assert.Single(result.Items).Outcome);
        Assert.Equal(
            projects.Value,
            fixture.Mail.Scalar<long>("SELECT p.folder_id FROM placement p JOIN message m ON m.id = p.message_id WHERE m.header_message_id = 'opened@example.com'"));
    }

    [Fact]
    public async Task Importing_into_a_folder_of_another_account_is_refused()
    {
        using var fixture = new ArchiveFixture();
        AccountId server = await fixture.Mail.AddAccountAsync();
        FolderId inbox = await fixture.Mail.CollectionAsync(server, "INBOX");

        await Assert.ThrowsAsync<InvalidOperationException>(() => fixture.Service.ImportAsync(
            [ArchiveImportItem.FromContent("a.eml", Encoding.UTF8.GetBytes(Eml.Plain("a@example.com")))],
            inbox,
            ArchiveFixture.Names,
            cancellationToken: TestContext.Current.CancellationToken));
        Assert.Equal(0, fixture.Mail.Scalar<long>("SELECT count(*) FROM message"));
    }

    [Fact]
    public async Task Cancelling_between_files_keeps_the_messages_already_imported()
    {
        using var fixture = new ArchiveFixture();
        using var cancellation = new CancellationTokenSource();
        var progress = new CancelAfter(1, cancellation);
        ArchiveImportItem[] items =
        [
            ArchiveImportItem.FromContent("1.eml", Encoding.UTF8.GetBytes(Eml.Plain("1@example.com"))),
            ArchiveImportItem.FromContent("2.eml", Encoding.UTF8.GetBytes(Eml.Plain("2@example.com"))),
        ];

        ArchiveImportResult result = await fixture.Service.ImportAsync(items, null, ArchiveFixture.Names, progress, cancellation.Token);

        Assert.True(result.Cancelled);
        Assert.Equal("1.eml", Assert.Single(result.Items).Name);
        Assert.Equal(1, fixture.Mail.Scalar<long>("SELECT count(*) FROM message"));
    }

    [Fact]
    public async Task Replies_in_separate_files_are_threaded_together()
    {
        using var fixture = new ArchiveFixture();

        ArchiveImportResult result = await fixture.ImportAsync(
            fixture.File("root.eml", Eml.Plain("root@example.com")),
            fixture.File("reply.eml", Eml.Plain("reply@example.com", subject: "Re: Quarterly report", inReplyTo: "root@example.com")));

        Assert.Equal(result.Items[0].Thread, result.Items[1].Thread);
        Assert.Equal(1, fixture.Mail.Scalar<long>("SELECT count(*) FROM thread"));
    }

    [Fact]
    public async Task Folders_and_the_archive_name_are_managed_through_the_service()
    {
        using var fixture = new ArchiveFixture();

        FolderId projects = await fixture.Service.CreateFolderAsync("Projects", ArchiveFixture.Names, TestContext.Current.CancellationToken);
        AccountId archive = new(fixture.Mail.Scalar<long>("SELECT id FROM account"));
        await fixture.Service.RenameFolderAsync(projects, "Work", TestContext.Current.CancellationToken);
        await fixture.Service.RenameAsync(archive, "Old mail", TestContext.Current.CancellationToken);

        Assert.Equal(["Imported", "Work"], fixture.Mail.Query<string>("SELECT path FROM folder WHERE kind = 'folder' ORDER BY id"));
        Assert.Equal("Old mail", fixture.Mail.Scalar<string>("SELECT display_name FROM account"));
        await fixture.Service.DeleteFolderAsync(projects, TestContext.Current.CancellationToken);
        Assert.Equal(["Imported"], fixture.Mail.Query<string>("SELECT path FROM folder WHERE kind = 'folder'"));
        await Assert.ThrowsAsync<InvalidOperationException>(() => fixture.Service.CreateFolderAsync("imported", ArchiveFixture.Names, TestContext.Current.CancellationToken));
    }

    /// <summary>處理完指定數量的檔案時要求取消。</summary>
    private sealed class CancelAfter(int count, CancellationTokenSource cancellation) : IProgress<int>
    {
        public void Report(int value)
        {
            if (value >= count)
            {
                cancellation.Cancel();
            }
        }
    }
}
