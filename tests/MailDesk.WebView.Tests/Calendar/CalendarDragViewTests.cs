using System.Globalization;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Threading;
using MailDesk.Core.Calendar;
using MailDesk.Infrastructure.Calendar.TimeZones;
using MailDesk.Presentation.Calendar;
using MailDesk.Presentation.Feedback;
using MailDesk.Presentation.Localization;
using MailDesk.WebView.Tests.Accessibility;
using MailDesk.WebView.Tests.Calendar.Editing;
using MailDesk.WebView.Tests.Localization;
using MailDesk.WebView.Tests.WebRegion;

namespace MailDesk.WebView.Tests.Calendar;

/// <summary>
/// 行事曆檢視的拖曳在行程內承載（畫面之外、不啟用）：點擊判斷、預覽、放下之後交給檢視模型、Esc 取消、來賓不能拖曳、框選建立事件，
/// 以及新的按鈕與範圍的詢問的無障礙稽核與英文不截斷。指標的位置以檢視中的座標直接交給檢視的拖曳方法
/// （模擬的滑鼠事件沒有座標），不送出作業系統層級的輸入、不擷取螢幕。
/// </summary>
public sealed class CalendarDragViewTests
{
    private const double HourHeight = 48;

    [Fact]
    public async Task Dragging_an_event_down_two_hours_previews_the_new_time_and_moves_it_on_release()
    {
        await RegionApp.InvokeAsync(async _ =>
        {
            var editing = new ViewEditing();
            await using CalendarScreen screen = await OpenAsync(editing);
            CalendarEventItemViewModel item = Item(screen, "Design review");
            Point start = CenterOf(screen, item);
            Assert.Equal(CalendarEventRole.Organizer, await screen.Calendar.GetRoleAsync(item));

            Press(screen, start);
            Move(screen, start + new Vector(0, 2 * HourHeight));

            Assert.True(IsDragging(screen));
            FrameworkElement preview = Named(screen, "DragPreview");
            Assert.Equal(Visibility.Visible, preview.Visibility);
            Assert.Contains("12:00", ((TextBlock)Named(screen, "DragHint")).Text, StringComparison.Ordinal);

            await Release(screen, start + new Vector(0, 2 * HourHeight));

            CalendarUpdateRequest request = Assert.Single(editing.Updated);
            Assert.Equal(new DateTimeOffset(2026, 12, 22, 12, 0, 0, TimeSpan.FromHours(8)), request.Changed.Start.Instant);
            Assert.Equal(new DateTimeOffset(2026, 12, 22, 13, 30, 0, TimeSpan.FromHours(8)), request.Changed.End.Instant);
            Assert.Equal(Visibility.Collapsed, preview.Visibility);
            Assert.False(IsDragging(screen));
        });
    }

    [Fact]
    public async Task The_point_under_the_pointer_maps_to_the_day_and_time_of_the_grid_the_all_day_row_and_the_month()
    {
        await RegionApp.InvokeAsync(async _ =>
        {
            await using CalendarScreen screen = await OpenAsync(new ViewEditing());
            CalendarEventItemViewModel item = Item(screen, "Design review");
            Point center = CenterOf(screen, item);

            CalendarDropPoint grid = DropPointAt(screen, center)!.Value;
            Assert.Equal((CalendarDropArea.TimeGrid, new DateOnly(2026, 12, 22)), (grid.Area, grid.Date));
            Assert.InRange(grid.Minute, 10 * 60, (11 * 60) + 30);

            FrameworkElement allDay = Named(screen, "AllDay");
            Point inAllDay = allDay.TranslatePoint(new Point((allDay.ActualWidth / 7 * 4) + 5, allDay.ActualHeight / 2), Named(screen, "ViewArea"));
            Assert.Equal(new CalendarDropPoint(CalendarDropArea.AllDayRow, new DateOnly(2026, 12, 24)), DropPointAt(screen, inAllDay));

            screen.Calendar.Mode = CalendarViewMode.Month;
            await screen.SettleAsync();
            FrameworkElement month = Named(screen, "MonthCells");
            double cellWidth = month.ActualWidth / 7;
            double cellHeight = month.ActualHeight / screen.Calendar.MonthWeeks;
            Point cell = month.TranslatePoint(new Point((cellWidth * 2) + 5, (cellHeight * 3) + 5), Named(screen, "ViewArea"));
            Assert.Equal(new CalendarDropPoint(CalendarDropArea.MonthCell, screen.Calendar.MonthCells[(3 * 7) + 2].Date), DropPointAt(screen, cell));
        });
    }

