using System.Text;
using MailDesk.Core.Content;
using MailDesk.Core.Mailbox;
using MailDesk.Core.Reading;
using MailDesk.Presentation.Preview;
using MailDesk.Presentation.Tests.Mailbox;

namespace MailDesk.Presentation.Tests.Preview;

/// <summary>
/// 附件預覽的 ViewModel：每種類型的呈現、像素與文字的上限、字元集、HTML 以原始碼顯示、不預覽的類型只提供外部開啟、
/// 附件之間的切換，以及暫存檔在切換與關閉後刪除。
/// </summary>
public sealed class AttachmentPreviewViewModelTests : IDisposable
{
    private readonly CultureScope _culture = CultureScope.Chinese();
    private readonly string _root = Path.Combine(Path.GetTempPath(), "MailDesk.Presentation.Tests", $"preview-{Guid.NewGuid():N}");
    private readonly FakeFiles _files;
    private readonly FakeImages _images = new();
    private readonly FakeText _text = new();
    private readonly Dictionary<string, byte[]> _parts = new(StringComparer.Ordinal);
    private readonly List<string> _downloads = [];
    private readonly List<string> _opened = [];

    public AttachmentPreviewViewModelTests() => _files = new FakeFiles(_root);

    public void Dispose()
    {
        _culture.Dispose();
        if (Directory.Exists(_root))
        {
            Directory.Delete(_root, recursive: true);
        }
    }

    [Theory]
    [InlineData("photo.png", "image/png", AttachmentPreviewKind.Image)]
    [InlineData("photo.JPG", "application/octet-stream", AttachmentPreviewKind.Image)]
    [InlineData("scan.tiff", "image/tiff", AttachmentPreviewKind.Image)]
    [InlineData("shot.heic", "image/heic", AttachmentPreviewKind.Image)]
    [InlineData("a.webp", "", AttachmentPreviewKind.Image)]
    [InlineData("report.pdf", "application/pdf", AttachmentPreviewKind.Pdf)]
    [InlineData("noname", "application/pdf", AttachmentPreviewKind.Pdf)]
    [InlineData("notes.txt", "text/plain", AttachmentPreviewKind.Text)]
    [InlineData("data.csv", "text/csv", AttachmentPreviewKind.Text)]
    [InlineData("app.log", "application/octet-stream", AttachmentPreviewKind.Text)]
    [InlineData("data.json", "application/json", AttachmentPreviewKind.Text)]
    [InlineData("feed.xml", "text/xml", AttachmentPreviewKind.Text)]
    [InlineData("README.md", "text/markdown", AttachmentPreviewKind.Text)]
    [InlineData("page.html", "text/html", AttachmentPreviewKind.HtmlSource)]
    [InlineData("page.htm", "application/octet-stream", AttachmentPreviewKind.HtmlSource)]
    [InlineData("x", "text/html; charset=utf-8", AttachmentPreviewKind.HtmlSource)]
    [InlineData("budget.xlsx", "application/vnd.openxmlformats-officedocument.spreadsheetml.sheet", AttachmentPreviewKind.External)]
    [InlineData("memo.docx", "application/vnd.openxmlformats-officedocument.wordprocessingml.document", AttachmentPreviewKind.External)]
    [InlineData("macro.docm", "application/vnd.ms-word.document.macroEnabled.12", AttachmentPreviewKind.External)]
    [InlineData("setup.exe", "application/octet-stream", AttachmentPreviewKind.External)]
    [InlineData("archive.zip", "application/zip", AttachmentPreviewKind.External)]
    public void The_preview_kind_follows_the_declared_type_and_the_extension(string fileName, string contentType, AttachmentPreviewKind expected) =>
        Assert.Equal(expected, AttachmentPreviewKinds.Classify(fileName, contentType));

    [Fact]
    public async Task An_image_is_downloaded_then_decoded_with_the_pixel_limit()
    {
        _parts["2"] = [1, 2, 3];
        AttachmentPreviewViewModel preview = Preview(Item("2", "photo.png", "image/png"));

        await preview.LoadAsync();

        Assert.Equal(AttachmentPreviewState.Image, preview.State);
        Assert.Same(_images.Result.Image, preview.Image);
        Assert.Equal(AttachmentPreviewViewModel.MaxPixels, _images.MaxPixels);
        Assert.Equal(64_000_000, AttachmentPreviewViewModel.MaxPixels);
        Assert.Equal([1, 2, 3], _images.Content);
        Assert.Equal(["2"], _downloads);
        Assert.Null(preview.Notice);
    }

