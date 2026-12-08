using MailDesk.Core.Calendar;
using MailDesk.Core.Invites;
using MailDesk.Presentation.Calendar;
using MailDesk.Presentation.Tests.Mailbox;

namespace MailDesk.Presentation.Tests.Calendar;

public sealed class CalendarViewModelTests : IDisposable
{
    private static readonly DateOnly Today = new(2026, 12, 24);

    private readonly CalendarHarness _harness = new();

    private CalendarViewModel Calendar => _harness.Calendar;

    public void Dispose() => _harness.Dispose();

    [Fact]
    public async Task Opening_shows_the_calendar_asks_for_a_sync_and_queries_the_visible_week_in_local_time()
    {
        _harness.Occurrences.Data.Add(CalendarData.Timed(CalendarData.Work, "站立會議", new DateTime(2026, 12, 24, 9, 0, 0), new DateTime(2026, 12, 24, 9, 15, 0)));

        await _harness.OpenAsync();

        Assert.True(_harness.Workspace.IsCalendarShown);
        Assert.True(Calendar.IsCurrent);
        Assert.Equal(1, _harness.Sync.ViewOpenedCalls);
        Assert.Equal(CalendarViewMode.Week, Calendar.DisplayedMode);
        Assert.Equal(
            new CalendarWindow(new DateTimeOffset(2026, 12, 20, 0, 0, 0, TimeSpan.FromHours(8)), new DateTimeOffset(2026, 12, 27, 0, 0, 0, TimeSpan.FromHours(8))),
            _harness.Occurrences.Windows[^1]);
        Assert.Equal(["站立會議"], Calendar.Items.Select(item => item.Title));
        Assert.Equal("2026/12/20 – 2026/12/26", Calendar.PeriodTitle);
        Assert.Equal(7, Calendar.Days.Count);
        Assert.Equal(4, Calendar.TodayIndex);
        Assert.Equal(15 * 60 + 30, Calendar.NowMinute);
    }

    [Fact]
    public async Task Opening_scrolls_the_week_to_an_hour_before_now_and_a_day_without_today_to_eight_in_the_morning()
    {
        List<double> scrolls = [];
        Calendar.ScrollRequested += (_, minute) => scrolls.Add(minute);
        await _harness.OpenAsync();

        Calendar.GoNext();
        await _harness.SettleAsync();

        Assert.Equal([14 * 60 + 30, 8 * 60], scrolls);
    }

    [Fact]
    public async Task Previous_next_and_today_move_the_period_and_switching_views_keeps_the_day()
    {
        await _harness.OpenAsync();

        Calendar.GoNext();
        await _harness.SettleAsync();
        Assert.Equal(new DateOnly(2026, 12, 27), Calendar.DisplayedPeriod.Start);

        Calendar.Mode = CalendarViewMode.Day;
        await _harness.SettleAsync();
        Assert.Equal(new CalendarPeriod(CalendarViewMode.Day, new DateOnly(2026, 12, 31), new DateOnly(2027, 1, 1)), Calendar.DisplayedPeriod);

        Calendar.Mode = CalendarViewMode.Month;
        await _harness.SettleAsync();
        Assert.Equal(new DateOnly(2026, 12, 1), Calendar.DisplayedPeriod.Start);
        Assert.Equal(35, Calendar.MonthCells.Count);
        Assert.Equal(5, Calendar.MonthWeeks);
        Assert.Equal("2026年12月", Calendar.PeriodTitle);

        Calendar.GoPrevious();
        await _harness.SettleAsync();
        Assert.Equal(new DateOnly(2026, 11, 1), Calendar.DisplayedPeriod.Start);

        Calendar.GoToday();
        await _harness.SettleAsync();
        Assert.Equal(new DateOnly(2026, 12, 1), Calendar.DisplayedPeriod.Start);
        Assert.Single(Calendar.MonthCells, cell => cell.IsToday && cell.Date == Today);
    }

    [Fact]
    public async Task The_week_starts_on_monday_when_the_culture_says_so()
    {
        using var harness = new CalendarHarness(DayOfWeek.Monday);

        await harness.OpenAsync();

        Assert.Equal(new DateOnly(2026, 12, 21), harness.Calendar.DisplayedPeriod.Start);

        Assert.Equal(System.Globalization.CultureInfo.CurrentCulture.DateTimeFormat.GetAbbreviatedDayName(DayOfWeek.Monday), harness.Calendar.WeekdayHeaders[0]);
    }