    [Fact]
    public async Task Dragging_a_timed_event_to_the_all_day_row_makes_it_an_all_day_event()
    {
        await RegionApp.InvokeAsync(async _ =>
        {
            var editing = new ViewEditing();
            await using CalendarScreen screen = await OpenAsync(editing);
            CalendarEventItemViewModel item = Item(screen, "Design review");
            Point start = CenterOf(screen, item);
            await screen.Calendar.GetRoleAsync(item);
            FrameworkElement allDay = Named(screen, "AllDay");
            Point target = allDay.TranslatePoint(new Point((allDay.ActualWidth / 7 * 3) + 5, allDay.ActualHeight / 2), Named(screen, "ViewArea"));

            Press(screen, start);
            Move(screen, start + new Vector(0, 10));
            Move(screen, target);
            Assert.Equal(Visibility.Visible, Named(screen, "DragPreview").Visibility);
            await Release(screen, target);

            CalendarUpdateRequest request = Assert.Single(editing.Updated);
            Assert.Equal(CalendarTime.OnDate(new DateOnly(2026, 12, 23)), request.Changed.Start);
            Assert.Equal(CalendarTime.OnDate(new DateOnly(2026, 12, 24)), request.Changed.End);
            Assert.Null(request.Changed.TimeZone);
        });
    }

    [Fact]
    public async Task Escape_cancels_the_drag_and_nothing_changes()
    {
        await RegionApp.InvokeAsync(async _ =>
        {
            var editing = new ViewEditing();
            await using CalendarScreen screen = await OpenAsync(editing);
            CalendarEventItemViewModel item = Item(screen, "Design review");
            Point start = CenterOf(screen, item);
            await screen.Calendar.GetRoleAsync(item);

            Press(screen, start);
            Move(screen, start + new Vector(0, HourHeight));
            Assert.True(IsDragging(screen));
            var area = Named(screen, "ViewArea");
            area.RaiseEvent(new KeyEventArgs(Keyboard.PrimaryDevice, PresentationSource.FromVisual(area)!, 0, Key.Escape) { RoutedEvent = Keyboard.PreviewKeyDownEvent });

            Assert.False(IsDragging(screen));
            Assert.Equal(Visibility.Collapsed, Named(screen, "DragPreview").Visibility);
            await Release(screen, start + new Vector(0, HourHeight));
            Assert.Empty(editing.Updated);
        });
    }

    [Fact]
    public async Task Events_i_am_a_guest_of_do_not_start_a_drag()
    {
        await RegionApp.InvokeAsync(async _ =>
        {
            var editing = new ViewEditing { Role = CalendarEventRole.Guest };
            await using CalendarScreen screen = await OpenAsync(editing);
            CalendarEventItemViewModel item = Item(screen, "Design review");
            Point start = CenterOf(screen, item);
            Assert.Equal(CalendarEventRole.Guest, await screen.Calendar.GetRoleAsync(item));

            Press(screen, start);
            Move(screen, start + new Vector(0, HourHeight));

            Assert.False(IsDragging(screen));
            Assert.Equal(Visibility.Collapsed, Named(screen, "DragPreview").Visibility);
        });
    }

    [Fact]
    public async Task The_top_edge_of_the_part_after_midnight_moves_the_event_instead_of_changing_its_start()
    {
        await RegionApp.InvokeAsync(async _ =>
        {
            var editing = new ViewEditing();
            await using CalendarScreen screen = await OpenAsync(editing);
            ((ScrollViewer)Named(screen, "TimeScroll")).ScrollToVerticalOffset(0);
            await screen.SettleAsync();
            CalendarEventItemViewModel train = Item(screen, "Night train");
            Assert.Equal(CalendarEventRole.Organizer, await screen.Calendar.GetRoleAsync(train));

            // 12 月 25 日 22:00 到隔天 03:00：隔天那一段的上緣是午夜，不是事件的開始
            FrameworkElement grid = Named(screen, "TimedEvents");
            Button afterMidnight = AuditHost.Descendants(grid).OfType<Button>()
                .Single(button => button.IsVisible && ReferenceEquals(button.DataContext, train) && button.TranslatePoint(new Point(0, 0), grid).Y < 1);
            Point top = afterMidnight.TranslatePoint(new Point(afterMidnight.ActualWidth / 2, 2), Named(screen, "ViewArea"));

            Press(screen, top);
            Move(screen, top + new Vector(0, HourHeight));
            await Release(screen, top + new Vector(0, HourHeight));

            CalendarUpdateRequest request = Assert.Single(editing.Updated);
            Assert.Equal(new DateTimeOffset(2026, 12, 25, 23, 0, 0, TimeSpan.FromHours(8)), request.Changed.Start.Instant);
            Assert.Equal(new DateTimeOffset(2026, 12, 26, 4, 0, 0, TimeSpan.FromHours(8)), request.Changed.End.Instant);
        });
    }

