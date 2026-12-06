using MailDesk.Core.Conversion;
using MailDesk.Core.Mailbox;
using MailDesk.Core.Reading;
using MailDesk.Presentation.Feedback;
using MailDesk.Presentation.Mailbox;
using MailDesk.Presentation.Reading;
using MailDesk.Presentation.Reading.Links;
using MailDesk.Presentation.Tests.Feedback;
using MailDesk.Presentation.Tests.Mailbox;
using MailDesk.Presentation.Workspace;
using static MailDesk.Presentation.Tests.Workspace.WorkspaceTesting;

namespace MailDesk.Presentation.Tests.Reading;

/// <summary>
/// 閱讀區的台灣繁體顯示：主旨（也是獨立閱讀視窗的標題）、卡片的摘要與內文依有效模式轉換；卡片的標示與切換、純文字閱讀、
/// 複製原文與顯示的文字；設定改變時重新取得；關閉時不呼叫轉換，與沒有這項功能時相同。
/// </summary>
public sealed class ReadingDisplayConversionTests : IDisposable
{
    private static readonly EmailAddress Alice = new("張郁庭", "yuting@example.com");
    private static readonly EmailAddress Me = new("林雨晴", "me@example.com");

    private readonly CultureScope _culture = CultureScope.Chinese();
    private readonly CancellationToken _cancellationToken = TestContext.Current.CancellationToken;
    private readonly WorkspaceContext _workspace = new(Inbox);
    private readonly FakeThreadSource _source = new();
    private readonly FakeDirectory _directory = new();
    private readonly FakeThreadReader _reader = new();
    private readonly FakeBodySource _bodies = new();
    private readonly FakeRenderer _renderer = new() { Render = ConvertingRender };
    private readonly FakeDisplayConversion _display = new();
    private readonly FakeTextSource _texts = new();
    private readonly FakeClipboard _clipboard = new();
    private readonly ManualTimeProvider _time = new(FixedTimeProvider.Thursday);

    public void Dispose() => _culture.Dispose();

    [Fact]
    public async Task With_conversion_off_nothing_is_converted_and_no_card_shows_the_conversion_notice()
    {
        Thread(1, "软件更新", [Message(11, "请看软件")]);

        using Opened opened = await OpenAsync(1);

        Assert.Equal("软件更新", opened.Reading.Subject);
        Assert.Equal("请看软件", Card(opened, 11).Snippet);
        MessageRenderRequest request = Assert.Single(_renderer.Requests);
        Assert.Equal(ChineseConversionMode.Off, request.Conversion);
        Assert.False(request.ShowOriginal);
        Assert.DoesNotContain(Card(opened, 11).Notices, notice => notice.Kind == ReadingNoticeKind.Converted);
        Assert.Empty(_display.Converted);
    }

    [Fact]
    public async Task The_subject_snippets_and_body_follow_the_account_mode()
    {
        _display.AccountModes[Mail.Work] = ChineseConversionMode.TaiwanPhrases;
        Thread(1, "软件更新", [Message(11, "请看软件"), Message(12, "软件说明")]);

        using Opened opened = await OpenAsync(1);

        Assert.Equal("軟體更新", opened.Reading.Subject);
        Assert.Equal("請看軟體", Card(opened, 11).Snippet);
        MessageRenderRequest request = Assert.Single(_renderer.Requests);
        Assert.Equal(ChineseConversionMode.TaiwanPhrases, request.Conversion);
        Assert.Equal("<p>軟體說明</p>", Card(opened, 12).Body.FrameContent);
    }

    [Fact]
    public async Task A_card_whose_text_was_converted_shows_the_notice_with_the_toggle_plain_text_reading_and_copy_actions()
    {
        _display.GlobalMode = ChineseConversionMode.TaiwanPhrases;
        Thread(1, "更新", [Message(11, "软件")]);

        using Opened opened = await OpenAsync(1);

        ReadingNotice notice = Assert.Single(Card(opened, 11).Notices, note => note.Kind == ReadingNoticeKind.Converted);
        Assert.Equal("已轉換為台灣繁體", notice.Text);
        Assert.Equal(["顯示原文", "以純文字閱讀", "複製原文", "複製顯示的文字"], notice.Actions.Select(action => action.Label));
    }

    [Fact]
    public async Task Text_that_conversion_does_not_change_shows_no_notice()
    {
        _display.GlobalMode = ChineseConversionMode.TaiwanPhrases;
        Thread(1, "Quarterly report", [Message(11, "Quarterly report")]);

        using Opened opened = await OpenAsync(1);

        Assert.DoesNotContain(Card(opened, 11).Notices, notice => notice.Kind == ReadingNoticeKind.Converted);
    }

