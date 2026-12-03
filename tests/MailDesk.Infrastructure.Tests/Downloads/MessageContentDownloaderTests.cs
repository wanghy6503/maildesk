using System.Text;
using MailDesk.Core.Accounts;
using MailDesk.Core.Content;
using MailDesk.Core.Mailbox;
using MailDesk.Infrastructure.Downloads;
using MailDesk.Infrastructure.Storage;
using MailDesk.Infrastructure.Storage.Mail;
using MailDesk.Infrastructure.Storage.Search;
using MailDesk.Infrastructure.Sync;

namespace MailDesk.Infrastructure.Tests.Downloads;

/// <summary>
/// 按需的下載：內容依傳輸編碼解碼後寫入內容檔案區、下載完整性與摘要與全文索引、副本的選擇與換副本、需要連線與帳號沒有在同步、
/// 取消時不留下暫存檔、進度、被顯示的郵件最先、互動優先於預抓、匯出原始郵件與離線時列出尚未下載的部分。
/// </summary>
public sealed class MessageContentDownloaderTests
{
    private static CancellationToken Token => TestContext.Current.CancellationToken;

    [Fact]
    public async Task Base64_and_quoted_printable_parts_are_stored_as_their_decoded_bytes_and_attachments_wait_until_requested()
    {
        await using DownloadFixture fixture = await DownloadFixture.CreateAsync();
        FakePart body = FakePart.Text("1.1", "Café menu: soupe à l'oignon = 9 €");
        FakePart inline = FakePart.Bytes("1.2", PartRole.Inline, 300_000, seed: 1, "image/png");
        FakePart attachment = FakePart.Bytes("2", PartRole.Attachment, 700_000, seed: 2);
        MessageId message = await fixture.AddAsync([body, inline, attachment]);
        Assert.NotEqual(body.Content, body.Encoded);
        Assert.NotEqual(inline.Content, inline.Encoded);

        IReadOnlyList<MessageContentResult> results = await fixture.Downloader.RequestBodiesAsync(new BodyRequest([message]), Token);

        Assert.Equal([new MessageContentResult(message, ContentOutcome.Completed)], results);
        Assert.Equal(body.Content, await fixture.PartContentAsync(message, "1.1"));
        Assert.Equal(inline.Content, await fixture.PartContentAsync(message, "1.2"));
        Assert.Null(await fixture.PartContentAsync(message, "2"));
        Assert.Equal(1, await fixture.DownloadStateAsync(message));
        Assert.Equal(
            [body.Content.Length, inline.Content.Length],
            await fixture.QueryAsync<long>("SELECT size FROM message_part WHERE message_id = @Id AND content_hash IS NOT NULL ORDER BY section", new { Id = message.Value }));

        using var saved = new MemoryStream();
        Assert.Equal(ContentOutcome.Completed, await fixture.Downloader.DownloadPartAsync(message, "2", saved, cancellationToken: Token));
        Assert.Equal(attachment.Content, saved.ToArray());
        Assert.Equal(attachment.Content, await fixture.PartContentAsync(message, "2"));
        Assert.Equal(1, await fixture.DownloadStateAsync(message));
        Assert.Equal(["FETCH 1 BODY.PEEK[1.1]", "FETCH 1 BODY.PEEK[1.2]", "FETCH 1 BODY.PEEK[2]"], fixture.Server.Fetches);
        Assert.DoesNotContain(fixture.ContentFiles(), file => file.StartsWith("tmp", StringComparison.Ordinal));
    }

    [Theory]
    [InlineData("big5", "會議改到下午三點，地點不變。")]
    [InlineData("gb18030", "会议改到下午三点，地点不变。")]
    [InlineData("x-gbk", "会议改到下午三点，地点不变。")]
    public async Task Legacy_chinese_bodies_get_the_right_snippet_and_are_indexed(string charset, string text)
    {
        await using DownloadFixture fixture = await DownloadFixture.CreateAsync();
        FakePart body = FakePart.Text("1", text, charset, transferEncoding: "base64");
        MessageId message = await fixture.AddAsync([body]);
        Assert.NotEqual(text, Encoding.UTF8.GetString(body.Content));

        await fixture.Downloader.RequestBodiesAsync(new BodyRequest([message]), Token);

        Assert.Equal(text, await fixture.SnippetAsync(message));
        IReadOnlyList<MessageId> found = await fixture.Reader.ReadAsync((c, t) => SearchQuery.FindMessages(c, t, text[..4], 10), Token);
        Assert.Equal([message], found);
    }