    [Fact]
    public async Task The_agenda_groups_thirty_days_by_date_skips_empty_days_and_loads_thirty_more()
    {
        _harness.Occurrences.Data.AddRange(
        [
            CalendarData.Timed(CalendarData.Work, "今天的會議", new DateTime(2026, 12, 24, 16, 0, 0), new DateTime(2026, 12, 24, 17, 0, 0)),
            CalendarData.AllDay(CalendarData.Family, "跨年", new DateOnly(2026, 12, 31), 2),
            CalendarData.Timed(CalendarData.Work, "下個月", new DateTime(2027, 2, 1, 10, 0, 0), new DateTime(2027, 2, 1, 11, 0, 0)),
        ]);
        await _harness.OpenAsync();

        Calendar.Mode = CalendarViewMode.Agenda;
        await _harness.SettleAsync();

        Assert.Equal(
            ["今天：2026年12月24日 星期四", "今天的會議", "2026年12月31日 星期四", "跨年", "2027年1月1日 星期五", "跨年"],
            Calendar.AgendaRows.Select(row => row.Header ?? row.Item!.Title));
        Assert.True(Calendar.LoadMoreCommand.CanExecute(null));

        Calendar.LoadMore();
        await _harness.SettleAsync();

        Assert.Equal(60, Calendar.DisplayedPeriod.DayCount);
        Assert.Equal("下個月", Calendar.AgendaRows[^1].Item!.Title);
    }

    [Fact]
    public async Task An_empty_agenda_says_there_are_no_events()
    {
        await _harness.OpenAsync();

        Calendar.Mode = CalendarViewMode.Agenda;
        await _harness.SettleAsync();

        Assert.Empty(Calendar.AgendaRows);
        Assert.Equal("這段期間沒有事件。", Calendar.AgendaEmptyText);
    }

    [Fact]
    public async Task The_week_lists_all_day_events_above_and_lays_out_timed_events_in_columns_split_at_midnight()
    {
        _harness.Occurrences.Data.AddRange(
        [
            CalendarData.AllDay(CalendarData.Family, "假期", new DateOnly(2026, 12, 24), 2),
            CalendarData.Timed(CalendarData.Work, "甲", new DateTime(2026, 12, 24, 9, 0, 0), new DateTime(2026, 12, 24, 11, 0, 0)),
            CalendarData.Timed(CalendarData.Work, "乙", new DateTime(2026, 12, 24, 10, 0, 0), new DateTime(2026, 12, 24, 12, 0, 0)),
            CalendarData.Timed(CalendarData.Work, "丙", new DateTime(2026, 12, 24, 12, 0, 0), new DateTime(2026, 12, 24, 13, 0, 0)),
            CalendarData.Timed(CalendarData.Team, "夜班", new DateTime(2026, 12, 25, 22, 0, 0), new DateTime(2026, 12, 26, 2, 0, 0)),
            CalendarData.Timed(CalendarData.Team, "提醒", new DateTime(2026, 12, 23, 8, 0, 0), new DateTime(2026, 12, 23, 8, 0, 0)),
        ]);

        await _harness.OpenAsync();

        Assert.Equal(["假期"], Calendar.Days[4].AllDay.Select(item => item.Title));
        Assert.Equal(["假期"], Calendar.Days[5].AllDay.Select(item => item.Title));
        Assert.Equal(1, Calendar.AllDayRows);
        Assert.Equal(
            ["提醒 3 480-500 0/1", "甲 4 540-660 0/2", "乙 4 600-720 1/2", "丙 4 720-780 0/1", "夜班 5 1320-1440 0/1", "夜班 6 0-120 0/1"],
            Calendar.Segments
                .OrderBy(segment => segment.DayIndex).ThenBy(segment => segment.StartMinute)
                .Select(segment => $"{segment.Item!.Title} {segment.DayIndex} {segment.StartMinute:0}-{segment.EndMinute:0} {segment.Slot.Column}/{segment.Slot.Columns}"));
        Assert.Equal("12月25日 下午10:00 – 12月26日 上午2:00", Calendar.Items.Single(item => item.Title == "夜班").TimeText);
    }

