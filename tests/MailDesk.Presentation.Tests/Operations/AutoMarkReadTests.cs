using MailDesk.Core.Mailbox;
using MailDesk.Core.Operations;
using MailDesk.Core.Settings;
using MailDesk.Presentation.Operations;
using MailDesk.Presentation.Reading;
using MailDesk.Presentation.Tests.Mailbox;
using MailDesk.Presentation.Tests.Reading;
using MailDesk.Presentation.Workspace;
using ManualClock = MailDesk.Presentation.Tests.Reading.ManualTimeProvider;

namespace MailDesk.Presentation.Tests.Operations;

public sealed class AutoMarkReadTests
{
    private static readonly EmailAddress Sender = new("寄件者", "sender@example.com");

    [Fact]
    public async Task A_conversation_shown_for_the_default_half_second_is_marked_read_automatically()
    {
        using var harness = new AutoHarness();
        await harness.ShowAsync(1);

        harness.Time.Advance(TimeSpan.FromMilliseconds(499));

        Assert.Empty(harness.Ui.Operations.Calls);

        harness.Time.Advance(TimeSpan.FromMilliseconds(1));

        (MailAction action, _, IReadOnlyList<ThreadId> threads, OperationSource source) = harness.Ui.Operations.Last;
        Assert.Equal(MailActionKind.MarkRead, action.Kind);
        Assert.Equal(Ops.Ids(1), threads);
        Assert.Equal(OperationSource.Automatic, source);
        Assert.Equal(AutoMarkReadDelay.HalfSecond, harness.Auto.Setting);
    }

    [Fact]
    public async Task Marking_read_automatically_is_not_added_to_the_undo_stack_and_shows_no_notice()
    {
        using var harness = new AutoHarness();
        await harness.ShowAsync(1);

        harness.Time.Advance(TimeSpan.FromSeconds(1));
        await harness.Auto.CurrentWork;

        Assert.Single(harness.Ui.Operations.Calls);
        Assert.Empty(harness.Ui.Undo.Pushed);
        Assert.Null(harness.Ui.Message);
    }

    [Theory]
    [InlineData(AutoMarkReadDelay.Immediate, 0)]
    [InlineData(AutoMarkReadDelay.HalfSecond, 500)]
    [InlineData(AutoMarkReadDelay.TwoSeconds, 2000)]
    public async Task The_delay_follows_the_setting(AutoMarkReadDelay delay, int milliseconds)
    {
        using var harness = new AutoHarness(delay);
        await harness.ShowAsync(1);

        if (milliseconds > 0)
        {
            harness.Time.Advance(TimeSpan.FromMilliseconds(milliseconds - 1));
            Assert.Empty(harness.Ui.Operations.Calls);
        }

        harness.Time.Advance(TimeSpan.FromMilliseconds(milliseconds > 0 ? 1 : 0));

        Assert.Single(harness.Ui.Operations.Calls);
    }

    [Fact]
    public async Task With_the_manual_setting_nothing_is_marked()
    {
        using var harness = new AutoHarness(AutoMarkReadDelay.Manual);
        await harness.ShowAsync(1);

        harness.Time.Advance(TimeSpan.FromMinutes(1));

        Assert.Empty(harness.Ui.Operations.Calls);
    }

    [Fact]
    public async Task Changing_the_setting_saves_it_in_the_reading_section()
    {
        using var harness = new AutoHarness();

        harness.Auto.Setting = AutoMarkReadDelay.TwoSeconds;

        Assert.Equal(AutoMarkReadDelay.TwoSeconds, harness.Ui.Settings.Read(ReadingPreferences.SectionName, ReadingPreferences.Default).AutoMarkRead);
        Assert.Equal(1, harness.Ui.Settings.Writes[ReadingPreferences.SectionName]);
        Assert.Equal(
            [AutoMarkReadDelay.Immediate, AutoMarkReadDelay.HalfSecond, AutoMarkReadDelay.TwoSeconds, AutoMarkReadDelay.Manual],
            AutoMarkRead.Choices);
    }

    [Fact]
    public async Task When_the_time_is_up_another_conversation_on_screen_is_not_marked()
    {
        using var harness = new AutoHarness();
        await harness.ShowAsync(1);
        harness.Time.Advance(TimeSpan.FromMilliseconds(300));

        await harness.ShowAsync(2);
        harness.Time.Advance(TimeSpan.FromMilliseconds(300));

        Assert.Empty(harness.Ui.Operations.Calls);

        harness.Time.Advance(TimeSpan.FromMilliseconds(200));

        Assert.Equal(Ops.Ids(2), Assert.Single(harness.Ui.Operations.Calls).Threads);
    }

