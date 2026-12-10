using MailDesk.Core.Conversion;
using MailDesk.Core.Mailbox;
using MailDesk.Core.Reading;
using MailDesk.Presentation.Commands;
using MailDesk.Presentation.Feedback;
using MailDesk.Presentation.Mailbox;
using MailDesk.Presentation.Printing;
using MailDesk.Presentation.Reading;
using MailDesk.Presentation.Tests.Feedback;
using MailDesk.Presentation.Tests.Mailbox;
using MailDesk.Presentation.Tests.Reading;
using MailDesk.Presentation.Workspace;
using static MailDesk.Presentation.Tests.Workspace.WorkspaceTesting;

namespace MailDesk.Presentation.Tests.Printing;

/// <summary>
/// 閱讀區的列印：取用閱讀區目前的框架內容（不重新產生），單封、整串與 Ctrl+P 的作用對象，另存 PDF 的流程，以及結果的通知。
/// </summary>
public sealed class ReadingPrintingTests : IDisposable
{
    private static readonly EmailAddress Me = new("林雨晴", "me@example.com");
    private static readonly EmailAddress Alice = new("張郁庭", "yuting@example.com");

    private readonly CultureScope _culture = CultureScope.Chinese();
    private readonly CancellationToken _cancellationToken = TestContext.Current.CancellationToken;
    private readonly WorkspaceContext _workspace = new(Inbox);
    private readonly FakeThreadSource _source = new();
    private readonly FakeDirectory _directory = new();
    private readonly FakeThreadReader _reader = new();
    private readonly FakeBodySource _bodies = new();
    private readonly FakeRenderer _renderer = new();
    private readonly FakeRemoteContent _remote = new();
    private readonly ManualTimeProvider _time = new(FixedTimeProvider.Thursday);
    private readonly FakePrinter _printer = new();
    private readonly ToastService _toasts = FeedbackTest.Create(() => new ToastService(new FakeTime(), new RecordingAnnouncer()));

    public void Dispose() => _culture.Dispose();

    [Fact]
    public async Task Printing_the_thread_uses_the_frames_the_reading_area_shows_and_only_the_expanded_messages()
    {
        _remote.Allow(Alice.Address);
        Thread(1, [Message(11), Message(12, unread: true), Message(13)]);
        using ThreadListViewModel list = await ListAsync();
        using ReadingViewModel reading = Reading(list);
        await reading.CurrentLoad;
        int renders = _renderer.Requests.Count;

        await Printing().PrintAsync(reading, null, _cancellationToken);

        string document = Assert.Single(_printer.Printed);
        Assert.Equal(renders, _renderer.Requests.Count);
        Assert.DoesNotContain("內文 11", document, StringComparison.Ordinal);
        Assert.Contains("<p>內文 12</p>", document, StringComparison.Ordinal);
        Assert.Contains("<p>內文 13</p>", document, StringComparison.Ordinal);
        Assert.True(document.IndexOf("內文 12", StringComparison.Ordinal) < document.IndexOf("內文 13", StringComparison.Ordinal));
        Assert.All(_renderer.Requests, request => Assert.True(request.Context.RemoteContentAllowed));
        Assert.Contains("<title>合約草案</title>", document, StringComparison.Ordinal);
        Assert.Null(_toasts.CurrentToast);
    }

    [Fact]
    public async Task Printing_one_collapsed_message_loads_its_content_and_prints_only_it()
    {
        Thread(1, [Message(11), Message(12)]);
        using ThreadListViewModel list = await ListAsync();
        using ReadingViewModel reading = Reading(list);
        await reading.CurrentLoad;
        Assert.DoesNotContain(_renderer.Requests, request => request.Message == new MessageId(11));

        await Printing().PrintAsync(reading, new MessageId(11), _cancellationToken);

        string document = Assert.Single(_printer.Printed);
        Assert.Contains("<p>內文 11</p>", document, StringComparison.Ordinal);
        Assert.DoesNotContain("內文 12", document, StringComparison.Ordinal);
        Assert.Equal(1, Occurrences(document, "<section class=\"md-print-message\">"));
    }