    [Fact]
    public async Task Too_many_overlapping_events_in_the_week_end_in_a_more_entry_that_opens_the_day_and_then_the_agenda()
    {
        for (int index = 0; index < 6; index++)
        {
            _harness.Occurrences.Data.Add(CalendarData.Timed(CalendarData.Work, $"重疊 {index}", new DateTime(2026, 12, 23, 9, 0, 0).AddMinutes(index * 10), new DateTime(2026, 12, 23, 11, 0, 0)));
        }

        for (int index = 0; index < 4; index++)
        {
            _harness.Occurrences.Data.Add(CalendarData.AllDay(CalendarData.Family, $"全天 {index}", new DateOnly(2026, 12, 23)));
        }

        await _harness.OpenAsync();

        CalendarTimedSegment[] wednesday = [.. Calendar.Segments.Where(segment => segment.DayIndex == 3)];
        Assert.Equal(["重疊 0 0/4", "重疊 1 1/4", "重疊 2 2/4", "還有 3 個 3/4"], wednesday.Select(segment => $"{segment.Item?.Title ?? segment.MoreText} {segment.Slot.Column}/{segment.Slot.Columns}"));
        Assert.Equal(new DateOnly(2026, 12, 23), wednesday[^1].Date);
        Assert.Equal(["全天 0", "全天 1"], Calendar.Days[3].AllDay.Select(item => item.Title));
        Assert.Equal("還有 2 個", Calendar.Days[3].AllDayMoreText);
        Assert.Equal(3, Calendar.AllDayRows);
        Assert.DoesNotContain(Calendar.Items, item => item.Title is "重疊 3" or "重疊 4" or "全天 2");

        Calendar.OpenOverflowCommand.Execute(new DateOnly(2026, 12, 23));
        await _harness.SettleAsync();
        Assert.Equal(new CalendarPeriod(CalendarViewMode.Day, new DateOnly(2026, 12, 23), new DateOnly(2026, 12, 24)), Calendar.DisplayedPeriod);
        Assert.Equal(6, Calendar.Segments.Count(segment => segment.Item is not null));

        Calendar.OpenOverflowCommand.Execute(new DateOnly(2026, 12, 23));
        await _harness.SettleAsync();
        Assert.Equal(CalendarViewMode.Agenda, Calendar.DisplayedMode);
        Assert.Equal(new DateOnly(2026, 12, 23), Calendar.DisplayedPeriod.Start);
    }

    [Fact]
    public async Task The_month_puts_all_day_and_multi_day_events_first_and_says_how_many_more_there_are()
    {
        for (int hour = 8; hour < 14; hour++)
        {
            _harness.Occurrences.Data.Add(CalendarData.Timed(CalendarData.Work, $"會議 {hour}", new DateTime(2026, 12, 10, hour, 0, 0), new DateTime(2026, 12, 10, hour, 30, 0)));
        }

        _harness.Occurrences.Data.Add(CalendarData.AllDay(CalendarData.Family, "出差", new DateOnly(2026, 12, 9), 3));
        await _harness.OpenAsync();

        Calendar.Mode = CalendarViewMode.Month;
        await _harness.SettleAsync();

        CalendarMonthCellViewModel cell = Calendar.MonthCells.Single(cell => cell.Date == new DateOnly(2026, 12, 10));
        Assert.Equal(["出差", "會議 8", "會議 9"], cell.Shown.Select(item => item.Title));
        Assert.Equal(4, cell.MoreCount);
        Assert.Equal("還有 4 個", cell.MoreText);
        Assert.Equal("2026年12月10日 星期四，7 個事件", cell.AutomationName);

        Calendar.MonthCellCapacity = 10;
        await _harness.SettleAsync();
        Assert.Null(Calendar.MonthCells.Single(cell => cell.Date == new DateOnly(2026, 12, 10)).MoreText);

        Calendar.OpenDay(new DateOnly(2026, 12, 10));
        await _harness.SettleAsync();
        Assert.Equal(new CalendarPeriod(CalendarViewMode.Day, new DateOnly(2026, 12, 10), new DateOnly(2026, 12, 11)), Calendar.DisplayedPeriod);
    }