    [Fact]
    public async Task Show_original_applies_to_that_message_only_and_can_be_switched_back()
    {
        _display.GlobalMode = ChineseConversionMode.TaiwanPhrases;
        Thread(1, "软件更新", [Message(11, "软件", unread: true), Message(12, "鼠标")]);
        using Opened opened = await OpenAsync(1);
        _renderer.Requests.Clear();

        await opened.Reading.NoticeActionAsync(new MessageId(12), ReadingNoticeKind.Converted, "show-original", _cancellationToken);
        await opened.Reading.CurrentLoad;

        Assert.True(_display.IsShowingOriginal(new MessageId(12)));
        MessageRenderRequest request = Assert.Single(_renderer.Requests);
        Assert.Equal(new MessageId(12), request.Message);
        Assert.True(request.ShowOriginal);
        Assert.Equal("<p>鼠标</p>", Card(opened, 12).Body.FrameContent);
        Assert.Equal("<p>軟體</p>", Card(opened, 11).Body.FrameContent);
        Assert.Equal("軟體更新", opened.Reading.Subject);
        ReadingNotice notice = Assert.Single(Card(opened, 12).Notices, note => note.Kind == ReadingNoticeKind.Converted);
        Assert.Equal("正在顯示原文", notice.Text);
        Assert.Equal("顯示台灣繁體", notice.Actions[0].Label);

        await opened.Reading.NoticeActionAsync(new MessageId(12), ReadingNoticeKind.Converted, "show-converted", _cancellationToken);
        await opened.Reading.CurrentLoad;

        Assert.False(_display.IsShowingOriginal(new MessageId(12)));
        Assert.Equal("<p>滑鼠</p>", Card(opened, 12).Body.FrameContent);
    }

    [Fact]
    public async Task Changing_the_settings_converts_the_subject_snippets_and_bodies_again()
    {
        Thread(1, "软件更新", [Message(11, "鼠标", unread: true), Message(12, "软件")]);
        using Opened opened = await OpenAsync(1);
        Assert.Equal("软件更新", opened.Reading.Subject);

        _display.SetGlobalMode(ChineseConversionMode.TaiwanCharacters);
        await opened.Reading.CurrentLoad;

        Assert.Equal("軟件更新", opened.Reading.Subject);
        Assert.Equal("<p>鼠標</p>", Card(opened, 11).Body.FrameContent);
        Assert.Equal("<p>軟件</p>", Card(opened, 12).Body.FrameContent);

        _display.SetGlobalMode(ChineseConversionMode.TaiwanPhrases);
        await opened.Reading.CurrentLoad;

        Assert.Equal("軟體更新", opened.Reading.Subject);
        Assert.Equal("<p>滑鼠</p>", Card(opened, 11).Body.FrameContent);
        Assert.Equal("<p>軟體</p>", Card(opened, 12).Body.FrameContent);
        Assert.All(_renderer.Requests.TakeLast(2), request => Assert.Equal(ChineseConversionMode.TaiwanPhrases, request.Conversion));

        _display.SetGlobalMode(ChineseConversionMode.Off);
        await opened.Reading.CurrentLoad;

        Assert.Equal("软件更新", opened.Reading.Subject);
        Assert.Equal("<p>软件</p>", Card(opened, 12).Body.FrameContent);
        Assert.DoesNotContain(Card(opened, 12).Notices, notice => notice.Kind == ReadingNoticeKind.Converted);
    }

    [Fact]
    public async Task Collapsed_cards_show_snippets_converted_with_the_message_mode()
    {
        _display.GlobalMode = ChineseConversionMode.TaiwanPhrases;
        Thread(1, "更新", [Message(11, "鼠标"), Message(12, "软件")]);

        using Opened opened = await OpenAsync(1);

        Assert.False(Card(opened, 11).Expanded);
        Assert.Equal("滑鼠", Card(opened, 11).Snippet);
    }

    [Fact]
    public async Task Plain_text_reading_is_requested_from_the_notice_and_ends_when_conversion_is_turned_off()
    {
        _display.GlobalMode = ChineseConversionMode.TaiwanPhrases;
        Thread(1, "更新", [Message(11, "软件")]);
        using Opened opened = await OpenAsync(1);

        await opened.Reading.NoticeActionAsync(new MessageId(11), ReadingNoticeKind.Converted, "read-plain", _cancellationToken);

        Assert.True(_renderer.Requests[^1].PlainTextReading);
        ReadingNotice notice = Assert.Single(Card(opened, 11).Notices, note => note.Kind == ReadingNoticeKind.Converted);
        Assert.Equal("以原本的格式閱讀", notice.Actions[1].Label);

        await opened.Reading.NoticeActionAsync(new MessageId(11), ReadingNoticeKind.Converted, "read-formatted", _cancellationToken);
        Assert.False(_renderer.Requests[^1].PlainTextReading);

        await opened.Reading.NoticeActionAsync(new MessageId(11), ReadingNoticeKind.Converted, "read-plain", _cancellationToken);
        _display.SetGlobalMode(ChineseConversionMode.Off);
        await opened.Reading.CurrentLoad;

        Assert.False(_renderer.Requests[^1].PlainTextReading);
        Assert.Equal(ChineseConversionMode.Off, _renderer.Requests[^1].Conversion);
    }