    [Fact]
    public async Task Dragging_an_event_while_the_editor_is_open_does_not_start_and_nothing_changes()
    {
        await RegionApp.InvokeAsync(async _ =>
        {
            var editing = new ViewEditing();
            await using CalendarScreen screen = await OpenAsync(editing, editor: CalendarEditorScreen.CreateFactory(new CalendarEditorScreen.Editing()));
            Assert.True(await screen.Calendar.NewEventAsync());
            await screen.SettleAsync();
            CalendarEventItemViewModel item = Item(screen, "Design review");
            Point start = CenterOf(screen, item);
            Assert.Equal(CalendarEventRole.Organizer, await screen.Calendar.GetRoleAsync(item));

            Press(screen, start);
            Move(screen, start + new Vector(0, 2 * HourHeight));

            Assert.False(IsDragging(screen));
            Assert.Equal(Visibility.Collapsed, Named(screen, "DragPreview").Visibility);
            await Release(screen, start + new Vector(0, 2 * HourHeight));
            Assert.Empty(editing.Updated);
            Assert.True(screen.Calendar.IsEditorOpen);
        });
    }

    [Fact]
    public async Task Selecting_empty_time_opens_a_new_event_for_that_range()
    {
        await RegionApp.InvokeAsync(async _ =>
        {
            await using CalendarScreen screen = await OpenAsync(new ViewEditing(), editor: CalendarEditorScreen.CreateFactory(new CalendarEditorScreen.Editing()));

            // 星期一 10:00 到 11:30（那段時間沒有事件，在捲動之後看得到的範圍中）
            FrameworkElement grid = Named(screen, "TimedEvents");
            FrameworkElement area = Named(screen, "ViewArea");
            double dayWidth = grid.ActualWidth / 7;
            Point from = grid.TranslatePoint(new Point(dayWidth + 10, 10 * HourHeight), area);
            Point to = grid.TranslatePoint(new Point(dayWidth + 10, 11.5 * HourHeight), area);

            Press(screen, from);
            Move(screen, to);
            Assert.True(IsDragging(screen));
            await Release(screen, to);
            await screen.Calendar.CurrentEditorChange;
            await screen.SettleAsync();

            Assert.NotNull(screen.Calendar.Editor);
            Assert.Equal(new DateTime(2026, 12, 21), screen.Calendar.Editor!.StartDate);
            Assert.Equal("10:00", screen.Calendar.Editor.StartTime);
            Assert.Equal("11:30", screen.Calendar.Editor.EndTime);
        });
    }

    [Fact]
    public async Task The_new_buttons_the_details_actions_and_the_scope_question_name_their_controls_for_assistive_technology()
    {
        await RegionApp.InvokeAsync(async _ =>
        {
            await using CalendarScreen screen = await OpenAsync(new ViewEditing { Recurring = true }, editor: CalendarEditorScreen.CreateFactory(new CalendarEditorScreen.Editing()));
            CalendarEventItemViewModel item = Item(screen, "Design review");
            screen.Calendar.Activate(item);
            await screen.SettleAsync();
            Assert.True(Named(screen, "NewEventButton").IsVisible);
            Assert.True(Named(screen, "EditEvent").IsVisible);
            Assert.True(Named(screen, "DeleteEvent").IsVisible);
            List<AutomationFinding> findings = [.. AutomationAudit.Inspect("calendar:details-actions", screen.Window)];

            Task<bool> moving = screen.Calendar.MoveAsync(item, new CalendarMoveTimes(
                CalendarTime.At(new DateTimeOffset(2026, 12, 22, 13, 0, 0, TimeSpan.FromHours(8))),
                CalendarTime.At(new DateTimeOffset(2026, 12, 22, 14, 30, 0, TimeSpan.FromHours(8)))));
            await WaitUntilAsync(() => screen.Calendar.ScopePrompt.IsOpen);
            await screen.SettleAsync();
            Assert.True(Named(screen, "ScopeOverlay").IsVisible);
            findings.AddRange(AutomationAudit.Inspect("calendar:scope", screen.Window));
            screen.Calendar.ScopePrompt.Cancel();
            Assert.False(await moving);

            Assert.True(
                findings.Count == 0,
                $"The automation tree has {findings.Count} accessibility problem(s):{Environment.NewLine}"
                    + string.Join(Environment.NewLine, findings.Select(finding => "  " + finding)));
        });
    }