    [Fact]
    public async Task The_snippet_comes_from_html_text_and_waits_until_every_body_part_is_downloaded()
    {
        await using DownloadFixture fixture = await DownloadFixture.CreateAsync();
        FakePart html = new("1", "text/html", PartRole.Body, Encoding.UTF8.GetBytes("<html><head><title>標題</title><style>p{}</style></head><body><p>請在<b>週五</b>前&nbsp;回覆</p></body></html>"))
        {
            Charset = "utf-8",
            TransferEncoding = "quoted-printable",
        };
        FakePart second = FakePart.Text("2", "第二段", transferEncoding: null) with { Size = MessageContentDownloader.PrefetchBodyLimit + 1 };
        MessageId message = await fixture.AddAsync([html, second]);

        // 預抓不下載過大的第二個內文部分：內文還不完整，摘要不變
        await fixture.Downloader.PrefetchAsync([message], Token);
        Assert.Equal(["1"], await fixture.DownloadedSectionsAsync(message));
        Assert.Null(await fixture.SnippetAsync(message));
        Assert.Equal(0, await fixture.DownloadStateAsync(message));

        await fixture.Downloader.RequestBodiesAsync(new BodyRequest([message]), Token);
        Assert.Equal("請在週五前 回覆 第二段", await fixture.SnippetAsync(message));
        Assert.Equal(1, await fixture.DownloadStateAsync(message));
    }

    [Fact]
    public async Task The_inbox_copy_is_tried_first_then_other_folders_then_junk_and_trash_and_unusable_copies_are_skipped()
    {
        await using DownloadFixture fixture = await DownloadFixture.CreateAsync();
        FakePart body = FakePart.Text("1", "hello");
        MessageId message = await fixture.AddAsync([body], copies: [("Trash", 4), ("Junk", 3), ("Archive", 2), ("INBOX", 1)]);

        // 收件匣的郵件已被刪除、封存資料夾的世代改變：換到垃圾郵件，垃圾桶不再嘗試
        fixture.Server.Remove("INBOX", 1);
        fixture.Server.SetValidity("Archive", 7);
        await fixture.Downloader.RequestBodiesAsync(new BodyRequest([message]), Token);

        Assert.Equal(
            ["EXAMINE INBOX", "FETCH 1 BODY.PEEK[1]", "EXAMINE Archive", "EXAMINE Junk", "FETCH 3 BODY.PEEK[1]"],
            fixture.Server.Transcript);
        Assert.Equal(body.Content, await fixture.PartContentAsync(message, "1"));
    }

    [Fact]
    public async Task A_missing_folder_moves_on_to_the_next_copy_and_when_no_copy_works_nothing_is_written()
    {
        await using DownloadFixture fixture = await DownloadFixture.CreateAsync();
        MessageId message = await fixture.AddAsync([FakePart.Text("1", "hello")], copies: [("Archive", 2), ("INBOX", 1)]);
        fixture.Server.RemoveFolder("INBOX");
        fixture.Server.Remove("Archive", 2);

        IReadOnlyList<MessageContentResult> results = await fixture.Downloader.RequestBodiesAsync(new BodyRequest([message]), Token);

        Assert.Equal(ContentOutcome.NotOnServer, Assert.Single(results).Outcome);
        Assert.Equal(["EXAMINE INBOX", "EXAMINE Archive", "FETCH 2 BODY.PEEK[1]"], fixture.Server.Transcript);
        Assert.Empty(await fixture.DownloadedSectionsAsync(message));
        Assert.Equal(0, await fixture.DownloadStateAsync(message));
        Assert.Empty(fixture.ContentFiles());
    }

    [Fact]
    public async Task An_orphan_has_no_copy_to_download_from_and_an_unknown_message_or_part_is_not_found()
    {
        await using DownloadFixture fixture = await DownloadFixture.CreateAsync();
        MessageId message = await fixture.AddAsync([FakePart.Text("1", "hello")]);
        await fixture.Writer.ExecuteAsync(WritePriority.Sync, ChangeOrigin.Sync, t => fixture.Store.RemovePlacement(t, fixture.Folder("INBOX"), 1, 1), Token);

        Assert.Equal(ContentOutcome.NotOnServer, Assert.Single(await fixture.Downloader.RequestBodiesAsync(new BodyRequest([message]), Token)).Outcome);
        Assert.Equal(ContentOutcome.NotFound, Assert.Single(await fixture.Downloader.RequestBodiesAsync(new BodyRequest([new MessageId(message.Value + 1)]), Token)).Outcome);
        Assert.Equal(ContentOutcome.NotFound, await fixture.Downloader.DownloadPartAsync(message, "9", Stream.Null, cancellationToken: Token));
        Assert.Empty(fixture.Server.Transcript);
    }

