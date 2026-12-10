using System.Collections.Concurrent;
using System.Globalization;
using MailDesk.Core.Calendar;
using MailDesk.Core.Compose.Recipients;
using MailDesk.Core.Mailbox;
using MailDesk.Infrastructure.Calendar.Expansion;
using MailDesk.Infrastructure.Calendar.TimeZones;
using MailDesk.Infrastructure.Calendar.Writes;
using MailDesk.Infrastructure.Dav;
using MailDesk.Integration.Tests.Dav;
using MailDesk.Presentation.Calendar;
using MailDesk.Presentation.Calendar.Editing;
using MailDesk.Presentation.Feedback;
using MailDesk.Presentation.Workspace;
using MailDesk.ProtocolTesting.Dav;
using Microsoft.Extensions.Logging.Abstractions;

namespace MailDesk.Integration.Tests.Calendar;

/// <summary>
/// 介面與寫入的接縫：真正的行事曆檢視模型與事件編輯器，接上真正的編輯服務、本機儲存、重複事件的展開與 CalDAV 伺服器（Radicale）。
/// 兩邊各自的測試都以另一邊的替身進行，這裡確認它們對看到的值、範圍與序列化的理解一致：每個動作都排入、本機的顯示立即改變，
/// 送出時沒有任何已分歧或被拒的修改，伺服器的內容與預期相同。
/// </summary>
/// <remarks>
/// 檢視模型只能在介面執行緒上使用：測試本體在一個單一執行緒的同步內容中執行（檢視模型的介面工作也排到這裡），
/// 本機時區是 UTC，現在是 2026-12-09（星期三）10:00，一週從星期日開始。
/// </remarks>
[Collection(RadicaleCollectionDefinition.Name)]
public sealed class CalendarEditingSeamTests(RadicaleFixture fixture)
{
    private static readonly DateTimeOffset Now = new(2026, 12, 9, 10, 0, 0, TimeSpan.Zero);

    private readonly CancellationToken _cancellationToken = TestContext.Current.CancellationToken;

    [Fact]
    public Task A_new_event_saved_in_the_editor_is_shown_at_once_and_reaches_the_server() => RunAsync(async seam =>
    {
        Assert.True(seam.Calendar.CanEditEvents);
        Assert.True(await seam.Calendar.NewEventAsync(CalendarTime.At(At("2026-12-11T14:00:00Z")), CalendarTime.At(At("2026-12-11T15:00:00Z"))));
        CalendarEventEditorViewModel editor = seam.Calendar.Editor!;
        editor.Summary = "Planning";
        CalendarEventEditResult result = await seam.SaveAsync(editor);

        Assert.Equal(CalendarEditOutcome.Queued, result.Outcome);
        Assert.False(seam.Calendar.IsEditorOpen);
        Assert.Contains("Planning", await seam.ShownTitlesAsync());

        await seam.SendAsync();
        Assert.Contains(await seam.ServerFilesAsync(), text => SummaryOf(text) == "Planning");
    });

    [Fact]
    public Task An_exception_edited_in_the_editor_for_this_occurrence_and_then_for_all_occurrences_reaches_the_server() => RunAsync(async seam =>
    {
        seam.Calendar.GoNext();
        await seam.ReloadAsync();
        CalendarEventItemViewModel moved = seam.Item("Standup (moved)");

        Assert.True(await seam.Calendar.EditAsync(moved));
        CalendarEventEditorViewModel editor = seam.Calendar.Editor!;
        editor.Location = "Room 5";
        CalendarEventEditResult once = await seam.SaveAsync(editor, CalendarEditScope.ThisOccurrence);
        Assert.Equal(CalendarEditOutcome.Queued, once.Outcome);
        await seam.SendAsync();

        string weekly = await seam.ServerFileAsync("weekly.ics");
        Assert.Equal(["LOCATION:Room 5"], Lines(weekly, "LOCATION"));
        Assert.Equal(["SUMMARY:Standup", "SUMMARY:Standup (moved)"], Lines(weekly, "SUMMARY"));

        await seam.ReloadAsync();
        Assert.True(await seam.Calendar.EditAsync(seam.Item("Standup (moved)")));
        editor = seam.Calendar.Editor!;
        editor.Summary = "Daily sync";
        CalendarEventEditResult all = await seam.SaveAsync(editor, CalendarEditScope.AllOccurrences);
        Assert.Equal(CalendarEditOutcome.Queued, all.Outcome);
        await seam.SendAsync();

        weekly = await seam.ServerFileAsync("weekly.ics");
        Assert.Equal(["SUMMARY:Daily sync", "SUMMARY:Daily sync"], Lines(weekly, "SUMMARY"));
        Assert.Equal(["RRULE:FREQ=WEEKLY;COUNT=4"], Lines(weekly, "RRULE"));
    });