    [Fact]
    public async Task An_image_over_the_pixel_limit_is_not_previewed_and_says_why()
    {
        _parts["2"] = [1];
        _images.Result = new PreviewImage(null, 10_000, 6_401, PreviewImageFailure.TooLarge);
        AttachmentPreviewViewModel preview = Preview(Item("2", "huge.png", "image/png"));

        await preview.LoadAsync();

        Assert.Equal(AttachmentPreviewState.Unavailable, preview.State);
        Assert.Null(preview.Image);
        Assert.Equal("圖片超過 6,400 萬像素，無法預覽。", preview.Notice);
    }

    [Fact]
    public async Task A_pdf_is_shown_only_when_its_content_starts_with_the_pdf_signature()
    {
        _parts["2"] = Encoding.ASCII.GetBytes("%PDF-1.7\n...");
        _parts["3"] = Encoding.UTF8.GetBytes("<html><script>alert(1)</script></html>");
        AttachmentPreviewViewModel preview = Preview(Item("2", "a.pdf", "application/pdf"), Item("3", "fake.pdf", "application/pdf"));

        await preview.LoadAsync();
        Assert.Equal(AttachmentPreviewState.Pdf, preview.State);
        Assert.Equal(_parts["2"], preview.Pdf);

        await preview.NextAsync();
        Assert.Equal(AttachmentPreviewState.Unavailable, preview.State);
        Assert.Null(preview.Pdf);
        Assert.Equal("這個檔案不是有效的 PDF，無法預覽。", preview.Notice);
    }

    [Fact]
    public async Task Text_is_decoded_with_the_declared_charset()
    {
        _parts["2"] = [0xA4, 0xA4, 0xA4, 0xE5];
        _text.Charsets["2"] = "big5";
        AttachmentPreviewViewModel preview = Preview(Item("2", "notes.txt", "text/plain"));

        await preview.LoadAsync();

        Assert.Equal(AttachmentPreviewState.Text, preview.State);
        Assert.Equal("中文", preview.Text);
        Assert.Equal(("2", "big5"), _text.Decoded.Single());
        Assert.Null(preview.Notice);
    }

    [Fact]
    public async Task Text_uses_the_charset_the_attachment_carries_when_the_mail_storage_does_not_know_the_message()
    {
        // 開啟的郵件檔不在郵件儲存中：查詢沒有結果，宣告只能隨附件一起帶進來
        _parts["2"] = [0xA4, 0xA4, 0xA4, 0xE5];
        AttachmentPreviewViewModel preview = Preview(Item("2", "notes.txt", "text/plain") with { Charset = "big5" });

        await preview.LoadAsync();

        Assert.Equal("中文", preview.Text);
        Assert.Equal(("2", "big5"), _text.Decoded.Single());
    }

    [Fact]
    public async Task Text_without_a_declared_charset_uses_the_body_detection_rules()
    {
        _parts["2"] = Encoding.UTF8.GetBytes("沒有宣告字元集的 UTF-8");
        AttachmentPreviewViewModel preview = Preview(Item("2", "notes.txt", "text/plain"));

        await preview.LoadAsync();

        Assert.Equal(("2", (string?)null), _text.Decoded.Single());
        Assert.Equal("沒有宣告字元集的 UTF-8", preview.Text);
    }

    [Fact]
    public async Task Text_over_two_megabytes_shows_only_the_beginning_cut_at_a_character_boundary()
    {
        // 2 MB 之後的位元組落在三位元組 UTF-8 字元的中間
        var builder = new StringBuilder();
        builder.Append('a');
        while (builder.Length < AttachmentPreviewViewModel.MaxTextBytes)
        {
            builder.Append('字');
        }

        byte[] content = Encoding.UTF8.GetBytes(builder.ToString());
        Assert.True(content.Length > AttachmentPreviewViewModel.MaxTextBytes);
        _parts["2"] = content;
        AttachmentPreviewViewModel preview = Preview(Item("2", "big.log", "text/plain"));

        await preview.LoadAsync();

        Assert.Equal(AttachmentPreviewState.Text, preview.State);
        Assert.Equal("檔案超過 2 MB，只顯示前面的部分。", preview.Notice);
        Assert.Equal((AttachmentPreviewViewModel.MaxTextBytes - 1) / 3 * 3 + 1, _text.LastBytes.Length);
        Assert.DoesNotContain('�', preview.Text!);
        Assert.EndsWith("字", preview.Text, StringComparison.Ordinal);
    }