    [Fact]
    public async Task Results_replace_the_previous_frame_only_when_they_arrive_and_older_results_are_dropped()
    {
        _harness.Occurrences.Data.Add(CalendarData.Timed(CalendarData.Work, "本週", new DateTime(2026, 12, 24, 9, 0, 0), new DateTime(2026, 12, 24, 10, 0, 0)));
        _harness.Occurrences.Data.Add(CalendarData.Timed(CalendarData.Work, "下週", new DateTime(2026, 12, 29, 9, 0, 0), new DateTime(2026, 12, 29, 10, 0, 0)));
        await _harness.OpenAsync();

        _harness.Occurrences.Hold();
        Calendar.GoNext();
        Task first = Calendar.CurrentLoad;
        Calendar.GoNext();

        Assert.True(Calendar.IsLoading);
        Assert.Equal(["本週"], Calendar.Items.Select(item => item.Title));
        Assert.Equal(new DateOnly(2026, 12, 20), Calendar.DisplayedPeriod.Start);

        _harness.Occurrences.Release();
        await first;
        await _harness.SettleAsync();

        Assert.False(Calendar.IsLoading);
        Assert.Equal(new DateOnly(2027, 1, 3), Calendar.DisplayedPeriod.Start);
        Assert.Empty(Calendar.Items);
    }

    [Fact]
    public async Task Hiding_a_calendar_writes_the_setting_and_its_events_leave_the_view()
    {
        _harness.Occurrences.Data.Add(CalendarData.Timed(CalendarData.Work, "工作的事", new DateTime(2026, 12, 24, 9, 0, 0), new DateTime(2026, 12, 24, 10, 0, 0)));
        _harness.Occurrences.Data.Add(CalendarData.Timed(CalendarData.Team, "團隊的事", new DateTime(2026, 12, 24, 9, 0, 0), new DateTime(2026, 12, 24, 10, 0, 0)));
        await _harness.OpenAsync();
        CalendarRowViewModel team = Calendar.AccountGroups.SelectMany(group => group.Calendars).Single(row => row.Name == "團隊");

        team.IsVisible = false;
        await _harness.SettleAsync();

        Assert.Equal(["hidden 2 True"], _harness.Directory.Calls);
        Assert.Equal(["工作的事"], Calendar.Items.Select(item => item.Title));
        Assert.False(Calendar.AccountGroups.SelectMany(group => group.Calendars).Single(row => row.Name == "團隊").IsVisible);

        Calendar.AccountGroups.SelectMany(group => group.Calendars).Single(row => row.Name == "團隊").IsVisible = true;
        await _harness.SettleAsync();
        Assert.Equal(["團隊的事", "工作的事"], Calendar.Items.Select(item => item.Title).Order(StringComparer.Ordinal));
    }

    [Fact]
    public async Task Calendars_are_grouped_by_account_and_an_account_without_calendar_sync_gets_the_hint()
    {
        await _harness.OpenAsync();

        Assert.Equal(["青嶼科技", "個人信箱"], Calendar.AccountGroups.Select(group => group.Name));
        CalendarAccountGroupViewModel work = Calendar.AccountGroups[0];
        CalendarAccountGroupViewModel personal = Calendar.AccountGroups[1];
        Assert.Equal(["工作", "團隊"], work.Calendars.Select(row => row.Name));
        Assert.Null(work.EnableHint);
        Assert.False(personal.IsSyncEnabled);
        Assert.Equal("在帳號設定中開啟行事曆同步", personal.EnableHint);
        Assert.True(personal.CanOpenSettings);

        Calendar.OpenAccountSettingsCommand.Execute(personal);
        Assert.Equal([Mail.Personal], _harness.SettingsOpened);
    }

    [Fact]
    public async Task The_view_shows_syncing_and_failing_calendar_sync()
    {
        await _harness.OpenAsync();
        Assert.Null(Calendar.SyncStatusText);

        _harness.Sync.Statuses.Add(new CalendarSyncStatus(Mail.Work, CalendarSyncState.Syncing));
        _harness.Sync.RaiseStatusChanged();
        await _harness.SettleAsync();
        Assert.Equal("正在同步行事曆…", Calendar.SyncStatusText);
        Assert.Equal("同步中", Calendar.AccountGroups[0].StatusText);

        _harness.Sync.Statuses[0] = new CalendarSyncStatus(Mail.Work, CalendarSyncState.Failed);
        _harness.Sync.RaiseStatusChanged();
        await _harness.SettleAsync();
        Assert.Equal("有帳號的行事曆無法同步", Calendar.SyncStatusText);
        Assert.Equal("無法同步", Calendar.AccountGroups[0].StatusText);

        Calendar.RefreshCommand.Execute(null);
        Assert.Equal(1, _harness.Sync.SyncNowCalls);
    }