    [Fact]
    public async Task When_the_time_is_up_a_conversation_without_unread_mail_is_not_marked()
    {
        using var harness = new AutoHarness();
        harness.Put(1, unread: false);
        await harness.ShowAsync(1, put: false);

        harness.Time.Advance(TimeSpan.FromSeconds(1));

        Assert.Empty(harness.Ui.Operations.Calls);
    }

    [Fact]
    public async Task A_conversation_is_marked_only_once_while_it_stays_on_screen()
    {
        using var harness = new AutoHarness();
        await harness.ShowAsync(1);
        harness.Time.Advance(TimeSpan.FromSeconds(1));

        // 新的未讀郵件進入同一個討論串，閱讀區重新讀取：同一次顯示不再自動標已讀
        harness.Put(1, unread: true, messages: 2);
        harness.Watcher.Notify(Ops.T(1));
        harness.Time.Advance(ReadingViewModel.RefreshDelay);
        await harness.Reading.CurrentLoad;
        harness.Time.Advance(TimeSpan.FromSeconds(5));

        Assert.Single(harness.Ui.Operations.Calls);
        Assert.True(harness.Reading.HasUnreadMessages);

        // 離開再回來是新的一次顯示；中間只短暫顯示的 2 號沒有到時間，不標記
        await harness.ShowAsync(2);
        await harness.ShowAsync(1, put: false);
        harness.Time.Advance(TimeSpan.FromSeconds(1));

        Assert.Equal([Ops.Ids(1), Ops.Ids(1)], harness.Ui.Operations.Calls.Select(call => call.Threads));
    }

    [Fact]
    public async Task Marking_it_unread_while_it_is_shown_stops_the_automatic_marking()
    {
        using var harness = new AutoHarness();
        await harness.ShowAsync(1);

        await harness.Ui.Service.RunAsync(new MailAction(MailActionKind.MarkUnread), Ops.Ids(1), TestContext.Current.CancellationToken);
        harness.Time.Advance(TimeSpan.FromSeconds(5));

        Assert.Equal([MailActionKind.MarkUnread], harness.Ui.Operations.Calls.Select(call => call.Action.Kind));
    }

    [Fact]
    public async Task Marking_the_message_unread_while_it_is_shown_stops_the_automatic_marking_too()
    {
        using var harness = new AutoHarness();
        await harness.ShowAsync(1);
        harness.Time.Advance(TimeSpan.FromMilliseconds(300));

        await harness.Ui.Service.RunAsync(new MailAction(MailActionKind.MarkUnread, message: new MessageId(11)), Ops.Ids(1), TestContext.Current.CancellationToken);
        harness.Time.Advance(TimeSpan.FromSeconds(5));

        (MailAction action, _, _, _) = Assert.Single(harness.Ui.Operations.Calls);
        Assert.Equal(MailActionKind.MarkUnread, action.Kind);
        Assert.Equal(new MessageId(11), action.Message);
    }

    [Fact]
    public async Task Selecting_a_conversation_that_is_not_on_screen_does_not_mark_it()
    {
        using var harness = new AutoHarness();
        harness.Ui.Workspace.ReadingPanePosition = ReadingPanePosition.Off;
        harness.Put(1);
        await harness.LoadListAsync();

        // 閱讀窗格關閉時以鍵盤選取不會開啟，閱讀區跟著選取讀取內容卻不在畫面上
        harness.Ui.Workspace.SelectNext();
        await harness.Reading.CurrentLoad;
        harness.Time.Advance(TimeSpan.FromSeconds(5));

        Assert.Empty(harness.Ui.Operations.Calls);

        // 開啟之後閱讀檢視佔據清單的位置，這才是顯示
        harness.Ui.Workspace.Open();
        harness.Time.Advance(TimeSpan.FromMilliseconds(500));

        Assert.Equal(Ops.Ids(1), Assert.Single(harness.Ui.Operations.Calls).Threads);
    }

