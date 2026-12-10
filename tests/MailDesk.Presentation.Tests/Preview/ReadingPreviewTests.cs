using System.Text;
using MailDesk.Core.Content;
using MailDesk.Core.LocalArchive;
using MailDesk.Core.Mailbox;
using MailDesk.Core.Reading;
using MailDesk.Presentation.Feedback;
using MailDesk.Presentation.Mailbox;
using MailDesk.Presentation.Preview;
using MailDesk.Presentation.Reading;
using MailDesk.Presentation.Reading.Files;
using MailDesk.Presentation.Tests.Feedback;
using MailDesk.Presentation.Tests.Mailbox;
using MailDesk.Presentation.Tests.Reading;
using MailDesk.Presentation.Workspace;
using static MailDesk.Presentation.Tests.Workspace.WorkspaceTesting;

namespace MailDesk.Presentation.Tests.Preview;

/// <summary>
/// 附件卡片的「預覽」：同一封郵件的附件依附件列的順序、從按下的那一個開始，內容經由閱讀區的內容服務取得（郵件檔取自檔案），
/// 外部開啟沿用閱讀區的「開啟」（危險副檔名先確認）。
/// </summary>
public sealed class ReadingPreviewTests : IDisposable
{
    private static readonly EmailAddress Alice = new("張郁庭", "yuting@example.com");

    private readonly CultureScope _culture = CultureScope.Chinese();
    private readonly CancellationToken _cancellationToken = TestContext.Current.CancellationToken;
    private readonly WorkspaceContext _workspace = new(Inbox);
    private readonly FakeThreadReader _reader = new();
    private readonly FakeBodySource _bodies = new();
    private readonly FakeAttachmentFiles _files = new();
    private readonly RecordingConfirmationPresenter _confirmations = new();
    private readonly RecordingPreviews _previews = new();
    private readonly ManualTimeProvider _time = new(FixedTimeProvider.Thursday);

    public void Dispose() => _culture.Dispose();

    [Fact]
    public async Task Preview_opens_the_attachments_of_the_message_starting_with_the_pressed_one()
    {
        var content = new FakeContentService { PartContent = [7, 8, 9] };
        ThreadMessage message = Message(11, [Attachment("2", "a.png", "image/png", 10), Attachment("3", "b.pdf", "application/pdf", 20), Attachment("4", "c.txt", "text/plain", 30)]);
        using ThreadListViewModel list = await ListAsync();
        using ReadingViewModel reading = Reading(list, message, content);
        await reading.CurrentLoad;
        reading.AttachmentPreviews = _previews;

        await reading.AttachmentActionAsync(new MessageId(11), "3", ReadingAttachmentAction.Preview, _cancellationToken);

        AttachmentPreviewRequest request = Assert.Single(_previews.Shown);
        Assert.Equal(new MessageId(11), request.Message);
        Assert.Equal(1, request.Index);
        Assert.Equal(
            [("2", "a.png", "image/png", 10L), ("3", "b.pdf", "application/pdf", 20L), ("4", "c.txt", "text/plain", 30L)],
            request.Items.Select(item => (item.Section, item.FileName, item.ContentType, item.Size)));
        Assert.False(request.ShowsJunkMail);

        using var stream = new MemoryStream();
        ContentOutcome outcome = await request.Download("4", stream, new Progress<ContentDownloadProgress>(), _cancellationToken);
        Assert.Equal(ContentOutcome.Completed, outcome);
        Assert.Equal([7, 8, 9], stream.ToArray());
        Assert.Equal([(new MessageId(11), "4")], content.PartRequests);
    }

    [Fact]
    public async Task Opening_from_the_preview_uses_the_reading_area_open_with_the_dangerous_type_confirmation()
    {
        var content = new FakeContentService();
        ThreadMessage message = Message(11, [Attachment("2", "macro.docm", "application/vnd.ms-word.document.macroEnabled.12", 10)]);
        using ThreadListViewModel list = await ListAsync();
        using ReadingViewModel reading = Reading(list, message, content);
        await reading.CurrentLoad;
        reading.AttachmentPreviews = _previews;
        await reading.AttachmentActionAsync(new MessageId(11), "2", ReadingAttachmentAction.Preview, _cancellationToken);

        Task open = Assert.Single(_previews.Shown).OpenExternally("2");

        (ConfirmationDialog dialog, TaskCompletionSource<ConfirmationResult> result) = Assert.Single(_confirmations.Shown);
        Assert.Contains(".docm", dialog.Message, StringComparison.Ordinal);
        result.SetResult(new ConfirmationResult(ConfirmationChoice.Cancel, false));
        await open;
        Assert.Empty(content.PartRequests);
        Assert.Empty(_files.Opened);
    }