    [Fact]
    public Task Keyboard_moves_in_every_scope_reach_the_server() => RunAsync(async seam =>
    {
        // 不重複的事件：不詢問範圍
        seam.Calendar.Select(seam.Item("Review"));
        Assert.True(await seam.MoveAsync(CalendarKeyMove.Later));
        await seam.SendAsync();
        Assert.Equal(["DTSTART:20261210T091500Z"], Lines(await seam.ServerFileAsync("personal.ics"), "DTSTART"));

        // 系列的第一次：所有的發生，例外的識別一起平移
        await seam.ReloadAsync();
        seam.Calendar.Select(seam.Item("Standup"));
        Assert.True(await seam.MoveAsync(CalendarKeyMove.Later, CalendarEditScope.AllOccurrences));
        await seam.SendAsync();
        string weekly = await seam.ServerFileAsync("weekly.ics");
        Assert.Equal(["DTSTART:20261207T091500Z", "DTSTART:20261214T110000Z"], Lines(weekly, "DTSTART"));
        Assert.Equal(["RECURRENCE-ID:20261214T091500Z"], Lines(weekly, "RECURRENCE-ID"));

        // 第三次：這一次及之後（分割成兩個資源）
        seam.Calendar.GoNext();
        seam.Calendar.GoNext();
        await seam.ReloadAsync();
        seam.Calendar.Select(seam.Item("Standup"));
        Assert.True(await seam.MoveAsync(CalendarKeyMove.Later, CalendarEditScope.ThisAndFollowing));
        await seam.SendAsync();
        IReadOnlyList<string> files = await seam.ServerFilesAsync();
        Assert.Equal(3, files.Count);
        Assert.Contains(files, text => Lines(text, "DTSTART").Contains("DTSTART:20261221T093000Z"));

        // 剩下的部分的下一次：只有這一次
        seam.Calendar.GoNext();
        await seam.ReloadAsync();
        seam.Calendar.Select(seam.Item("Standup"));
        Assert.True(await seam.MoveAsync(CalendarKeyMove.Later, CalendarEditScope.ThisOccurrence));
        await seam.SendAsync();
        Assert.Contains(await seam.ServerFilesAsync(), text => Lines(text, "DTSTART").Contains("DTSTART:20261228T094500Z") && Lines(text, "RECURRENCE-ID").Count == 1);
    });

    [Fact]
    public Task Dragging_between_the_all_day_row_and_the_time_grid_reaches_the_server() => RunAsync(async seam =>
    {
        CalendarEventItemViewModel review = seam.Item("Review");
        var day = new DateOnly(2026, 12, 10);
        CalendarMoveTimes toAllDay = CalendarMoves.ForDrag(
            review.Occurrence,
            CalendarDragKind.Move,
            new CalendarDropPoint(CalendarDropArea.TimeGrid, day, 9 * 60),
            new CalendarDropPoint(CalendarDropArea.AllDayRow, day.AddDays(1)),
            fine: false,
            seam.Zones)!.Value;
        Assert.True(await seam.Calendar.MoveAsync(review, toAllDay));
        await seam.SendAsync();
        Assert.Equal(["DTSTART;VALUE=DATE:20261211"], Lines(await seam.ServerFileAsync("personal.ics"), "DTSTART"));

        await seam.ReloadAsync();
        CalendarEventItemViewModel allDay = seam.Item("Review");
        CalendarMoveTimes toTimed = CalendarMoves.ForDrag(
            allDay.Occurrence,
            CalendarDragKind.Move,
            new CalendarDropPoint(CalendarDropArea.AllDayRow, day.AddDays(1)),
            new CalendarDropPoint(CalendarDropArea.TimeGrid, day.AddDays(1), 13 * 60),
            fine: false,
            seam.Zones)!.Value;
        Assert.True(await seam.Calendar.MoveAsync(allDay, toTimed));
        await seam.SendAsync();
        string personal = await seam.ServerFileAsync("personal.ics");
        Assert.Single(Lines(personal, "DTSTART"));
        Assert.StartsWith("DTSTART", Lines(personal, "DTSTART")[0], StringComparison.Ordinal);
        Assert.EndsWith("20261211T130000Z", Lines(personal, "DTSTART")[0], StringComparison.Ordinal);
    });