    [Fact]
    public async Task Colors_come_from_the_calendar_or_its_identity_and_can_be_changed_and_restored()
    {
        await _harness.OpenAsync();
        CalendarRowViewModel work = Calendar.AccountGroups[0].Calendars[0];
        CalendarRowViewModel team = Calendar.AccountGroups[0].Calendars[1];

        Assert.Equal(new CalendarColor("#C02A5B", 2), work.Color);
        Assert.Equal(new CalendarColor(null, 3), team.Color);
        Assert.Equal(new CalendarColor(null, 1), CalendarColor.Of(CalendarData.WorkCalendar with { Id = new CalendarId(8), Color = "blue" }));

        await Calendar.SetColorAsync(team, "#2F7D32");
        await Calendar.RestoreColorAsync(work);
        await _harness.SettleAsync();

        Assert.Equal(["color 2 #2F7D32", "color 1 server"], _harness.Directory.Calls);
        Assert.Equal("#2F7D32", Calendar.AccountGroups[0].Calendars[1].Color.Hex);
    }

    [Fact]
    public async Task Arrow_keys_move_between_events_in_time_order_and_by_day()
    {
        _harness.Occurrences.Data.AddRange(
        [
            CalendarData.Timed(CalendarData.Work, "週一早", new DateTime(2026, 12, 21, 9, 0, 0), new DateTime(2026, 12, 21, 10, 0, 0)),
            CalendarData.Timed(CalendarData.Work, "週一午", new DateTime(2026, 12, 21, 13, 0, 0), new DateTime(2026, 12, 21, 14, 0, 0)),
            CalendarData.AllDay(CalendarData.Family, "週三全天", new DateOnly(2026, 12, 23)),
            CalendarData.Timed(CalendarData.Work, "週三早", new DateTime(2026, 12, 23, 8, 0, 0), new DateTime(2026, 12, 23, 9, 0, 0)),
        ]);
        await _harness.OpenAsync();

        Calendar.SelectNext();
        Assert.Equal("週一早", Calendar.SelectedItem?.Title);
        Assert.True(_harness.Item("週一早").IsSelected);
        Calendar.SelectNext();
        Calendar.SelectNext();
        Assert.Equal("週三全天", Calendar.SelectedItem?.Title);
        Assert.False(_harness.Item("週一早").IsSelected);
        Calendar.SelectNext();
        Calendar.SelectNext();
        Assert.Equal("週三早", Calendar.SelectedItem?.Title);

        Calendar.SelectPreviousDay();
        Assert.Equal("週一早", Calendar.SelectedItem?.Title);
        Calendar.SelectNextDay();
        Assert.Equal("週三全天", Calendar.SelectedItem?.Title);
        Calendar.SelectNextDay();
        Assert.Equal("週三全天", Calendar.SelectedItem?.Title);
    }

    [Fact]
    public async Task Enter_opens_the_details_of_the_selection_arrows_update_them_and_escape_closes_them_keeping_the_selection()
    {
        _harness.Occurrences.Data.Add(CalendarData.Timed(CalendarData.Work, "第一個", new DateTime(2026, 12, 24, 9, 0, 0), new DateTime(2026, 12, 24, 10, 0, 0)));
        _harness.Occurrences.Data.Add(CalendarData.Timed(CalendarData.Work, "第二個", new DateTime(2026, 12, 24, 11, 0, 0), new DateTime(2026, 12, 24, 12, 0, 0)));
        await _harness.OpenAsync();

        Assert.False(Calendar.OpenDetails());
        Calendar.SelectNext();
        Assert.False(Calendar.IsDetailsOpen);
        Assert.True(Calendar.OpenDetails());
        Assert.Equal("第一個", Calendar.Details?.Title);

        Calendar.SelectNext();
        Assert.Equal("第二個", Calendar.Details?.Title);

        Assert.True(Calendar.CloseDetails());
        Assert.False(Calendar.IsDetailsOpen);
        Assert.Equal("第二個", Calendar.SelectedItem?.Title);
        Assert.False(Calendar.CloseDetails());
    }