    [Fact]
    public async Task Offline_is_reported_as_needing_a_connection_and_a_stopped_sync_actor_as_not_syncing()
    {
        await using DownloadFixture fixture = await DownloadFixture.CreateAsync();
        MessageId message = await fixture.AddAsync([FakePart.Text("1", "hello")]);

        fixture.Gateway.Mode = GatewayMode.Offline;
        Assert.Equal(ContentOutcome.NeedsConnection, Assert.Single(await fixture.Downloader.RequestBodiesAsync(new BodyRequest([message]), Token)).Outcome);
        fixture.Gateway.Mode = GatewayMode.Unavailable;
        Assert.Equal(ContentOutcome.AccountNotSyncing, Assert.Single(await fixture.Downloader.RequestBodiesAsync(new BodyRequest([message]), Token)).Outcome);
        Assert.Equal(0, await fixture.DownloadStateAsync(message));

        fixture.Gateway.Mode = GatewayMode.Online;
        Assert.Equal(ContentOutcome.Completed, Assert.Single(await fixture.Downloader.RequestBodiesAsync(new BodyRequest([message]), Token)).Outcome);
        Assert.Equal(1, await fixture.DownloadStateAsync(message));
    }

    [Theory]
    [InlineData(MailErrorReason.CredentialRejected, ContentOutcome.AccountError)]
    [InlineData(MailErrorReason.AuthorizationRevoked, ContentOutcome.AccountError)]
    [InlineData(MailErrorReason.CertificateUntrusted, ContentOutcome.AccountError)]
    [InlineData(MailErrorReason.AccessBlocked, ContentOutcome.AccountError)]
    [InlineData(MailErrorReason.ServerUnavailable, ContentOutcome.AccountError)]
    [InlineData(MailErrorReason.TooManyConnections, ContentOutcome.AccountError)]
    [InlineData(MailErrorReason.Unreachable, ContentOutcome.NeedsConnection)]
    public async Task An_account_level_connection_error_is_reported_for_the_whole_request_after_a_single_attempt(MailErrorReason reason, ContentOutcome expected)
    {
        await using DownloadFixture fixture = await DownloadFixture.CreateAsync();
        MessageId[] messages = [await fixture.AddAsync([FakePart.Text("1", "a")]), await fixture.AddAsync([FakePart.Text("1", "b")]), await fixture.AddAsync([FakePart.Text("1", "c")])];
        fixture.Gateway.ConnectionFailure = reason;

        IReadOnlyList<MessageContentResult> interactive = await fixture.Downloader.RequestBodiesAsync(new BodyRequest(messages), Token);
        Assert.All(interactive, result => Assert.Equal(expected, result.Outcome));
        Assert.Equal(1, fixture.Gateway.ConnectionAttempts);

        IReadOnlyList<MessageContentResult> prefetched = await fixture.Downloader.PrefetchAsync(messages, Token);
        Assert.All(prefetched, result => Assert.Equal(expected, result.Outcome));
        Assert.Equal(2, fixture.Gateway.ConnectionAttempts);
        Assert.Empty(fixture.Server.Transcript);
    }

    [Fact]
    public async Task A_server_failure_on_one_message_does_not_stop_the_others()
    {
        await using DownloadFixture fixture = await DownloadFixture.CreateAsync();
        MessageId broken = await fixture.AddAsync([FakePart.Text("1", "broken")]);
        MessageId fine = await fixture.AddAsync([FakePart.Text("1", "fine")]);
        fixture.Server.AfterChunk = (section, offset, ct) => fixture.Server.Fetches.Count == 1
            ? Task.FromException(new MailErrorException(new MailError(MailErrorReason.ServerFailure, "UID FETCH NO [SERVERBUG]")))
            : Task.CompletedTask;

        IReadOnlyList<MessageContentResult> results = await fixture.Downloader.PrefetchAsync([broken, fine], Token);

        Assert.Equal([ContentOutcome.Failed, ContentOutcome.Completed], results.Select(r => r.Outcome));
    }