    [Fact]
    public async Task Without_a_preview_window_the_action_does_nothing()
    {
        ThreadMessage message = Message(11, [Attachment("2", "a.png", "image/png", 10)]);
        using ThreadListViewModel list = await ListAsync();
        using ReadingViewModel reading = Reading(list, message, new FakeContentService());
        await reading.CurrentLoad;

        await reading.AttachmentActionAsync(new MessageId(11), "2", ReadingAttachmentAction.Preview, _cancellationToken);

        Assert.Empty(_previews.Shown);
    }

    [Fact]
    public async Task An_attachment_of_an_opened_message_file_is_previewed_from_the_file()
    {
        var thread = new ThreadContent(new ThreadId(-1), new AccountId(0), "檔案", [Message(-1, [Attachment("2", "notes.txt", "text/plain", 6) with { Charset = "big5" }])]);
        var file = new MessageFile
        {
            Name = "a.eml",
            Raw = Encoding.ASCII.GetBytes("Subject: x\r\n\r\nbody"),
            Thread = thread,
            Bodies = [new BodyText("1", BodyTextFormat.PlainText, "內文")],
            InlineParts = [],
            Parts = new Dictionary<string, ReadOnlyMemory<byte>> { ["2"] = Encoding.UTF8.GetBytes("附件") },
        };
        var source = new MessageFileReading(file);
        using ThreadListViewModel list = await ListAsync();
        using var reading = new ReadingViewModel(
            _workspace,
            list,
            source,
            new FakeDirectory(),
            source,
            new FakeRenderer(),
            source,
            new MessageFileRemoteContent(),
            new ConfirmationService(_confirmations),
            _files,
            _time,
            new InlineSynchronizationContext(),
            source,
            thread.Id);
        await reading.CurrentLoad;
        reading.AttachmentPreviews = _previews;

        await reading.AttachmentActionAsync(new MessageId(-1), "2", ReadingAttachmentAction.Preview, _cancellationToken);

        AttachmentPreviewRequest request = Assert.Single(_previews.Shown);
        using var stream = new MemoryStream();
        Assert.Equal(ContentOutcome.Completed, await request.Download("2", stream, new Progress<ContentDownloadProgress>(), _cancellationToken));
        Assert.Equal("附件", Encoding.UTF8.GetString(stream.ToArray()));

        // 郵件檔不在郵件儲存中：附件宣告的字元集隨預覽的項目一起帶過去
        Assert.Equal("big5", Assert.Single(request.Items).Charset);
    }

    private static AttachmentInfo Attachment(string section, string name, string type, long size) =>
        new(name, size, type) { Section = section };

    private static ThreadMessage Message(long id, IReadOnlyList<AttachmentInfo> attachments) => new(
        new MessageId(id),
        Alice,
        [new EmailAddress(null, "me@example.com")],
        [],
        FixedTimeProvider.Thursday,
        IsUnread: false,
        IsDraft: false,
        attachments,
        BodyAvailability.Available);

    private async Task<ThreadListViewModel> ListAsync()
    {
        var source = new FakeThreadSource { Data = _ => Mail.Threads(1) };
        var list = new ThreadListViewModel(_workspace, source, new FakeDirectory(), Mail.NoSync(), _time, new InlineSynchronizationContext());
        await list.ActivateAsync(_cancellationToken);
        return list;
    }

    private ReadingViewModel Reading(ThreadListViewModel list, ThreadMessage message, IMessageContentService content)
    {
        _reader.Threads[T(1)] = new ThreadContent(T(1), Mail.Work, "附件", [message]);
        _bodies.Available(message.Id.Value);
        return new ReadingViewModel(
            _workspace,
            list,
            _reader,
            new FakeDirectory(),
            _bodies,
            new FakeRenderer(),
            new FakeWatcher(),
            new FakeRemoteContent(),
            new ConfirmationService(_confirmations),
            _files,
            _time,
            new InlineSynchronizationContext(),
            content,
            T(1));
    }

    private sealed class RecordingPreviews : IAttachmentPreviews
    {
        public List<AttachmentPreviewRequest> Shown { get; } = [];

        public void Show(AttachmentPreviewRequest request) => Shown.Add(request);
    }
}