    [Fact]
    public async Task Clicking_an_event_selects_it_and_opens_its_details()
    {
        _harness.Occurrences.Data.Add(CalendarData.Timed(CalendarData.Work, "設計審查", new DateTime(2026, 12, 24, 9, 0, 0), new DateTime(2026, 12, 24, 10, 0, 0)));
        await _harness.OpenAsync();

        Calendar.ActivateItemCommand.Execute(_harness.Item("設計審查"));

        Assert.Equal("設計審查", Calendar.SelectedItem?.Title);
        Assert.True(Calendar.IsDetailsOpen);
    }

    [Fact]
    public async Task A_reload_keeps_the_same_occurrence_selected_and_closes_the_details_when_it_is_gone()
    {
        CalendarOccurrence meeting = CalendarData.Timed(CalendarData.Work, "週會", new DateTime(2026, 12, 24, 9, 0, 0), new DateTime(2026, 12, 24, 10, 0, 0), "uid-weekly");
        _harness.Occurrences.Data.Add(meeting);
        await _harness.OpenAsync();
        Calendar.Activate(_harness.Item("週會"));

        _harness.Occurrences.Data[0] = meeting with { Summary = "週會（改）" };
        _harness.Occurrences.RaiseChanged();
        await _harness.SettleAsync();
        Assert.Equal("週會（改）", Calendar.SelectedItem?.Title);
        Assert.Equal("週會（改）", Calendar.Details?.Title);

        _harness.Occurrences.Data.Clear();
        _harness.Occurrences.RaiseChanged();
        await _harness.SettleAsync();
        Assert.Null(Calendar.SelectedItem);
        Assert.False(Calendar.IsDetailsOpen);
    }

    [Fact]
    public async Task Going_to_an_occurrence_switches_to_the_calendar_shows_its_day_selects_it_and_opens_the_details()
    {
        CalendarOccurrence moved = CalendarData.Timed(CalendarData.Work, "改期的週會", new DateTime(2027, 1, 15, 14, 0, 0), new DateTime(2027, 1, 15, 15, 0, 0), "uid-series") with
        {
            RecurrenceId = CalendarTime.At(new DateTimeOffset(2027, 1, 14, 9, 0, 0, TimeSpan.FromHours(8))),
            IsRecurring = true,
            IsException = true,
        };
        _harness.Occurrences.Data.Add(moved);
        await _harness.Calendar.ActivateAsync(TestContext.Current.CancellationToken);
        await _harness.SettleAsync();

        Task<bool> found = Calendar.GoToOccurrenceAsync(new CalendarOccurrenceTarget(CalendarData.Work, moved.Resource, moved.RecurrenceId, moved.StartsAt));
        await _harness.SettleAsync();

        Assert.True(await found);
        Assert.True(_harness.Workspace.IsCalendarShown);
        Assert.True(Calendar.DisplayedPeriod.Contains(new DateOnly(2027, 1, 15)));
        Assert.Equal("改期的週會", Calendar.SelectedItem?.Title);
        Assert.True(Calendar.IsDetailsOpen);
        Assert.Empty(_harness.Notices);
    }

    [Fact]
    public async Task Going_to_an_occurrence_hidden_behind_a_more_entry_opens_its_day_and_selects_it()
    {
        List<CalendarOccurrence> crowded = [.. Enumerable.Range(0, 6).Select(index =>
            CalendarData.Timed(CalendarData.Work, $"擁擠 {index}", new DateTime(2026, 12, 23, 9, 0, 0), new DateTime(2026, 12, 23, 10, 0, 0)))];
        _harness.Occurrences.Data.AddRange(crowded);
        await _harness.OpenAsync();
        Assert.DoesNotContain(Calendar.Items, item => item.Occurrence == crowded[5]);

        Task<bool> found = Calendar.GoToOccurrenceAsync(CalendarViewModel.TargetOf(crowded[5]));
        await _harness.SettleAsync();
        await _harness.SettleAsync();

        Assert.True(await found);
        Assert.Equal(new CalendarPeriod(CalendarViewMode.Day, new DateOnly(2026, 12, 23), new DateOnly(2026, 12, 24)), Calendar.DisplayedPeriod);
        Assert.Same(crowded[5], Calendar.SelectedItem?.Occurrence);
        Assert.True(Calendar.IsDetailsOpen);
        Assert.Empty(_harness.Notices);
    }