    [Fact]
    public async Task Cancelling_a_download_in_progress_leaves_no_temporary_file_and_writes_nothing()
    {
        await using DownloadFixture fixture = await DownloadFixture.CreateAsync();
        MessageId message = await fixture.AddAsync([FakePart.Text("1", "hello"), FakePart.Bytes("2", PartRole.Attachment, 3 * 1024 * 1024, seed: 3)]);
        using var cancel = CancellationTokenSource.CreateLinkedTokenSource(Token);
        var firstChunk = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        fixture.Server.AfterChunk = async (section, offset, ct) =>
        {
            firstChunk.TrySetResult();
            await Task.Delay(Timeout.Infinite, ct);
        };

        Task<ContentOutcome> download = fixture.Downloader.DownloadPartAsync(message, "2", Stream.Null, cancellationToken: cancel.Token);
        await firstChunk.Task.WaitAsync(Token);
        await WaitUntilAsync(() => fixture.ContentFiles().Any(file => file.StartsWith("tmp", StringComparison.Ordinal)));
        await cancel.CancelAsync();

        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => download);
        Assert.Empty(fixture.ContentFiles());
        Assert.Empty(await fixture.DownloadedSectionsAsync(message));
    }

    [Fact]
    public async Task Progress_is_reported_after_every_megabyte_up_to_the_whole_part()
    {
        await using DownloadFixture fixture = await DownloadFixture.CreateAsync();
        FakePart attachment = FakePart.Bytes("2", PartRole.Attachment, 2_500_000, seed: 4);
        MessageId message = await fixture.AddAsync([FakePart.Text("1", "hello"), attachment]);
        var reports = new List<ContentDownloadProgress>();

        using var saved = new MemoryStream();
        await fixture.Downloader.DownloadPartAsync(message, "2", saved, new Recorder(reports), Token);

        long encoded = attachment.Encoded.Length;
        long?[] totals = [.. reports.Select(r => r.EstimatedTotal).Distinct()];
        Assert.Equal([1L << 20, 2L << 20, 3L << 20, encoded], reports.Select(r => r.BytesReceived));
        Assert.Equal([attachment.Content.Length * 4L / 3], totals);
        Assert.Equal(attachment.Content, saved.ToArray());
    }

    [Fact]
    public async Task The_displayed_message_is_downloaded_first_and_the_rest_in_the_requested_order()
    {
        await using DownloadFixture fixture = await DownloadFixture.CreateAsync();
        MessageId first = await fixture.AddAsync([FakePart.Text("1", "first")]);
        MessageId second = await fixture.AddAsync([FakePart.Text("1", "second")]);
        MessageId shown = await fixture.AddAsync([FakePart.Text("1", "shown")]);

        IReadOnlyList<MessageContentResult> results = await fixture.Downloader.RequestBodiesAsync(new BodyRequest([first, second, shown], shown), Token);

        Assert.Equal([shown, first, second], results.Select(r => r.Message));
        Assert.Equal(["FETCH 3 BODY.PEEK[1]", "FETCH 1 BODY.PEEK[1]", "FETCH 2 BODY.PEEK[1]"], fixture.Server.Fetches);
    }

    [Fact]
    public async Task Interactive_requests_run_before_queued_prefetch_work()
    {
        await using DownloadFixture fixture = await DownloadFixture.CreateAsync();
        MessageId[] prefetched = [await fixture.AddAsync([FakePart.Text("1", "a")]), await fixture.AddAsync([FakePart.Text("1", "b")]), await fixture.AddAsync([FakePart.Text("1", "c")])];
        MessageId opened = await fixture.AddAsync([FakePart.Text("1", "opened")]);

        // 預抓一封完成才排入下一封，所以互動的請求最多等一封預抓
        fixture.Gateway.Hold();
        Task<IReadOnlyList<MessageContentResult>> prefetch = fixture.Downloader.PrefetchAsync(prefetched, Token);
        await WaitUntilAsync(() => fixture.Gateway.Queued == 1);
        Task<IReadOnlyList<MessageContentResult>> interactive = fixture.Downloader.RequestBodiesAsync(new BodyRequest([opened]), Token);
        await WaitUntilAsync(() => fixture.Gateway.Queued == 2);
        fixture.Gateway.Release();
        await Task.WhenAll(prefetch, interactive);

        Assert.Equal([DownloadPriority.Interactive, DownloadPriority.Prefetch, DownloadPriority.Prefetch, DownloadPriority.Prefetch], fixture.Gateway.Executed);
        Assert.Equal(["FETCH 4 BODY.PEEK[1]", "FETCH 1 BODY.PEEK[1]", "FETCH 2 BODY.PEEK[1]", "FETCH 3 BODY.PEEK[1]"], fixture.Server.Fetches);
    }

    [Fact]
    public async Task Exporting_downloads_the_raw_message_undecoded_and_makes_it_complete()
    {
        await using DownloadFixture fixture = await DownloadFixture.CreateAsync();
        FakePart[] parts = [FakePart.Text("1", "hello"), FakePart.Bytes("2", PartRole.Attachment, 100_000, seed: 5)];
        MessageId message = await fixture.AddAsync(parts);
        await fixture.Downloader.RequestBodiesAsync(new BodyRequest([message]), Token);

        using var exported = new MemoryStream();
        RawExportResult result = await fixture.Downloader.ExportRawAsync(message, exported, cancellationToken: Token);

        Assert.Equal(ContentOutcome.Completed, result.Outcome);
        Assert.Empty(result.MissingParts);
        Assert.Equal(DownloadFixture.Raw(1, parts), exported.ToArray());
        Assert.Equal(2, await fixture.DownloadStateAsync(message));

        // 已經完整的郵件再次匯出不再下載
        int fetches = fixture.Server.Fetches.Count;
        using var again = new MemoryStream();
        await fixture.Downloader.ExportRawAsync(message, again, cancellationToken: Token);
        Assert.Equal(exported.ToArray(), again.ToArray());
        Assert.Equal(fetches, fixture.Server.Fetches.Count);
    }

    [Fact]
    public async Task Exporting_while_offline_reports_needing_a_connection_and_lists_the_parts_not_yet_downloaded()
    {
        await using DownloadFixture fixture = await DownloadFixture.CreateAsync();
        FakePart attachment = FakePart.Bytes("2", PartRole.Attachment, 100_000, seed: 6) with { FileName = "report.pdf", ContentType = "application/pdf" };
        MessageId message = await fixture.AddAsync([FakePart.Text("1", "hello"), attachment]);
        await fixture.Downloader.RequestBodiesAsync(new BodyRequest([message]), Token);
        fixture.Gateway.Mode = GatewayMode.Offline;

        using var exported = new MemoryStream();
        RawExportResult result = await fixture.Downloader.ExportRawAsync(message, exported, cancellationToken: Token);

        Assert.Equal(ContentOutcome.NeedsConnection, result.Outcome);
        Assert.Equal([new MissingPart("2", ContentPartKind.Attachment, "application/pdf", "report.pdf", 100_000)], result.MissingParts);
        Assert.Equal(0, exported.Length);
        Assert.Equal(1, await fixture.DownloadStateAsync(message));
    }

    [Fact]
    public async Task A_content_file_deleted_from_disk_is_downloaded_again_when_the_part_is_opened()
    {
        await using DownloadFixture fixture = await DownloadFixture.CreateAsync();
        FakePart attachment = FakePart.Bytes("2", PartRole.Attachment, 10_000, seed: 7);
        MessageId message = await fixture.AddAsync([FakePart.Text("1", "hello"), attachment]);
        await fixture.Downloader.DownloadPartAsync(message, "2", Stream.Null, cancellationToken: Token);
        string hash = (await fixture.QueryAsync<string>("SELECT content_hash FROM message_part WHERE message_id = @Id AND section = '2'", new { Id = message.Value })).Single();
        File.Delete(Path.Combine(fixture.ContentDirectory, hash[..2], hash));

        using var saved = new MemoryStream();
        Assert.Equal(ContentOutcome.Completed, await fixture.Downloader.DownloadPartAsync(message, "2", saved, cancellationToken: Token));

        Assert.Equal(attachment.Content, saved.ToArray());
        Assert.Equal(2, fixture.Server.Fetches.Count(f => f == "FETCH 1 BODY.PEEK[2]"));
    }

    private static async Task WaitUntilAsync(Func<bool> condition)
    {
        DateTime deadline = DateTime.UtcNow + TimeSpan.FromSeconds(30);
        while (!condition())
        {
            Assert.True(DateTime.UtcNow < deadline, "Timed out waiting for the condition.");
            await Task.Delay(10, Token);
        }
    }

    /// <summary>同步記錄進度（<see cref="Progress{T}"/> 會把回報排到其他執行緒）。</summary>
    private sealed class Recorder(List<ContentDownloadProgress> reports) : IProgress<ContentDownloadProgress>
    {
        public void Report(ContentDownloadProgress value)
        {
            lock (reports)
            {
                reports.Add(value);
            }
        }
    }
}