    [Theory]
    [InlineData("en")]
    [InlineData("zh-TW")]
    public async Task The_new_buttons_and_the_scope_question_show_their_text_without_truncation(string culture)
    {
        await InCulture(culture, async () =>
        {
            await using CalendarScreen screen = await OpenAsync(new ViewEditing { Recurring = true }, editor: CalendarEditorScreen.CreateFactory(new CalendarEditorScreen.Editing()));
            var report = new TextFitReport();
            CalendarEventItemViewModel item = Item(screen, "Design review");
            screen.Calendar.Activate(item);
            await screen.SettleAsync();
            report.Add(TextFit.Inspect(screen.Window, "calendar/details-actions"));

            // 拖曳中的時間提示放在一天的欄中（週檢視最窄）
            Point start = CenterOf(screen, item);
            await screen.Calendar.GetRoleAsync(item);
            Press(screen, start);
            Move(screen, start + new Vector(0, HourHeight * 1.5));
            await screen.SettleAsync();
            Assert.True(Named(screen, "DragHint").IsVisible);
            report.Add(TextFit.Inspect(screen.Window, "calendar/drag-hint"));
            await Release(screen, start);
            screen.Calendar.ScopePrompt.Cancel();
            await screen.Calendar.CurrentChange;
            await screen.SettleAsync();

            Task<bool> moving = screen.Calendar.DeleteAsync(item);
            await WaitUntilAsync(() => screen.Calendar.ScopePrompt.IsOpen);
            await screen.SettleAsync();
            report.Add(TextFit.Inspect(screen.Window, "calendar/scope"));
            screen.Calendar.ScopePrompt.Cancel();
            await moving;

            Assert.True(report.Shown > 0, "No text was shown.");
            Assert.True(report.Truncated.Count == 0, $"{culture}: {report.Truncated.Count} truncated text(s):{Environment.NewLine}" + string.Join(Environment.NewLine, report.Truncated));
        });
    }

    /// <summary>開啟有編輯服務、時區（台北，與檢視的排版相同）、確認與復原的行事曆，捲到上午 9 點。</summary>
    private static async Task<CalendarScreen> OpenAsync(ViewEditing editing, Presentation.Calendar.Editing.CalendarEventEditorFactory? editor = null)
    {
        CalendarScreen screen = await CalendarScreen.OpenAsync(
            CalendarScreen.SampleWeek(),
            editor: editor,
            configure: services => services with
            {
                Editing = editing,
                TimeZones = new CalendarTimeZoneCatalog(new TaipeiTime()),
                Confirmations = new ConfirmationService(new Cancelling()),
            });
        ((ScrollViewer)Named(screen, "TimeScroll")).ScrollToVerticalOffset(9 * HourHeight);
        await screen.SettleAsync();
        return screen;
    }

    private static CalendarEventItemViewModel Item(CalendarScreen screen, string title) => screen.Calendar.Items.First(item => item.Title == title);

    /// <summary>事件在時間格中的元素的中心（檢視中的座標）。</summary>
    private static Point CenterOf(CalendarScreen screen, CalendarEventItemViewModel item)
    {
        FrameworkElement grid = Named(screen, "TimedEvents");
        Button chip = AuditHost.Descendants(grid).OfType<Button>().First(button => button.IsVisible && ReferenceEquals(button.DataContext, item));
        return chip.TranslatePoint(new Point(chip.ActualWidth / 2, chip.ActualHeight / 2), Named(screen, "ViewArea"));
    }

    private static void Press(CalendarScreen screen, Point point) => AuditHost.Call(screen.View, "DragPress", point, 1);

    private static void Move(CalendarScreen screen, Point point) => AuditHost.Call(screen.View, "DragMove", point, false);

    private static Task Release(CalendarScreen screen, Point point) => (Task)AuditHost.Call(screen.View, "DragRelease", point)!;

    private static bool IsDragging(CalendarScreen screen) =>
        (bool)screen.View.GetType().GetProperty("IsDragging", System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.NonPublic)!.GetValue(screen.View)!;

    private static CalendarDropPoint? DropPointAt(CalendarScreen screen, Point point) => (CalendarDropPoint?)AuditHost.Call(screen.View, "DropPointAt", point);

    private static FrameworkElement Named(CalendarScreen screen, string name) => (FrameworkElement)screen.View.FindName(name);

    private static async Task WaitUntilAsync(Func<bool> condition)
    {
        for (int attempt = 0; attempt < 200 && !condition(); attempt++)
        {
            await Task.Delay(10);
        }

        Assert.True(condition(), "The condition was not reached.");
    }