    [Fact]
    public async Task Turning_the_reading_pane_off_before_the_time_is_up_cancels_the_marking()
    {
        using var harness = new AutoHarness();
        await harness.ShowAsync(1);
        harness.Time.Advance(TimeSpan.FromMilliseconds(300));

        harness.Ui.Workspace.ReadingPanePosition = ReadingPanePosition.Off;
        harness.Time.Advance(TimeSpan.FromSeconds(5));

        Assert.Empty(harness.Ui.Operations.Calls);
    }

    [Fact]
    public async Task A_batch_of_conversations_is_never_marked()
    {
        using var harness = new AutoHarness();
        harness.Put(1, unread: true);
        harness.Put(2, unread: true);
        await harness.LoadListAsync();
        harness.Ui.Workspace.Click(Ops.T(1));
        harness.Ui.Workspace.Toggle(Ops.T(2));

        harness.Time.Advance(TimeSpan.FromSeconds(5));

        Assert.Empty(harness.Ui.Operations.Calls);
    }

    [Fact]
    public async Task A_standalone_reader_window_marks_its_conversation_too()
    {
        using var harness = new AutoHarness();
        harness.Put(3, unread: true);
        using ReadingViewModel window = harness.CreateReading(Ops.T(3));
        using var auto = new AutoMarkRead(window, harness.Ui.Service, harness.Ui.Settings, harness.Time, new InlineSynchronizationContext(), null, harness.Ui.Failures.Add);
        await window.CurrentLoad;

        harness.Time.Advance(TimeSpan.FromMilliseconds(500));

        Assert.Equal(Ops.Ids(3), Assert.Single(harness.Ui.Operations.Calls).Threads);
        Assert.Equal(OperationSource.Automatic, harness.Ui.Operations.Last.Source);
    }

    [Fact]
    public async Task An_open_standalone_reader_window_follows_a_new_delay_at_once_without_saving_it_again()
    {
        using var harness = new AutoHarness(AutoMarkReadDelay.Manual);
        harness.Put(3, unread: true);
        using ReadingViewModel window = harness.CreateReading(Ops.T(3));
        using var auto = new AutoMarkRead(window, harness.Ui.Service, harness.Ui.Settings, harness.Time, new InlineSynchronizationContext(), null, harness.Ui.Failures.Add, owner: harness.Auto);
        await window.CurrentLoad;
        harness.Time.Advance(TimeSpan.FromMinutes(1));
        Assert.Empty(harness.Ui.Operations.Calls);

        // 設定改變的是主視窗的自動標已讀：開著的視窗依新的延遲重新計時
        harness.Auto.Setting = AutoMarkReadDelay.TwoSeconds;

        Assert.Equal(AutoMarkReadDelay.TwoSeconds, auto.Setting);
        harness.Time.Advance(TimeSpan.FromMilliseconds(1999));
        Assert.Empty(harness.Ui.Operations.Calls);
        harness.Time.Advance(TimeSpan.FromMilliseconds(1));
        Assert.Equal(Ops.Ids(3), Assert.Single(harness.Ui.Operations.Calls).Threads);
        Assert.Equal(1, harness.Ui.Settings.Writes[ReadingPreferences.SectionName]);
    }

    [Fact]
    public async Task A_closed_standalone_reader_window_no_longer_follows_the_delay()
    {
        using var harness = new AutoHarness(AutoMarkReadDelay.Manual);
        harness.Put(3, unread: true);
        using ReadingViewModel window = harness.CreateReading(Ops.T(3));
        var auto = new AutoMarkRead(window, harness.Ui.Service, harness.Ui.Settings, harness.Time, new InlineSynchronizationContext(), null, harness.Ui.Failures.Add, owner: harness.Auto);
        await window.CurrentLoad;

        auto.Dispose();
        harness.Auto.Setting = AutoMarkReadDelay.Immediate;
        harness.Time.Advance(TimeSpan.FromMinutes(1));

        Assert.Equal(AutoMarkReadDelay.Manual, auto.Setting);
        Assert.Empty(harness.Ui.Operations.Calls);
    }