    [Fact]
    public Task Deleting_from_the_view_then_undoing_and_redoing_reaches_the_server() => RunAsync(async seam =>
    {
        Assert.True(await seam.Calendar.DeleteAsync(seam.Item("Review")));
        Assert.DoesNotContain("Review", await seam.ShownTitlesAsync());
        await seam.SendAsync();
        Assert.DoesNotContain(await seam.ServerFilesAsync(), text => SummaryOf(text) == "Review");

        Assert.NotNull(await seam.Undo.UndoAsync(cancellationToken: _cancellationToken));
        Assert.Contains("Review", await seam.ShownTitlesAsync());
        await seam.SendAsync();
        Assert.Contains(await seam.ServerFilesAsync(), text => SummaryOf(text) == "Review");

        Assert.NotNull(await seam.Undo.RedoAsync(_cancellationToken));
        await seam.SendAsync();
        Assert.DoesNotContain(await seam.ServerFilesAsync(), text => SummaryOf(text) == "Review");
    });

    private static DateTimeOffset At(string value) => DateTimeOffset.Parse(value, CultureInfo.InvariantCulture);

    private static IReadOnlyList<string> Lines(string text, string name) => CalendarFiles.Lines(text, name);

    private static string? SummaryOf(string text) => Lines(text, "SUMMARY:") is [string first, ..] ? first["SUMMARY:".Length..] : null;

    /// <summary>每週一 09:00（UTC）的系列，從 2026-12-07 起共 4 次，沒有主辦人（我是主辦人）；2026-12-14 那一次移到 11:00。</summary>
    private static string Weekly() =>
        "BEGIN:VCALENDAR\r\nVERSION:2.0\r\nPRODID:-//Other//Client//EN\r\nBEGIN:VEVENT\r\nUID:weekly-seam"
        + "\r\nDTSTAMP:20261201T000000Z\r\nSEQUENCE:0\r\nDTSTART:20261207T090000Z\r\nDTEND:20261207T100000Z\r\nRRULE:FREQ=WEEKLY;COUNT=4\r\nSUMMARY:Standup"
        + "\r\nEND:VEVENT\r\nBEGIN:VEVENT\r\nUID:weekly-seam\r\nDTSTAMP:20261201T000000Z\r\nSEQUENCE:0\r\nRECURRENCE-ID:20261214T090000Z"
        + "\r\nDTSTART:20261214T110000Z\r\nDTEND:20261214T120000Z\r\nSUMMARY:Standup (moved)\r\nEND:VEVENT\r\nEND:VCALENDAR\r\n";

    /// <summary>2026-12-10 09:00 ～ 10:00（UTC）的個人事件。</summary>
    private static string Personal() =>
        "BEGIN:VCALENDAR\r\nVERSION:2.0\r\nPRODID:-//Other//Client//EN\r\nBEGIN:VEVENT\r\nUID:personal-seam"
        + "\r\nDTSTAMP:20261201T000000Z\r\nSEQUENCE:0\r\nDTSTART:20261210T090000Z\r\nDTEND:20261210T100000Z\r\nSUMMARY:Review"
        + "\r\nEND:VEVENT\r\nEND:VCALENDAR\r\n";

    /// <summary>在單一執行緒的同步內容中建立環境並執行測試本體，結束時釋放。</summary>
    private Task RunAsync(Func<Seam, Task> body)
    {
        CancellationToken token = _cancellationToken;
        RadicaleServer server = fixture.Server;
        return Task.Factory.StartNew(
            () => SingleThreadContext.Run(async () =>
            {
                await using Seam seam = await Seam.CreateAsync(server, token);
                await body(seam);
            }),
            token,
            TaskCreationOptions.LongRunning,
            TaskScheduler.Default);
    }

    /// <summary>真正的檢視模型與編輯器，接上真正的編輯服務、儲存、展開與 Radicale。</summary>
    private sealed class Seam : IAsyncDisposable
    {
        private readonly CalendarRadicaleEnvironment _environment;
        private readonly CalendarOccurrenceQuery _occurrences;
        private readonly Uri _calendar;
        private readonly CancellationToken _token;

        private Seam(CalendarRadicaleEnvironment environment, CalendarOccurrenceQuery occurrences, CalendarViewModel calendar, CalendarTimeZoneCatalog zones, Uri uri, CancellationToken token)
        {
            _environment = environment;
            _occurrences = occurrences;
            Calendar = calendar;
            Zones = zones;
            _calendar = uri;
            _token = token;
        }