    [Fact]
    public async Task A_quote_the_reader_expanded_on_the_page_is_printed_and_stays_expanded_in_later_cards()
    {
        _renderer.Render = request => new RenderedMessage(request.Message)
        {
            FrameContent = "<p>" + string.Concat(request.Bodies.Select(body => body.Text)) + "</p><div class=\"md-quote\">引文</div>",
            FrameCsp = "default-src 'none'",
            HasQuote = true,
            QuoteFoldedByDefault = true,
        };
        Thread(1, [Message(11, unread: true), Message(12)]);
        using ThreadListViewModel list = await ListAsync();
        using ReadingViewModel reading = Reading(list);
        await reading.CurrentLoad;

        // 閱讀頁回報使用者展開了第一封郵件的引文；第二封維持預設的摺疊
        reading.SetQuoteExpanded(new MessageId(11), expanded: true);
        await Printing().PrintAsync(reading, null, _cancellationToken);

        string document = Assert.Single(_printer.Printed);
        Assert.Equal(1, Occurrences(document, ".md-quote{display:none!important}"));
        int hidden = document.IndexOf(".md-quote{display:none!important}", StringComparison.Ordinal);
        Assert.True(hidden > document.IndexOf("內文 11", StringComparison.Ordinal) && hidden < document.IndexOf("內文 12", StringComparison.Ordinal));

        // 之後重送的卡片也帶著使用者的選擇：頁面重新載入或卡片重建時與畫面相同
        Assert.False(Card(reading, 11).Body.QuoteCollapsed);
        Assert.True(Card(reading, 12).Body.QuoteCollapsed);

        reading.SetQuoteExpanded(new MessageId(11), expanded: false);
        await Printing().PrintAsync(reading, null, _cancellationToken);
        Assert.Equal(2, Occurrences(_printer.Printed[^1], ".md-quote{display:none!important}"));
    }

    [Fact]
    public async Task The_print_shortcut_prints_the_focused_card_and_otherwise_the_whole_thread()
    {
        Thread(1, [Message(11, unread: true), Message(12)]);
        using ThreadListViewModel list = await ListAsync();
        using ReadingViewModel reading = Reading(list);
        await reading.CurrentLoad;
        CommandDispatcher commands = Commands(reading, Printing());

        reading.SetFocusedMessage(new MessageId(11));
        commands.Execute(CommandIds.ReadingPrint);
        reading.SetFocusedMessage(null);
        commands.Execute(CommandIds.ReadingPrint);
        commands.Execute(CommandIds.ReadingPrintThread);

        Assert.Equal(3, _printer.Printed.Count);
        Assert.Equal(1, Occurrences(_printer.Printed[0], "<section class=\"md-print-message\">"));
        Assert.Equal(2, Occurrences(_printer.Printed[1], "<section class=\"md-print-message\">"));
        Assert.Equal(_printer.Printed[1], _printer.Printed[2]);
    }

    [Fact]
    public async Task The_card_menu_print_uses_the_card_message()
    {
        Thread(1, [Message(11, unread: true), Message(12)]);
        using ThreadListViewModel list = await ListAsync();
        using ReadingViewModel reading = Reading(list);
        await reading.CurrentLoad;
        CommandDispatcher commands = Commands(reading, Printing(), new MessageId(11));

        commands.Execute(CommandIds.ReadingPrintMessage);

        string document = Assert.Single(_printer.Printed);
        Assert.Contains("內文 11", document, StringComparison.Ordinal);
        Assert.DoesNotContain("內文 12", document, StringComparison.Ordinal);
    }

    [Fact]
    public async Task Without_a_print_host_the_commands_say_that_printing_is_not_available()
    {
        Thread(1, [Message(11)]);
        using ThreadListViewModel list = await ListAsync();
        using ReadingViewModel reading = Reading(list);
        var reasons = new List<string>();
        var registry = new CommandRegistry(WorkspaceCommands.Create());
        ReadingPrinting.Bind(registry, reading, printing: null, reasons.Add, exception => throw exception);
        var commands = new CommandDispatcher(registry, new PrintContext());

        commands.Execute(CommandIds.ReadingPrintThread);
        commands.Execute(CommandIds.ReadingSavePdf);

        Assert.Equal(["這個視窗無法列印。", "這個視窗無法列印。"], reasons);
        Assert.DoesNotContain(registry.FindIncompleteCommands(), definition => definition.Id.Contains("rint", StringComparison.Ordinal) || definition.Id.Contains("Pdf", StringComparison.Ordinal));
    }

    [Fact]
    public async Task When_nothing_is_loaded_printing_says_so_instead_of_opening_the_dialog()
    {
        Thread(1, [Message(11)]);
        _bodies.State(11, BodyReadState.NotDownloaded);
        using ThreadListViewModel list = await ListAsync();
        using ReadingViewModel reading = Reading(list);

        await Printing().PrintAsync(reading, null, _cancellationToken);

        Assert.Empty(_printer.Printed);
        Assert.Equal("沒有可以列印的郵件：請先展開並載入郵件的內文。", _toasts.CurrentToast?.Message);
    }