    [Theory]
    [InlineData(new byte[] { 0x61, 0xE5, 0xAD }, 1)]
    [InlineData(new byte[] { 0x61, 0xE5, 0xAD, 0x97 }, 4)]
    [InlineData(new byte[] { 0x61, 0xF0, 0x9F, 0x98 }, 1)]
    [InlineData(new byte[] { 0x61, 0x62 }, 2)]
    [InlineData(new byte[] { 0xFF, 0xFE, 0x61, 0x00, 0x62 }, 4)]
    public void The_text_cut_never_splits_a_character(byte[] content, int expected) =>
        Assert.Equal(expected, AttachmentPreviewViewModel.TextBoundary(content));

    [Fact]
    public async Task An_html_attachment_is_shown_as_its_source_text()
    {
        const string html = "<html><body><script>alert(1)</script><p>內容</p></body></html>";
        _parts["2"] = Encoding.UTF8.GetBytes(html);
        AttachmentPreviewViewModel preview = Preview(Item("2", "page.html", "text/html"));

        await preview.LoadAsync();

        Assert.Equal(AttachmentPreviewState.Text, preview.State);
        Assert.Equal(AttachmentPreviewKind.HtmlSource, preview.Kind);
        Assert.Equal(html, preview.Text);
        Assert.Equal("HTML 附件以原始碼顯示，不會轉譯。", preview.Notice);
    }

    [Fact]
    public async Task An_office_document_is_not_downloaded_or_parsed_and_only_offers_the_default_app()
    {
        _parts["2"] = [0x50, 0x4B, 0x03, 0x04];
        AttachmentPreviewViewModel preview = Preview(Item("2", "budget.xlsx", "application/vnd.openxmlformats-officedocument.spreadsheetml.sheet"));

        await preview.LoadAsync();
        await preview.OpenExternallyAsync();

        Assert.Equal(AttachmentPreviewState.Unavailable, preview.State);
        Assert.Equal("這個類型的檔案無法預覽，可以用預設程式開啟。", preview.Notice);
        Assert.Empty(_downloads);
        Assert.Empty(_files.Created);
        Assert.Equal(["2"], _opened);
    }

    [Fact]
    public async Task A_download_that_needs_a_connection_says_the_attachment_is_not_downloaded()
    {
        AttachmentPreviewViewModel preview = Preview(ContentOutcome.NeedsConnection, Item("2", "notes.txt", "text/plain"));

        await preview.LoadAsync();

        Assert.Equal(AttachmentPreviewState.Unavailable, preview.State);
        Assert.Equal("目前無法連線，附件還沒有下載。", preview.Notice);
    }

    [Fact]
    public async Task Left_and_right_move_between_the_attachments_and_the_previous_temporary_folder_is_deleted()
    {
        _parts["2"] = Encoding.UTF8.GetBytes("一");
        _parts["3"] = Encoding.UTF8.GetBytes("二");
        _parts["4"] = Encoding.UTF8.GetBytes("三");
        AttachmentPreviewViewModel preview = Preview(1, Item("2", "a.txt", "text/plain"), Item("3", "b.txt", "text/plain"), Item("4", "c.txt", "text/plain"));

        await preview.LoadAsync();
        Assert.Equal("b.txt", preview.Title);
        Assert.Equal("2 / 3", preview.Position);
        Assert.True(preview.CanGoPrevious);
        Assert.True(preview.CanGoNext);
        string first = Assert.Single(_files.Created);
        Assert.True(Directory.Exists(first));

        await preview.NextAsync();
        Assert.Equal("三", preview.Text);
        Assert.False(preview.CanGoNext);
        Assert.False(Directory.Exists(first));
        await preview.NextAsync();
        Assert.Equal("c.txt", preview.Title);

        await preview.PreviousAsync();
        await preview.PreviousAsync();
        Assert.Equal("一", preview.Text);
        Assert.False(preview.CanGoPrevious);
        Assert.Equal(["3", "4", "3", "2"], _downloads);
        Assert.Single(_files.Created, Directory.Exists);
    }

    [Fact]
    public async Task Closing_the_preview_deletes_its_temporary_files()
    {
        _parts["2"] = Encoding.UTF8.GetBytes("內容");
        AttachmentPreviewViewModel preview = Preview(Item("2", "a.txt", "text/plain"));
        await preview.LoadAsync();
        string folder = Assert.Single(_files.Created);
        Assert.True(File.Exists(Path.Combine(folder, "attachment")));

        preview.Close();
        await preview.NextAsync();
        await preview.LoadAsync();

        Assert.False(Directory.Exists(folder));
        Assert.Equal(folder, _files.Deleted.Distinct().Single());
        Assert.Null(preview.Text);
        Assert.Single(_files.Created);
    }