    [Fact]
    public async Task Going_to_an_occurrence_of_a_hidden_calendar_or_a_missing_event_explains_why_it_is_not_shown()
    {
        CalendarOccurrence family = CalendarData.Timed(CalendarData.Family, "家聚", new DateTime(2026, 12, 26, 18, 0, 0), new DateTime(2026, 12, 26, 20, 0, 0), "uid-family");
        _harness.Occurrences.Data.Add(family);
        _harness.Directory.Calendars[2] = CalendarData.FamilyCalendar with { IsHidden = true };
        await _harness.OpenAsync();

        Assert.False(await RunAsync(Calendar.GoToOccurrenceAsync(CalendarViewModel.TargetOf(family))));
        Assert.False(await RunAsync(Calendar.GoToOccurrenceAsync(new CalendarOccurrenceTarget(CalendarData.Work, new CalendarResourceId(9_999), null, family.StartsAt))));

        Assert.Equal(
        [
            "這個事件所在的行事曆已隱藏，在左側勾選它就會顯示。",
            "行事曆中找不到這個事件，可能已經刪除或還沒有同步。",
        ],
        _harness.Notices);
        Assert.Null(Calendar.SelectedItem);
    }

    [Fact]
    public async Task The_details_show_local_time_the_original_time_zone_the_recurrence_the_people_and_the_marks()
    {
        CalendarOccurrence occurrence = CalendarData.Timed(CalendarData.Work, "跨國會議", new DateTime(2026, 12, 24, 22, 0, 0), new DateTime(2026, 12, 24, 23, 0, 0), "uid-global") with
        {
            Start = CalendarTime.At(new DateTimeOffset(2026, 12, 24, 9, 0, 0, TimeSpan.FromHours(-5))),
            End = CalendarTime.At(new DateTimeOffset(2026, 12, 24, 10, 0, 0, TimeSpan.FromHours(-5))),
            Location = "線上 https://meet.example.com/room 或 3 樓",
            IsRecurring = true,
            Expansion = CalendarExpansion.Partial,
            HasUnsyncedChange = true,
            MyParticipation = InviteParticipation.Tentative,
        };
        _harness.Occurrences.Data.Add(occurrence);
        _harness.Details.ByUid["uid-global"] = new CalendarEventDetails
        {
            Description = "議程見 https://docs.example.org/agenda\n<b>不是標記</b>",
            Organizer = CalendarData.Person("林主任", "lin@example.com"),
            Attendees = [.. Enumerable.Range(1, 22).Select(index => new CalendarAttendee(
                CalendarData.Person(index == 1 ? string.Empty : $"與會者 {index}", $"p{index}@example.com"),
                CalendarAttendeeRole.Required,
                index % 2 == 0 ? InviteParticipation.Accepted : InviteParticipation.NeedsAction))],
            TimeZone = "America/New_York",
            RecurrenceRule = "FREQ=WEEKLY;BYDAY=TH",
            SeriesStart = new DateOnly(2026, 12, 3),
        };
        await _harness.OpenAsync();

        Calendar.Activate(_harness.Item("跨國會議"));
        Assert.Equal("重複的事件", Calendar.Details!.RecurrenceText);
        await _harness.SettleAsync();
        CalendarDetailsViewModel details = Calendar.Details!;

        Assert.Equal("2026年12月24日 星期四 下午10:00 – 下午11:00", details.TimeText);
        Assert.Equal("原時區（America/New_York）：2026年12月24日 星期四 上午9:00 – 上午10:00", details.OriginalTimeText);
        Assert.Equal("每週的星期四", details.RecurrenceText);
        Assert.Equal(["線上 ", "https://meet.example.com/room", " 或 3 樓"], details.LocationSegments.Select(segment => segment.Text));
        Assert.Equal("工作（青嶼科技）", details.CalendarText);
        Assert.Equal("主辦人：林主任 <lin@example.com>", details.OrganizerText);
        Assert.Equal(20, details.Attendees.Count);
        Assert.Equal("p1@example.com（尚未回覆）", details.Attendees[0].Text);
        Assert.Equal("與會者 2 <p2@example.com>（接受）", details.Attendees[1].Text);
        Assert.Equal("共 22 位與會者，另有 2 位未列出", details.AttendeesSummary);
        Assert.Equal("我的回覆：暫定", details.MyAnswerText);
        Assert.Equal(["議程見 ", "https://docs.example.org/agenda", "\n<b>不是標記</b>"], details.DescriptionSegments.Select(segment => segment.Text));
        Assert.Equal(["這個事件有尚未同步到伺服器的變更。", "重複太頻繁，只顯示部分的發生。"], details.Notices);
        Assert.Equal("跨國會議，下午10:00 – 下午11:00，工作，尚未同步、重複太頻繁", details.Item.AutomationName);

        await details.OpenLinkCommand.ExecuteAsync(details.LocationSegments[1].Address);
        Assert.Equal(["https://meet.example.com/room"], _harness.Links);
    }