    [Fact]
    public async Task When_the_print_host_fails_a_notification_explains_it()
    {
        Thread(1, [Message(11)]);
        using ThreadListViewModel list = await ListAsync();
        using ReadingViewModel reading = Reading(list);
        await reading.CurrentLoad;
        _printer.Outcome = PrintOutcome.Failed;

        await Printing().PrintAsync(reading, null, _cancellationToken);

        Assert.Equal("無法開啟列印對話框，請再試一次。", _toasts.CurrentToast?.Message);
    }

    [Fact]
    public async Task Saving_a_pdf_suggests_a_name_from_the_subject_and_reports_the_result()
    {
        Thread(1, [Message(11)], subject: "合約：草案/第二版");
        using ThreadListViewModel list = await ListAsync();
        using ReadingViewModel reading = Reading(list);
        await reading.CurrentLoad;
        ReadingPrinting printing = Printing();

        _printer.ChosenPath = null;
        await printing.SaveAsPdfAsync(reading, _cancellationToken);
        Assert.Empty(_printer.Saved);
        Assert.Null(_toasts.CurrentToast);

        _printer.ChosenPath = @"C:\out\a.pdf";
        await printing.SaveAsPdfAsync(reading, _cancellationToken);
        Assert.Equal(["合約：草案 第二版.pdf", "合約：草案 第二版.pdf"], _printer.Suggested);
        (string document, string path) = Assert.Single(_printer.Saved);
        Assert.Equal(@"C:\out\a.pdf", path);
        Assert.Contains("內文 11", document, StringComparison.Ordinal);
        Assert.Equal("已另存為 PDF。", _toasts.CurrentToast?.Message);

        _printer.SaveOutcome = PrintOutcome.Failed;
        await printing.SaveAsPdfAsync(reading, _cancellationToken);
        Assert.Equal("無法另存為 PDF，沒有留下任何檔案。", _toasts.CurrentToast?.Message);
    }

    [Fact]
    public async Task Remote_images_are_printed_only_when_the_message_is_allowed_at_the_time_of_printing()
    {
        _renderer.Render = request => new RenderedMessage(request.Message)
        {
            FrameContent = request.Context.RemoteContentAllowed ? "<p>remote-image</p>" : "<p>remote-placeholder</p>",
            FrameCsp = "default-src 'none'",
            RemoteResourceCount = 1,
            RemoteContentShown = request.Context.RemoteContentAllowed,
        };
        Thread(1, [Message(11)]);
        using ThreadListViewModel list = await ListAsync();
        using ReadingViewModel reading = Reading(list);
        await reading.CurrentLoad;
        ReadingPrinting printing = Printing();

        await printing.PrintAsync(reading, null, _cancellationToken);
        await reading.NoticeActionAsync(new MessageId(11), ReadingNoticeKind.RemoteContent, "remote-once", _cancellationToken);
        await printing.PrintAsync(reading, null, _cancellationToken);

        Assert.Equal(2, _printer.Printed.Count);
        Assert.Contains("remote-placeholder", _printer.Printed[0], StringComparison.Ordinal);
        Assert.DoesNotContain("remote-image", _printer.Printed[0], StringComparison.Ordinal);
        Assert.Contains("remote-image", _printer.Printed[1], StringComparison.Ordinal);
        Assert.DoesNotContain("remote-placeholder", _printer.Printed[1], StringComparison.Ordinal);
    }

    [Fact]
    public async Task The_printed_text_follows_the_taiwan_display_conversion_of_the_card_including_the_per_message_toggle()
    {
        var display = new FakeDisplayConversion { GlobalMode = ChineseConversionMode.TaiwanPhrases };
        _renderer.Render = request =>
        {
            string original = string.Concat(request.Bodies.Select(body => body.Text));
            string converted = FakeDisplayConversion.Apply(original, request.Conversion);
            bool applied = converted != original && !request.ShowOriginal;
            return new RenderedMessage(request.Message)
            {
                FrameContent = "<p>" + (applied ? converted : original) + "</p>",
                FrameCsp = "default-src 'none'",
                ConversionAvailable = converted != original,
                ConversionApplied = applied,
            };
        };
        _reader.Threads[T(1)] = new ThreadContent(T(1), Mail.Work, "软件更新", [Message(11)]);
        _bodies.Available(11, "请看软件");
        using ThreadListViewModel list = await ListAsync();
        using var reading = new ReadingViewModel(
            _workspace,
            list,
            _reader,
            _directory,
            _bodies,
            _renderer,
            new FakeWatcher(),
            _remote,
            new ConfirmationService(new RecordingConfirmationPresenter()),
            new FakeAttachmentFiles(),
            _time,
            new InlineSynchronizationContext(),
            null,
            T(1),
            display);
        await reading.CurrentLoad;
        ReadingPrinting printing = Printing();

        await printing.PrintAsync(reading, null, _cancellationToken);
        string converted = CardFrame(reading, 11);
        await reading.NoticeActionAsync(new MessageId(11), ReadingNoticeKind.Converted, "show-original", _cancellationToken);
        await reading.CurrentLoad;
        await printing.PrintAsync(reading, null, _cancellationToken);
        string original = CardFrame(reading, 11);

        Assert.Equal("<p>請看軟體</p>", converted);
        Assert.Equal("<p>请看软件</p>", original);
        Assert.Contains("<div class=\"md-print-body\">" + converted + "</div>", _printer.Printed[0], StringComparison.Ordinal);
        Assert.Contains("<title>軟體更新</title>", _printer.Printed[0], StringComparison.Ordinal);
        Assert.Contains("<div class=\"md-print-body\">" + original + "</div>", _printer.Printed[1], StringComparison.Ordinal);
    }