    [Theory]
    [InlineData("copy-original", "原文：软件")]
    [InlineData("copy-displayed", "顯示：軟體")]
    public async Task The_copy_actions_put_the_whole_message_text_on_the_clipboard(string action, string expected)
    {
        _display.GlobalMode = ChineseConversionMode.TaiwanPhrases;
        Thread(1, "更新", [Message(11, "软件")]);
        using Opened opened = await OpenAsync(1);

        await opened.Reading.NoticeActionAsync(new MessageId(11), ReadingNoticeKind.Converted, action, _cancellationToken);

        Assert.Equal(expected, Assert.Single(_clipboard.Texts));
        MessageRenderRequest request = Assert.Single(_texts.Requests);
        Assert.Equal(ChineseConversionMode.TaiwanPhrases, request.Conversion);
    }

    [Fact]
    public async Task Without_a_text_source_or_clipboard_the_notice_has_no_copy_actions()
    {
        _display.GlobalMode = ChineseConversionMode.TaiwanPhrases;
        Thread(1, "更新", [Message(11, "软件")]);

        using Opened opened = await OpenAsync(1, withCopy: false);

        ReadingNotice notice = Assert.Single(Card(opened, 11).Notices, note => note.Kind == ReadingNoticeKind.Converted);
        Assert.Equal(["顯示原文", "以純文字閱讀"], notice.Actions.Select(item => item.Label));
    }

    [Fact]
    public async Task The_standalone_reader_window_title_is_the_converted_subject()
    {
        _display.GlobalMode = ChineseConversionMode.TaiwanCharacters;
        Thread(1, "软件更新", [Message(11, "软件")]);
        _source.Data = _ => Mail.Threads(3);
        using var list = new ThreadListViewModel(_workspace, _source, _directory, Mail.NoSync(), _time, new InlineSynchronizationContext());
        await list.ActivateAsync(_cancellationToken);

        using ReadingViewModel window = Reading(list, T(1));
        await window.CurrentLoad;

        Assert.Equal("軟件更新", window.Subject);
    }

    /// <summary>替身的內容管線：依請求的模式以替身的轉換規則轉換內文，回報轉換會不會改變文字。</summary>
    private static RenderedMessage ConvertingRender(MessageRenderRequest request)
    {
        string original = string.Concat(request.Bodies.Select(body => body.Text));
        string converted = FakeDisplayConversion.Apply(original, request.Conversion);
        bool available = converted != original;
        bool applied = available && !request.ShowOriginal;
        return new RenderedMessage(request.Message)
        {
            FrameContent = "<p>" + (applied ? converted : original) + "</p>",
            FrameCsp = "default-src 'none'",
            ConversionAvailable = available,
            ConversionApplied = applied,
        };
    }

    private static IReadOnlyList<ReadingCard> Cards(Opened opened) =>
        [.. opened.Reading.Items.OfType<ReadingCardItem>().Select(item => item.Card)];

    private static ReadingCard Card(Opened opened, long message) =>
        Cards(opened).Single(card => card.Message.Value == message);

    private static ThreadMessage Message(long id, string text, bool unread = false) => new(
        new MessageId(id),
        Alice,
        [Me],
        [],
        FixedTimeProvider.Thursday.AddMinutes(id - 100),
        unread,
        false,
        [],
        BodyAvailability.Available)
    {
        Snippet = text,
    };

    private void Thread(long id, string subject, IReadOnlyList<ThreadMessage> messages)
    {
        _reader.Threads[T(id)] = new ThreadContent(T(id), Mail.Work, subject, messages);
        foreach (ThreadMessage message in messages)
        {
            _bodies.Available(message.Id.Value, message.Snippet);
        }
    }

    private ReadingViewModel Reading(ThreadListViewModel list, ThreadId? thread = null, bool withCopy = true) => new(
        _workspace,
        list,
        _reader,
        _directory,
        _bodies,
        _renderer,
        new FakeWatcher(),
        new FakeRemoteContent(),
        new ConfirmationService(new RecordingConfirmationPresenter()),
        new FakeAttachmentFiles(),
        _time,
        new InlineSynchronizationContext(),
        new FakeContentService(),
        thread,
        _display,
        withCopy ? _texts : null,
        withCopy ? _clipboard : null);