    [Fact]
    public async Task The_details_of_an_all_day_event_and_an_event_in_the_local_time_zone_show_no_original_time()
    {
        _harness.Occurrences.Data.Add(CalendarData.AllDay(CalendarData.Family, "連假", new DateOnly(2026, 12, 24), 3));
        _harness.Occurrences.Data.Add(CalendarData.Timed(CalendarData.Work, "本地", new DateTime(2026, 12, 24, 9, 0, 0), new DateTime(2026, 12, 24, 10, 0, 0)) with { Status = CalendarEventStatus.Cancelled });
        await _harness.OpenAsync();

        Calendar.Activate(_harness.Item("連假"));
        await _harness.SettleAsync();
        Assert.Equal("2026年12月24日 星期四 – 2026年12月26日 星期六（全天）", Calendar.Details!.TimeText);
        Assert.Null(Calendar.Details.OriginalTimeText);
        Assert.Null(Calendar.Details.RecurrenceText);
        Assert.Equal("12月24日 – 12月26日", _harness.Item("連假").TimeText);

        Calendar.Activate(_harness.Item("本地"));
        await _harness.SettleAsync();
        Assert.Null(Calendar.Details!.OriginalTimeText);
        Assert.Equal(["這個事件已取消。"], Calendar.Details.Notices);
        Assert.Null(Calendar.Details.OrganizerText);
        Assert.Null(Calendar.Details.AttendeesSummary);
        Assert.False(Calendar.Details.HasDescription);
    }

    [Fact]
    public async Task Changes_while_the_calendar_is_not_shown_wait_until_it_opens_again()
    {
        await _harness.OpenAsync();
        int queries = _harness.Occurrences.Windows.Count;
        _harness.Workspace.NavigateTo(_harness.Workspace.CurrentView);

        _harness.Occurrences.RaiseChanged();
        Calendar.GoNext();
        await _harness.SettleAsync();
        Assert.Equal(queries, _harness.Occurrences.Windows.Count);

        Calendar.Open();
        await _harness.SettleAsync();
        Assert.Equal(queries + 1, _harness.Occurrences.Windows.Count);
        Assert.Equal(2, _harness.Sync.ViewOpenedCalls);
        Assert.Equal(new DateOnly(2026, 12, 27), Calendar.DisplayedPeriod.Start);
    }

    [Fact]
    public async Task The_mini_month_marks_today_and_the_period_and_choosing_a_date_moves_the_view()
    {
        await _harness.OpenAsync();

        Assert.Equal("2026年12月", Calendar.MiniMonthTitle);
        Assert.Single(Calendar.MiniDays, day => day.IsToday && day.Date == Today);
        Assert.Equal(7, Calendar.MiniDays.Count(day => day.IsInPeriod));

        Calendar.MiniNextCommand.Execute(null);
        Assert.Equal("2027年1月", Calendar.MiniMonthTitle);
        Calendar.SelectDateCommand.Execute(new DateOnly(2027, 1, 20));
        await _harness.SettleAsync();

        Assert.Equal(new DateOnly(2027, 1, 17), Calendar.DisplayedPeriod.Start);
        Assert.Equal(7, Calendar.MiniDays.Count(day => day.IsInPeriod && day.Date.Month == 1));
    }

    private async Task<bool> RunAsync(Task<bool> navigation)
    {
        await _harness.SettleAsync();
        return await navigation;
    }
}