    [Fact]
    public async Task In_the_unread_filter_the_conversation_marked_read_here_stays_until_the_view_changes()
    {
        using var harness = new AutoHarness(view: Ops.Unified with { Filter = ThreadFilter.Unread });
        await harness.Ui.LoadAsync(Mail.Thread(1, unread: true), Mail.Thread(2, unread: true));
        await harness.ShowAsync(1);
        harness.Time.Advance(TimeSpan.FromMilliseconds(500));
        await harness.Auto.CurrentWork;

        harness.Ui.Source.Last.Emit(Ops.Ids(2), removed: [new ThreadRemoval(Ops.T(1), RemovalReason.LocalAction)]);

        Assert.Equal(Ops.Ids(1, 2), harness.Ui.List.Rows.Select(row => row.Id));
        Assert.False(harness.Ui.List.Rows[0].IsUnread);
        Assert.Equal(Ops.Ids(1), harness.Ui.Workspace.SelectedThreads);

        // 改變篩選再回來：留下的討論串不再留著
        harness.Ui.Source.Data = _ => [Mail.Thread(2, unread: true)];
        harness.Ui.Workspace.ApplyFilter(ThreadFilter.All);
        harness.Ui.Workspace.ApplyFilter(ThreadFilter.Unread);
        await harness.Ui.List.CurrentLoad;

        Assert.Equal(Ops.Ids(2), harness.Ui.List.Rows.Select(row => row.Id));
    }

    /// <summary>一個閱讀區接上自動標已讀；討論串的內容由測試放進讀取介面。</summary>
    private sealed class AutoHarness : IDisposable
    {
        public AutoHarness(AutoMarkReadDelay delay = AutoMarkReadDelay.HalfSecond, MailboxView? view = null)
        {
            Ui = new OperationHarness(view ?? Ops.FolderView(Ops.Inbox));
            if (delay != AutoMarkReadDelay.HalfSecond)
            {
                Ui.Settings.Write(ReadingPreferences.SectionName, new ReadingPreferences { AutoMarkRead = delay });
                Ui.Settings.Writes.Clear();
            }

            Reading = CreateReading(null);
            Auto = new AutoMarkRead(Reading, Ui.Service, Ui.Settings, Time, new InlineSynchronizationContext(), Ui.Workspace, Ui.Failures.Add);
        }

        public OperationHarness Ui { get; }

        public ManualClock Time { get; } = new(FixedTimeProvider.Thursday);

        public FakeThreadReader Reader { get; } = new();

        public FakeWatcher Watcher { get; } = new();

        public FakeBodySource Bodies { get; } = new();

        public ReadingViewModel Reading { get; }

        public AutoMarkRead Auto { get; }

        public ReadingViewModel CreateReading(ThreadId? thread) => new(
            Ui.Workspace,
            Ui.List,
            Reader,
            Ui.Directory,
            Bodies,
            new FakeRenderer(),
            Watcher,
            new FakeRemoteContent(),
            Ui.Confirmations,
            new FakeAttachmentFiles(),
            Time,
            new InlineSynchronizationContext(),
            thread: thread);

        /// <summary>放一個討論串：最後一封依 <paramref name="unread"/> 是否未讀；每封都有可讀的內文。</summary>
        public void Put(long thread, bool unread = true, int messages = 1)
        {
            foreach (int index in Enumerable.Range(1, messages))
            {
                Bodies.Available((thread * 10) + index);
            }

            Reader.Threads[Ops.T(thread)] = new ThreadContent(
                Ops.T(thread),
                Mail.Work,
                "主旨",
                [.. Enumerable.Range(1, messages).Select(index => new ThreadMessage(
                    new MessageId((thread * 10) + index),
                    Sender,
                    [],
                    [],
                    FixedTimeProvider.Thursday.AddMinutes(index - 100),
                    unread && index == messages,
                    false,
                    [],
                    BodyAvailability.Available))]);
        }

        /// <summary>選取一個討論串並等閱讀區顯示它。</summary>
        public async Task ShowAsync(long thread, bool put = true)
        {
            if (put)
            {
                Put(thread);
            }

            await LoadListAsync();
            Ui.Workspace.Click(Ops.T(thread));
            await Reading.CurrentLoad;
        }

        /// <summary>清單還沒有任何列時載入 1 到 5 號討論串；選取只能落在已載入的項目上。</summary>
        public async Task LoadListAsync()
        {
            if (Ui.List.Rows.Count == 0)
            {
                await Ui.LoadAsync([.. Enumerable.Range(1, 5).Select(id => Mail.Thread(id, unread: true))]);
            }
        }

        public void Dispose()
        {
            Auto.Dispose();
            Reading.Dispose();
            Ui.Dispose();
        }
    }
}
