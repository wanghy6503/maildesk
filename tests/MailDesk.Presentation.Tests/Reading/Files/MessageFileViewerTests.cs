using System.Text;
using MailDesk.Core.Content;
using MailDesk.Core.LocalArchive;
using MailDesk.Core.Mailbox;
using MailDesk.Core.Reading;
using MailDesk.Presentation.Feedback;
using MailDesk.Presentation.RawMessage;
using MailDesk.Presentation.Reading.Files;
using MailDesk.Presentation.Tests.Feedback;
using MailDesk.Presentation.Tests.Mailbox;
using MailDesk.Presentation.Tests.Reading.Safety;

namespace MailDesk.Presentation.Tests.Reading.Files;

/// <summary>
/// 開啟電腦上的郵件檔：成功時開啟獨立閱讀視窗，不存在、太大、不是郵件、無法讀取時以通知列說明；
/// 視窗的來源全部取自記憶體；寄件者的放行只在這個視窗有效；視窗的匯入、另存與檢視原始內容。
/// </summary>
public sealed class MessageFileViewerTests : IDisposable
{
    private static readonly byte[] Raw = Encoding.ASCII.GetBytes("From: alice@example.com\r\nSubject: Hello\r\n\r\nBody\r\n");

    private readonly CultureScope _culture = CultureScope.Chinese();
    private readonly FakeFiles _files = new();
    private readonly FakeWindows _windows = new();
    private readonly NotificationBarService _notifications = new(new RecordingAnnouncer());

    private static CancellationToken Token => TestContext.Current.CancellationToken;

    public void Dispose() => _culture.Dispose();

    [Theory]
    [InlineData(MessageFileProblem.NotFound, "找不到郵件檔")]
    [InlineData(MessageFileProblem.TooLarge, "郵件檔太大")]
    [InlineData(MessageFileProblem.NotMail, "不是郵件檔")]
    [InlineData(MessageFileProblem.Unreadable, "無法讀取郵件檔")]
    public async Task A_file_that_cannot_be_opened_is_explained_in_the_notification_bar(MessageFileProblem problem, string title)
    {
        _files.Result = new MessageFileResult(null, problem);
        var viewer = new MessageFileViewer(_files, _windows, _notifications);

        Assert.False(await viewer.OpenAsync(@"C:\mail\message.eml", Token));

        Notification shown = Assert.Single(_notifications.Items);
        Assert.Equal((MessageFileViewer.ProblemNotificationId, title, NotificationSeverity.Warning), (shown.Id, shown.Title, shown.Severity));
        Assert.Empty(_windows.Shown);
        Assert.Equal([@"C:\mail\message.eml"], _files.Opened);
    }

    [Fact]
    public async Task An_opened_file_is_shown_in_its_own_window_and_replaces_an_earlier_problem()
    {
        var viewer = new MessageFileViewer(_files, _windows, _notifications);
        _files.Result = new MessageFileResult(null, MessageFileProblem.NotMail);
        await viewer.OpenAsync(@"C:\mail\other.txt", Token);
        MessageFile file = File();
        _files.Result = new MessageFileResult(file, null);

        Assert.True(await viewer.OpenAsync(@"C:\mail\message.eml", Token));

        Assert.Same(file, Assert.Single(_windows.Shown));
        Assert.Empty(_notifications.Items);
    }

    [Fact]
    public async Task The_window_reads_everything_from_memory_and_nothing_else_exists()
    {
        MessageFile file = File();
        var reading = new MessageFileReading(file);

        Assert.Same(file.Thread, await reading.GetThreadAsync(file.Thread.Id, Token));
        Assert.Null(await reading.GetThreadAsync(new ThreadId(1), Token));
        BodyReadResult bodies = await reading.ReadBodiesAsync(file.Message, Token);
        Assert.Equal((BodyReadState.Available, "Body"), (bodies.State, Assert.Single(bodies.Bodies).Text));
        Assert.Equal(BodyReadState.NotFound, (await reading.ReadBodiesAsync(new MessageId(1), Token)).State);
        Assert.Equal(ContentOutcome.Completed, Assert.Single(await reading.RequestBodiesAsync(new BodyRequest([file.Message]), Token)).Outcome);

        using var part = new MemoryStream();
        Assert.Equal(ContentOutcome.Completed, await reading.DownloadPartAsync(file.Message, "2", part, cancellationToken: Token));
        Assert.Equal([1, 2, 3], part.ToArray());
        Assert.Equal(ContentOutcome.NotFound, await reading.DownloadPartAsync(file.Message, "9", Stream.Null, cancellationToken: Token));

        using var raw = new MemoryStream();
        Assert.Equal(ContentOutcome.Completed, (await reading.ExportRawAsync(file.Message, raw, cancellationToken: Token)).Outcome);
        Assert.Equal(Raw, raw.ToArray());
        Assert.Equal(new MessageBody(file.Message, "Body", MessageBodyFormat.PlainText), await reading.GetBodyAsync(file.Message, Token));
    }

    [Fact]
    public void A_sender_allowed_in_the_window_is_only_allowed_there_and_nothing_is_allowed_at_first()
    {
        var first = new MessageFileRemoteContent();
        var second = new MessageFileRemoteContent();

        Assert.False(first.Allows("alice@example.com"));
        first.Allow(" Alice@Example.com ");

        Assert.True(first.Allows("alice@example.com"));
        Assert.False(second.Allows("alice@example.com"));
        Assert.False(first.Allows(null));
    }