    /// <summary>以指定的介面文化執行（執行緒本身的文化，繫結與版面才會使用它）；結束時還原。</summary>
    private static async Task InCulture(string culture, Func<Task> action)
    {
        CultureInfo interfaceCulture = CultureInfo.GetCultureInfo(culture);
        (CultureInfo Ui, CultureInfo Format) original = await SetThreadCultureAsync(interfaceCulture, InterfaceCulture.FormattingCulture(interfaceCulture));
        try
        {
            await RegionApp.InvokeAsync(async _ => await action());
        }
        finally
        {
            await SetThreadCultureAsync(original.Ui, original.Format);
        }
    }

    private static async Task<(CultureInfo Ui, CultureInfo Format)> SetThreadCultureAsync(CultureInfo ui, CultureInfo format)
    {
        Dispatcher dispatcher = await RegionApp.Invoke(_ => Dispatcher.CurrentDispatcher);
        Task<(CultureInfo, CultureInfo)> set;
        using (ExecutionContext.SuppressFlow())
        {
            set = dispatcher.InvokeAsync(() =>
            {
                (CultureInfo, CultureInfo) previous = (CultureInfo.CurrentUICulture, CultureInfo.CurrentCulture);
                CultureInfo.CurrentUICulture = ui;
                CultureInfo.CurrentCulture = format;
                return previous;
            }).Task;
        }

        return await set;
    }

    /// <summary>台北的固定時間（與檢視的排版同一個位移，沒有日光節約時間）。</summary>
    private sealed class TaipeiTime : TimeProvider
    {
        public override TimeZoneInfo LocalTimeZone => TimeZoneInfo.FindSystemTimeZoneById("Taipei Standard Time");

        public override DateTimeOffset GetUtcNow() => CalendarScreen.Now.ToUniversalTime();
    }

    private sealed class Cancelling : IConfirmationPresenter
    {
        public Task<ConfirmationResult> ShowAsync(ConfirmationDialog dialog) => Task.FromResult(ConfirmationResult.Cancelled);
    }

    /// <summary>編輯服務的替身：每個事件以它的發生的值載入，角色由測試決定；修改記在清單中，一律排入。</summary>
    private sealed class ViewEditing : ICalendarEditing
    {
        private readonly Dictionary<CalendarResourceId, CalendarOccurrence> _occurrences = CalendarScreen.SampleWeek().ToDictionary(occurrence => occurrence.Resource);

        public CalendarEventRole Role { get; init; } = CalendarEventRole.Organizer;

        public bool Recurring { get; init; }

        public List<CalendarUpdateRequest> Updated { get; } = [];

        public Task<EditableCalendarEvent?> LoadAsync(CalendarResourceId resource, CalendarTime? occurrence, CancellationToken cancellationToken = default) =>
            Task.FromResult(_occurrences.TryGetValue(resource, out CalendarOccurrence? found)
                ? new EditableCalendarEvent
                {
                    Resource = resource,
                    Calendar = found.Calendar,
                    Uid = found.Uid,
                    Occurrence = Recurring ? found.Start : null,
                    IsRecurring = Recurring,
                    Role = Role,
                    CanSplit = true,
                    CanMoveSeriesDates = true,
                    Fields = new CalendarEventFields { Summary = found.Summary, Start = found.Start, End = found.End, TimeZone = found.IsAllDay ? null : "Asia/Taipei" },
                }
                : null);

        public Task<IReadOnlyList<CalendarInfo>> GetWritableCalendarsAsync(CancellationToken cancellationToken = default) => Task.FromResult<IReadOnlyList<CalendarInfo>>([]);

        public Task<CalendarId?> GetDefaultCalendarAsync(CancellationToken cancellationToken = default) => Task.FromResult<CalendarId?>(null);

        public Task<CalendarEventEditResult> CreateAsync(CalendarCreateRequest request, CancellationToken cancellationToken = default) => Queued();

        public Task<CalendarEventEditResult> UpdateAsync(CalendarUpdateRequest request, CancellationToken cancellationToken = default)
        {
            Updated.Add(request);
            return Queued();
        }

        public Task<CalendarEventEditResult> DeleteAsync(CalendarDeleteRequest request, CancellationToken cancellationToken = default) => Queued();

        public Task OverwriteAsync(CalendarChangeId change, CancellationToken cancellationToken = default) => Task.CompletedTask;

        private static Task<CalendarEventEditResult> Queued() => Task.FromResult(new CalendarEventEditResult(CalendarEditOutcome.Queued));
    }
}