        public CalendarViewModel Calendar { get; }

        public CalendarTimeZoneCatalog Zones { get; }

        public CalendarEditingService Undo => _environment.Editing;

        public List<string> Notices { get; } = [];

        public static async Task<Seam> CreateAsync(RadicaleServer server, CancellationToken token)
        {
            CalendarRadicaleEnvironment environment = await CalendarRadicaleEnvironment.CreateAsync(server);
            Uri work = await server.CreateCalendarAsync(environment.Dav, "work", "Work", token);
            await server.PutAsync(environment.Dav, new Uri(work, "weekly.ics"), Weekly(), "text/calendar", token);
            await server.PutAsync(environment.Dav, new Uri(work, "personal.ics"), Personal(), "text/calendar", token);
            await environment.EnableAndSyncAsync();

            var time = new FixedTime(Now);
            var zones = new CalendarTimeZoneCatalog(time);
            var confirmations = new ConfirmationService(new AlwaysYes());
            List<string> notices = [];
            List<Exception> failures = [];
            var editor = new CalendarEventEditorFactory(new CalendarEditorServices(environment.Editing, zones, new NoSuggestions(), confirmations, time)
            {
                ShowNotice = notices.Add,
                ReportFailure = failures.Add,
            });
            var occurrences = new CalendarOccurrenceQuery(environment.Store, environment.Directory, new CalendarExpansionCache(), time, NullLogger<CalendarOccurrenceQuery>.Instance);
            var calendar = new CalendarViewModel(new CalendarServices(
                occurrences,
                environment.Directory,
                environment.Directory,
                environment.Sync,
                new NoDetails(),
                new OneAccount(environment.Account, environment.Me),
                new WorkspaceContext(new MailboxView(MailboxViewKind.UnifiedInbox)),
                time,
                SynchronizationContext.Current!)
            {
                FirstDayOfWeek = DayOfWeek.Sunday,
                Editor = editor,
                Editing = environment.Editing,
                TimeZones = zones,
                Undo = environment.Editing,
                Confirmations = confirmations,
                ShowNotice = notices.Add,
                ReportFailure = exception => throw new InvalidOperationException("The calendar view reported a failure.", exception),
            });
            var seam = new Seam(environment, occurrences, calendar, zones, work, token);
            seam.Notices.AddRange(notices);
            await calendar.ActivateAsync(token);
            await calendar.CurrentCalendarsLoad;
            calendar.Open();
            await calendar.CurrentLoad;
            return seam;
        }

        public CalendarEventItemViewModel Item(string title) => Calendar.Items.First(item => item.Title == title);

        /// <summary>重新查詢目前的期間並等它完成。</summary>
        public async Task ReloadAsync()
        {
            Calendar.Open();
            await Calendar.CurrentLoad;
        }

        /// <summary>儲存編輯器；重複的事件以 <paramref name="scope"/> 回答範圍的詢問。傳回編輯服務的結果。</summary>
        public async Task<CalendarEventEditResult> SaveAsync(CalendarEventEditorViewModel editor, CalendarEditScope? scope = null)
        {
            CalendarEventEditResult? result = null;
            editor.Saved += (_, e) => result = e.Result;
            Task saving = editor.SaveCommand.ExecuteAsync(null);
            if (scope is { } chosen)
            {
                await WaitAsync(() => editor.ScopePrompt.IsOpen);
                editor.ScopePrompt.Choose(chosen);
            }

            await saving;
            return result ?? throw new InvalidOperationException("The editor did not save: " + string.Join(" | ", Notices));
        }

        /// <summary>以鍵盤移動選取的事件；重複的事件以 <paramref name="scope"/> 回答範圍的詢問。</summary>
        public async Task<bool> MoveAsync(CalendarKeyMove move, CalendarEditScope? scope = null)
        {
            Task<bool> moving = Calendar.MoveSelectedAsync(move);
            if (scope is { } chosen)
            {
                await WaitAsync(() => Calendar.ScopePrompt.IsOpen);
                Calendar.ScopePrompt.Choose(chosen);
            }

            return await moving;
        }

        /// <summary>目前期間在本機顯示的標題（直接查詢，不經過檢視）。</summary>
        public async Task<IReadOnlyList<string>> ShownTitlesAsync()
        {
            var window = new CalendarWindow(Now.AddDays(-14), Now.AddDays(28));
            IReadOnlyList<CalendarOccurrence> shown = await _occurrences.GetOccurrencesAsync(window, new CalendarOccurrenceFilter(), _token);
            return [.. shown.Select(occurrence => occurrence.Summary)];
        }