    private async Task<Opened> OpenAsync(long thread, bool withCopy = true)
    {
        _source.Data = _ => Mail.Threads(3);
        var list = new ThreadListViewModel(_workspace, _source, _directory, Mail.NoSync(), _time, new InlineSynchronizationContext());
        await list.ActivateAsync(_cancellationToken);
        ReadingViewModel reading = Reading(list, withCopy: withCopy);
        _workspace.Click(T(thread));
        await reading.CurrentLoad;
        return new Opened(list, reading);
    }

    private sealed record Opened(ThreadListViewModel List, ReadingViewModel Reading) : IDisposable
    {
        public void Dispose()
        {
            Reading.Dispose();
            List.Dispose();
        }
    }

    /// <summary>以替身的轉換規則提供原文與顯示的文字。</summary>
    private sealed class FakeTextSource : IMessageTextSource
    {
        public List<MessageRenderRequest> Requests { get; } = [];

        public Task<MessageText> GetTextAsync(MessageRenderRequest request, CancellationToken cancellationToken = default)
        {
            Requests.Add(request);
            string original = string.Concat(request.Bodies.Select(body => body.Text));
            return Task.FromResult(new MessageText("原文：" + original, "顯示：" + FakeDisplayConversion.Apply(original, request.Conversion)));
        }
    }

    private sealed class FakeClipboard : ITextClipboard
    {
        public List<string> Texts { get; } = [];

        public bool TrySetText(string text)
        {
            Texts.Add(text);
            return true;
        }
    }
}

/// <summary>記憶體中的台灣繁體顯示設定：替身的轉換只換幾個詞，記下每次轉換的文字。</summary>
internal sealed class FakeDisplayConversion : IDisplayConversion
{
    private static readonly (string From, string To)[] Phrases = [("软件", "軟體"), ("鼠标", "滑鼠"), ("请", "請"), ("说明", "說明"), ("看", "看")];

    private static readonly (string From, string To)[] Characters = [("软", "軟"), ("标", "標"), ("请", "請"), ("说", "說")];

    private readonly HashSet<MessageId> _showingOriginal = [];

    public event EventHandler<DisplayConversionChangedEventArgs>? Changed;

    public ChineseConversionMode GlobalMode { get; set; }

    public Dictionary<AccountId, ChineseConversionMode> AccountModes { get; } = [];

    /// <summary>交給轉換的每一段文字。</summary>
    public List<string> Converted { get; } = [];

    public DisplayConversionSnapshot Current => new(
        DisplayConversionSettings.Default with { Mode = GlobalMode },
        new Dictionary<AccountId, ChineseConversionMode>(AccountModes),
        new HashSet<MessageId>(_showingOriginal));

    public static string Apply(string text, ChineseConversionMode mode)
    {
        if (mode == ChineseConversionMode.Off)
        {
            return text;
        }

        foreach ((string from, string to) in mode == ChineseConversionMode.TaiwanPhrases ? Phrases : Characters)
        {
            text = text.Replace(from, to, StringComparison.Ordinal);
        }

        return text;
    }

    public ChineseConversionMode ModeFor(AccountId account) => AccountModes.TryGetValue(account, out ChineseConversionMode mode) ? mode : GlobalMode;

    public ChineseConversionMode ModeFor(AccountId account, MessageId message) => _showingOriginal.Contains(message) ? ChineseConversionMode.Off : ModeFor(account);

    public bool IsShowingOriginal(MessageId message) => _showingOriginal.Contains(message);

    public string ConvertText(string text, ChineseConversionMode mode)
    {
        if (mode == ChineseConversionMode.Off)
        {
            return text;
        }

        lock (Converted)
        {
            Converted.Add(text);
        }

        return Apply(text, mode);
    }

    public void SetGlobalMode(ChineseConversionMode mode) => Change(() => GlobalMode = mode, DisplayConversionChanges.GlobalMode);

    public void SetFirstChoiceAsked(bool asked) => Change(() => { }, DisplayConversionChanges.FirstChoice);

    public void SetProtectedTerms(IEnumerable<string?> terms) => Change(() => { }, DisplayConversionChanges.ProtectedTerms);

    public Task SetAccountModeAsync(AccountId account, ChineseConversionMode? mode, CancellationToken cancellationToken)
    {
        Change(
            () =>
            {
                if (mode is { } value)
                {
                    AccountModes[account] = value;
                }
                else
                {
                    AccountModes.Remove(account);
                }
            },
            DisplayConversionChanges.AccountModes);
        return Task.CompletedTask;
    }

    public void SetShowOriginal(MessageId message, bool showOriginal) =>
        Change(() => _ = showOriginal ? _showingOriginal.Add(message) : _showingOriginal.Remove(message), DisplayConversionChanges.ShowingOriginal);

    private void Change(Action change, DisplayConversionChanges kind)
    {
        DisplayConversionSnapshot previous = Current;
        change();
        Changed?.Invoke(this, new DisplayConversionChangedEventArgs(previous, Current, kind));
    }
}