    [Fact]
    public async Task Save_as_writes_the_raw_content_unchanged_and_view_raw_opens_it_as_plain_text()
    {
        var attachments = new FakeAttachmentFiles { SaveFile = @"C:\saved\message.eml" };
        var raws = new RawWindows();
        ToastService toasts = FeedbackTest.Create(() => new ToastService(new FakeTime(), new RecordingAnnouncer()));
        MessageFile file = File();
        var actions = new MessageFileActions(file, archive: null, attachments, raws, toasts, new RecordingTextClipboard(), exception => throw exception);

        await actions.SaveAsAsync();
        actions.ViewRaw();
        await raws.Shown[0].LoadAsync(Token);

        Assert.Equal(["message.eml"], attachments.SuggestedNames);
        Assert.Equal(@"C:\saved\message.eml", attachments.Written[0].Name);
        Assert.Equal(Raw, attachments.Written[0].Content);
        Assert.Equal("已另存郵件檔。", toasts.CurrentToast?.Message);
        Assert.Equal((RawMessageState.Complete, Encoding.ASCII.GetString(Raw), "原始郵件：Hello"), (raws.Shown[0].State, raws.Shown[0].Text, raws.Shown[0].Title));
        Assert.False(actions.CanImport);
    }

    [Theory]
    [InlineData(ArchiveImportOutcome.Imported, "已匯入到本機封存。")]
    [InlineData(ArchiveImportOutcome.Duplicate, "本機封存中已經有這封郵件，在「匯入」。")]
    [InlineData(ArchiveImportOutcome.NotMail, "無法匯入這封郵件。")]
    public async Task Import_adds_the_raw_content_to_the_local_archive_and_explains_the_result(ArchiveImportOutcome outcome, string toast)
    {
        var archive = new FakeArchive { Outcome = outcome };
        ToastService toasts = FeedbackTest.Create(() => new ToastService(new FakeTime(), new RecordingAnnouncer()));
        var actions = new MessageFileActions(File(), archive, new FakeAttachmentFiles(), new RawWindows(), toasts, null, exception => throw exception);

        await actions.ImportAsync();

        ArchiveImportItem item = Assert.Single(archive.Items);
        Assert.Equal("message.eml", item.Name);
        Assert.Equal(Raw, item.Content!.Value.ToArray());
        Assert.Null(archive.Destination);
        Assert.Equal(new LocalArchiveNames("本機封存", "匯入的郵件"), archive.Names);
        Assert.Equal(toast, toasts.CurrentToast?.Message);
    }

    internal static MessageFile File() => new()
    {
        Name = "message.eml",
        Raw = Raw,
        Thread = new ThreadContent(new ThreadId(-5), new AccountId(0), "Hello", [
            new ThreadMessage(new MessageId(-5), new EmailAddress(null, "alice@example.com"), [], [], new DateTimeOffset(2026, 12, 1, 0, 0, 0, TimeSpan.Zero), false, false, [], BodyAvailability.Available),
        ]),
        Bodies = [new BodyText("1", BodyTextFormat.PlainText, "Body")],
        InlineParts = [],
        Parts = new Dictionary<string, ReadOnlyMemory<byte>> { ["1"] = Encoding.ASCII.GetBytes("Body\r\n"), ["2"] = new byte[] { 1, 2, 3 } },
    };

    private sealed class FakeFiles : IMessageFiles
    {
        public MessageFileResult Result { get; set; } = new(null, MessageFileProblem.NotFound);

        public List<string> Opened { get; } = [];

        public Task<MessageFileResult> OpenAsync(string path, CancellationToken cancellationToken = default)
        {
            Opened.Add(path);
            return Task.FromResult(Result);
        }

        public MessageFileRendering RenderingFor(MessageFile file) => throw new NotSupportedException();
    }

    private sealed class FakeWindows : IMessageFileWindows
    {
        public List<MessageFile> Shown { get; } = [];

        public void Show(MessageFile file) => Shown.Add(file);
    }

    private sealed class RawWindows : IRawMessageWindows
    {
        public List<RawMessageViewModel> Shown { get; } = [];

        public void Show(RawMessageViewModel viewModel) => Shown.Add(viewModel);
    }

    private sealed class FakeArchive : ILocalArchive
    {
        public ArchiveImportOutcome Outcome { get; set; }

        public List<ArchiveImportItem> Items { get; } = [];

        public FolderId? Destination { get; private set; }

        public LocalArchiveNames? Names { get; private set; }

        public Task<ArchiveImportResult> ImportAsync(IReadOnlyList<ArchiveImportItem> items, FolderId? destination, LocalArchiveNames names, IProgress<int>? progress = null, CancellationToken cancellationToken = default)
        {
            Items.AddRange(items);
            Destination = destination;
            Names = names;
            return Task.FromResult(new ArchiveImportResult(new AccountId(9), new FolderId(91), [new ArchiveImportItemResult(items[0].Name, Outcome) { ExistingFolder = Outcome == ArchiveImportOutcome.Duplicate ? "匯入" : null }], false));
        }

        public Task<FolderId> CreateFolderAsync(string name, LocalArchiveNames names, CancellationToken cancellationToken = default) => throw new NotSupportedException();

        public Task RenameFolderAsync(FolderId folder, string name, CancellationToken cancellationToken = default) => throw new NotSupportedException();

        public Task DeleteFolderAsync(FolderId folder, CancellationToken cancellationToken = default) => throw new NotSupportedException();

        public Task RenameAsync(AccountId archive, string name, CancellationToken cancellationToken = default) => throw new NotSupportedException();
    }
}