        /// <summary>送出待送出的修改並同步：沒有留下的意圖，也沒有任何需要處理（已分歧、被拒或放棄）。</summary>
        public async Task SendAsync()
        {
            CalendarSyncStatus status = await _environment.Sync.RunOnceAsync(_environment.Account, _token);
            Assert.Equal(CalendarSyncState.Idle, status.State);
            Assert.Empty(await _environment.QueryAsync<long>("SELECT id FROM calendar_change WHERE state = 'pending'"));
            Assert.Empty(await _environment.Writes.GetProblemsAsync(_token));
        }

        public async Task<string> ServerFileAsync(string name)
        {
            DavResourceResult result = await _environment.GetAsync(new Uri(_calendar, name));
            Assert.Equal(DavResourceOutcome.Succeeded, result.Outcome);
            return result.Content!;
        }

        public async Task<IReadOnlyList<string>> ServerFilesAsync()
        {
            List<string> files = [];
            foreach (Uri resource in await _environment.ListAsync(_calendar))
            {
                files.Add((await _environment.GetAsync(resource)).Content!);
            }

            return files;
        }

        public async ValueTask DisposeAsync()
        {
            Calendar.Dispose();
            _occurrences.Dispose();
            await _environment.DisposeAsync();
        }

        private static async Task WaitAsync(Func<bool> condition)
        {
            for (int attempt = 0; attempt < 200 && !condition(); attempt++)
            {
                await Task.Delay(10);
            }

            Assert.True(condition(), "The scope prompt did not open.");
        }
    }

    /// <summary>
    /// 單一執行緒的同步內容：送到這裡的工作依序在同一個執行緒上執行，直到本體完成。檢視模型的介面工作與測試本體的接續都在這裡，
    /// 與介面執行緒相同不會同時執行。
    /// </summary>
    private sealed class SingleThreadContext : SynchronizationContext
    {
        private readonly BlockingCollection<(SendOrPostCallback Callback, object? State)> _queue = [];

        public static void Run(Func<Task> body)
        {
            SynchronizationContext? previous = Current;
            var context = new SingleThreadContext();
            SetSynchronizationContext(context);
            try
            {
                Task task = body();
                task.ContinueWith(_ => context._queue.CompleteAdding(), TaskScheduler.Default);
                foreach ((SendOrPostCallback callback, object? state) in context._queue.GetConsumingEnumerable())
                {
                    callback(state);
                }

                task.GetAwaiter().GetResult();
            }
            finally
            {
                SetSynchronizationContext(previous);
            }
        }

        public override void Post(SendOrPostCallback d, object? state)
        {
            if (!_queue.IsAddingCompleted)
            {
                _queue.Add((d, state));
            }
        }

        public override void Send(SendOrPostCallback d, object? state) => throw new NotSupportedException("Sending synchronously would block the test thread.");

        public override SynchronizationContext CreateCopy() => this;
    }

    private sealed class FixedTime(DateTimeOffset now) : TimeProvider
    {
        public override DateTimeOffset GetUtcNow() => now;

        public override TimeZoneInfo LocalTimeZone => TimeZoneInfo.Utc;
    }

    private sealed class AlwaysYes : IConfirmationPresenter
    {
        public Task<ConfirmationResult> ShowAsync(ConfirmationDialog dialog) => Task.FromResult(new ConfirmationResult(ConfirmationChoice.Primary, false));
    }

    private sealed class NoSuggestions : IRecipientSuggestions
    {
        public Task<IReadOnlyList<RecipientSuggestion>> FindAsync(IReadOnlyList<AccountId> accounts, string query, int limit, CancellationToken cancellationToken = default) =>
            Task.FromResult<IReadOnlyList<RecipientSuggestion>>([]);
    }

    private sealed class NoDetails : ICalendarEventDetailsSource
    {
        public Task<CalendarEventDetails?> GetAsync(CalendarOccurrence occurrence, CancellationToken cancellationToken = default) => Task.FromResult<CalendarEventDetails?>(null);
    }

    private sealed class OneAccount(AccountId account, string address) : IMailboxDirectory
    {
        public event EventHandler? Changed
        {
            add { }
            remove { }
        }

        public ValueTask<MailboxDirectory> GetAsync(CancellationToken cancellationToken) =>
            ValueTask.FromResult(new MailboxDirectory([new AccountFolders(new Account(account, "Work", address, 1), [])], new Dictionary<MailboxViewKind, FolderCounts>()));
    }
}