    private static string CardFrame(ReadingViewModel reading, long message) =>
        Card(reading, message).Body.FrameContent!;

    private static ReadingCard Card(ReadingViewModel reading, long message) =>
        reading.Items.OfType<ReadingCardItem>().Single(item => item.Card.Message.Value == message).Card;

    private static int Occurrences(string text, string value) => text.Split(value).Length - 1;

    private ReadingPrinting Printing() => new(_printer, _toasts, _time);

    private static CommandDispatcher Commands(ReadingViewModel reading, ReadingPrinting printing, MessageId? cardMessage = null)
    {
        var registry = new CommandRegistry(WorkspaceCommands.Create());
        ReadingPrinting.Bind(registry, reading, printing, reason => throw new InvalidOperationException(reason), exception => throw exception);
        return new CommandDispatcher(registry, new PrintContext(cardMessage));
    }

    private static ThreadMessage Message(long id, bool unread = false) => new(
        new MessageId(id),
        Alice,
        [Me],
        [],
        FixedTimeProvider.Thursday.AddMinutes(id - 100),
        unread,
        false,
        [],
        BodyAvailability.Available);

    private void Thread(long id, IReadOnlyList<ThreadMessage> messages, string subject = "合約草案")
    {
        _reader.Threads[T(id)] = new ThreadContent(T(id), Mail.Work, subject, messages);
        foreach (ThreadMessage message in messages)
        {
            _bodies.Available(message.Id.Value, $"內文 {message.Id.Value}");
        }
    }

    private async Task<ThreadListViewModel> ListAsync()
    {
        _source.Data = _ => Mail.Threads(3);
        var list = new ThreadListViewModel(_workspace, _source, _directory, Mail.NoSync(), _time, new InlineSynchronizationContext());
        await list.ActivateAsync(_cancellationToken);
        return list;
    }

    private ReadingViewModel Reading(ThreadListViewModel list) => new(
        _workspace,
        list,
        _reader,
        _directory,
        _bodies,
        _renderer,
        new FakeWatcher(),
        _remote,
        new ConfirmationService(new RecordingConfirmationPresenter()),
        new FakeAttachmentFiles(),
        _time,
        new InlineSynchronizationContext(),
        null,
        T(1));

    /// <summary>每種作用對象都存在的工作脈絡：列印的命令只檢查作用對象存在。</summary>
    private sealed class PrintContext(MessageId? cardMessage = null) : ICommandContext
    {
        public MailAccountState AccountState => MailAccountState.Operable;

        public CommandTarget? GetTarget(CommandTargetKind kind) => kind == CommandTargetKind.SingleMessage
            ? new(kind, [new MessageTarget(T(1), cardMessage)])
            : new(kind, [T(1)]);
    }

    /// <summary>記錄列印文件與 PDF 的輸出；結果由測試指定。</summary>
    private sealed class FakePrinter : IReadingPrinter
    {
        public List<string> Printed { get; } = [];

        public List<(string Document, string Path)> Saved { get; } = [];

        public List<string> Suggested { get; } = [];

        public PrintOutcome Outcome { get; set; } = PrintOutcome.DialogShown;

        public PrintOutcome SaveOutcome { get; set; } = PrintOutcome.Saved;

        public string? ChosenPath { get; set; }

        public Task<PrintOutcome> PrintAsync(string document, CancellationToken cancellationToken = default)
        {
            Printed.Add(document);
            return Task.FromResult(Outcome);
        }

        public string? ChoosePdfFile(string suggestedFileName)
        {
            Suggested.Add(suggestedFileName);
            return ChosenPath;
        }

        public Task<PrintOutcome> SaveAsPdfAsync(string document, string path, CancellationToken cancellationToken = default)
        {
            Saved.Add((document, path));
            return Task.FromResult(SaveOutcome);
        }
    }
}