    [Fact]
    public async Task Closing_while_downloading_cancels_the_download_and_leaves_no_file()
    {
        var gate = new TaskCompletionSource();
        var preview = new AttachmentPreviewViewModel(
            new AttachmentPreviewRequest(
                new MessageId(7),
                [Item("2", "a.txt", "text/plain")],
                0,
                async (section, stream, progress, token) =>
                {
                    await stream.WriteAsync(new byte[] { 1, 2 }, token);
                    await gate.Task.WaitAsync(token);
                    return ContentOutcome.Completed;
                },
                _ => Task.CompletedTask,
                ShowsJunkMail: false),
            _files,
            _images,
            _text);

        Task load = preview.LoadAsync();
        Assert.Equal(AttachmentPreviewState.Loading, preview.State);
        preview.Close();
        await load;

        Assert.All(_files.Created, folder => Assert.False(Directory.Exists(folder)));
        Assert.Equal(AttachmentPreviewState.Loading, preview.State);
    }

    [Fact]
    public void A_request_without_attachments_is_refused() =>
        Assert.Throws<ArgumentException>(() => Preview());

    private static AttachmentPreviewItem Item(string section, string name, string type) => new(section, name, type, 10);

    private AttachmentPreviewViewModel Preview(params AttachmentPreviewItem[] items) => Preview(0, items);

    private AttachmentPreviewViewModel Preview(int index, params AttachmentPreviewItem[] items) => Preview(ContentOutcome.Completed, index, items);

    private AttachmentPreviewViewModel Preview(ContentOutcome outcome, params AttachmentPreviewItem[] items) => Preview(outcome, 0, items);

    private AttachmentPreviewViewModel Preview(ContentOutcome outcome, int index, params AttachmentPreviewItem[] items) => new(
        new AttachmentPreviewRequest(
            new MessageId(7),
            items,
            index,
            async (section, stream, progress, token) =>
            {
                _downloads.Add(section);
                if (outcome == ContentOutcome.Completed)
                {
                    await stream.WriteAsync(_parts[section], token);
                }

                return outcome;
            },
            section =>
            {
                _opened.Add(section);
                return Task.CompletedTask;
            },
            ShowsJunkMail: false),
        _files,
        _images,
        _text);

    private sealed class FakeFiles(string root) : IPreviewFiles
    {
        public List<string> Created { get; } = [];

        public List<string> Deleted { get; } = [];

        public string CreateFolder()
        {
            string folder = Path.Combine(root, Guid.NewGuid().ToString("N"));
            Directory.CreateDirectory(folder);
            Created.Add(folder);
            return folder;
        }

        public void Delete(string folder)
        {
            Deleted.Add(folder);
            try
            {
                Directory.Delete(folder, recursive: true);
            }
            catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
            {
                // 與產品相同：刪不掉的留給之後再刪
            }
        }
    }

    private sealed class FakeImages : IPreviewImageDecoder
    {
        public PreviewImage Result { get; set; } = new(new object(), 4, 3, null);

        public long MaxPixels { get; private set; }

        public byte[] Content { get; private set; } = [];

        public PreviewImage Decode(string path, long maxPixels)
        {
            MaxPixels = maxPixels;
            Content = File.ReadAllBytes(path);
            return Result;
        }
    }

    /// <summary>以 .NET 的編碼解碼：宣告的字元集，沒有時是 UTF-8；記下每次解碼的部分與字元集。</summary>
    private sealed class FakeText : IAttachmentTextReader
    {
        static FakeText() => Encoding.RegisterProvider(CodePagesEncodingProvider.Instance);

        public Dictionary<string, string> Charsets { get; } = new(StringComparer.Ordinal);

        public List<(string Section, string? Charset)> Decoded { get; } = [];

        public byte[] LastBytes { get; private set; } = [];

        public Task<string?> GetDeclaredCharsetAsync(MessageId message, string section, CancellationToken cancellationToken = default) =>
            Task.FromResult(Charsets.TryGetValue(section, out string? charset) ? charset : null);

        public string Decode(ReadOnlySpan<byte> content, string? declaredCharset, MessageId message, string section)
        {
            Decoded.Add((section, declaredCharset));
            LastBytes = content.ToArray();
            return (declaredCharset is null ? Encoding.UTF8 : Encoding.GetEncoding(declaredCharset)).GetString(content);
        }
    }
}
