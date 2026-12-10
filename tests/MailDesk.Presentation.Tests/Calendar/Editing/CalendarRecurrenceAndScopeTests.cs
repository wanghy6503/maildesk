using MailDesk.Core.Calendar;
using MailDesk.Presentation.Calendar;
using MailDesk.Presentation.Calendar.Editing;
using static MailDesk.Presentation.Tests.Calendar.Editing.EditorFixture;

namespace MailDesk.Presentation.Tests.Calendar.Editing;

/// <summary>
/// 重複規則的選擇器（預設的選項、自訂的每種組合轉成規則與從規則載入、只有確定時才改變、唯讀的規則、例外），
/// 範圍的詢問提供的選項，以及時區的搜尋與無法辨識的時區。
/// </summary>
public sealed class CalendarRecurrenceAndScopeTests
{
    private readonly EditorFixture _fixture = new();

    public static TheoryData<string> LoadedRules => [.. Rules.Keys];

    /// <summary>介面可以表示的組合；開始是 2026-12-22（星期二，當月第四個星期二）10:00 台北。</summary>
    private static Dictionary<string, CalendarRecurrenceRule> Rules => new()
    {
        ["daily"] = new() { Frequency = CalendarFrequency.Daily },
        ["every 3 days, 10 times"] = new() { Frequency = CalendarFrequency.Daily, Interval = 3, Count = 10 },
        ["weekly implied"] = new() { Frequency = CalendarFrequency.Weekly },
        ["every 2 weeks on Monday and Wednesday"] = new() { Frequency = CalendarFrequency.Weekly, Interval = 2, Weekdays = CalendarWeekdays.Monday | CalendarWeekdays.Wednesday },
        ["monthly on day 22"] = new() { Frequency = CalendarFrequency.Monthly, MonthDay = 22 },
        ["monthly on the last day"] = new() { Frequency = CalendarFrequency.Monthly, MonthDay = -1 },
        ["monthly on the second Friday"] = new() { Frequency = CalendarFrequency.Monthly, NthWeekday = new CalendarNthWeekday(2, DayOfWeek.Friday) },
        ["every 6 months on the last Tuesday"] = new() { Frequency = CalendarFrequency.Monthly, Interval = 6, NthWeekday = new CalendarNthWeekday(-1, DayOfWeek.Tuesday) },
        ["yearly in March on day 5"] = new() { Frequency = CalendarFrequency.Yearly, Month = 3, MonthDay = 5 },
        ["yearly on the first Monday of September"] = new() { Frequency = CalendarFrequency.Yearly, Month = 9, NthWeekday = new CalendarNthWeekday(1, DayOfWeek.Monday) },
        ["weekly until the last start"] = new() { Frequency = CalendarFrequency.Weekly, Until = CalendarTime.At(new DateTimeOffset(2027, 3, 30, 2, 0, 0, TimeSpan.Zero)) },
    };

    [Fact]
    public async Task The_presets_follow_the_start_date_and_become_rules()
    {
        CalendarEventEditorViewModel editor = await _fixture.CreateAsync(CalendarTime.At(Taipei(2026, 12, 22, 10)));
        CalendarRecurrenceEditorViewModel recurrence = editor.Recurrence;

        Assert.Equal(CalendarRecurrenceChoiceKind.None, recurrence.SelectedChoice!.Kind);
        Assert.Equal(
            [CalendarRecurrenceChoiceKind.None, CalendarRecurrenceChoiceKind.Daily, CalendarRecurrenceChoiceKind.Weekly, CalendarRecurrenceChoiceKind.Monthly, CalendarRecurrenceChoiceKind.Yearly, CalendarRecurrenceChoiceKind.Custom],
            recurrence.Choices.Select(choice => choice.Kind));

        foreach ((CalendarRecurrenceChoiceKind kind, CalendarFrequency frequency) in new[]
        {
            (CalendarRecurrenceChoiceKind.Daily, CalendarFrequency.Daily),
            (CalendarRecurrenceChoiceKind.Weekly, CalendarFrequency.Weekly),
            (CalendarRecurrenceChoiceKind.Monthly, CalendarFrequency.Monthly),
            (CalendarRecurrenceChoiceKind.Yearly, CalendarFrequency.Yearly),
        })
        {
            recurrence.SelectedChoice = recurrence.Choices.Single(choice => choice.Kind == kind);
            Assert.Equal(new CalendarRecurrenceRule { Frequency = frequency }, editor.Build().Recurrence);
            Assert.Equal(kind, recurrence.SelectedChoice!.Kind);
        }

        recurrence.SelectedChoice = recurrence.Choices.Single(choice => choice.Kind == CalendarRecurrenceChoiceKind.None);
        Assert.Null(editor.Build().Recurrence);
        Assert.False(editor.IsDirty);
    }

    [Theory]
    [MemberData(nameof(LoadedRules))]
    public async Task Each_rule_loads_into_the_custom_editor_and_applying_it_unchanged_keeps_the_seen_rule(string name)
    {
        CalendarRecurrenceRule rule = Rules[name];
        CalendarEventFields seen = Meeting(fields => fields with { Recurrence = rule });
        CalendarEventEditorViewModel editor = await _fixture.OpenAsync(Occurrence(seen));
        CalendarRecurrenceEditorViewModel recurrence = editor.Recurrence;

        recurrence.SelectedChoice = recurrence.Choices.Single(choice => choice.Kind == CalendarRecurrenceChoiceKind.Custom);
        Assert.True(recurrence.IsCustomOpen);
        Assert.Null(recurrence.CustomError);
        recurrence.ApplyCustomCommand.Execute(null);

        Assert.False(recurrence.IsCustomOpen);
        Assert.Same(seen.Recurrence, editor.Build().Recurrence);
        Assert.False(recurrence.IsChanged);
        Assert.False(editor.IsDirty);
    }

    [Fact]
    public async Task A_loaded_rule_shows_its_own_values_in_the_custom_editor()
    {
        CalendarEventFields seen = Meeting(fields => fields with { Recurrence = new CalendarRecurrenceRule { Frequency = CalendarFrequency.Monthly, Interval = 2, MonthDay = -1, Count = 6 } });
        CalendarEventEditorViewModel editor = await _fixture.OpenAsync(Occurrence(seen));
        CalendarRecurrenceEditorViewModel recurrence = editor.Recurrence;

        Assert.Equal(CalendarRecurrenceChoiceKind.Current, recurrence.SelectedChoice!.Kind);
        recurrence.SelectedChoice = recurrence.Choices.Single(choice => choice.Kind == CalendarRecurrenceChoiceKind.Custom);

        Assert.Equal(CalendarFrequency.Monthly, recurrence.SelectedFrequency.Value);
        Assert.Equal("2", recurrence.IntervalText);
        Assert.Equal(CalendarMonthlyMode.MonthDay, recurrence.SelectedMonthlyOption!.Value);
        Assert.Equal(CalendarEditingStrings.Get("Recurrence.Option.LastDay"), recurrence.SelectedMonthlyOption.Label);
        Assert.Equal(CalendarRecurrenceEnd.Count, recurrence.SelectedEnd.Value);
        Assert.Equal("6", recurrence.CountText);
    }

    [Fact]
    public async Task The_custom_editor_builds_each_combination()
    {
        CalendarEventEditorViewModel editor = await _fixture.CreateAsync(CalendarTime.At(Taipei(2026, 12, 22, 10)));
        CalendarRecurrenceEditorViewModel recurrence = editor.Recurrence;

        CalendarRecurrenceRule? Apply(Action<CalendarRecurrenceEditorViewModel> configure)
        {
            recurrence.SelectedChoice = recurrence.Choices.Single(choice => choice.Kind == CalendarRecurrenceChoiceKind.Custom);
            configure(recurrence);
            recurrence.ApplyCustomCommand.Execute(null);
            return editor.Build().Recurrence;
        }

        Assert.Equal(
            new CalendarRecurrenceRule { Frequency = CalendarFrequency.Weekly, Interval = 2, Weekdays = CalendarWeekdays.Monday | CalendarWeekdays.Tuesday | CalendarWeekdays.Friday, Count = 5 },
            Apply(r =>
            {
                r.IntervalText = "2";
                r.Weekdays.Single(day => day.Day == DayOfWeek.Monday).IsChecked = true;
                r.Weekdays.Single(day => day.Day == DayOfWeek.Friday).IsChecked = true;
                r.SelectedEnd = r.Ends.Single(end => end.Value == CalendarRecurrenceEnd.Count);
                r.CountText = "5";
            }));

        Assert.Equal(
            new CalendarRecurrenceRule { Frequency = CalendarFrequency.Monthly, NthWeekday = new CalendarNthWeekday(4, DayOfWeek.Tuesday) },
            Apply(r =>
            {
                r.SelectedFrequency = r.Frequencies.Single(option => option.Value == CalendarFrequency.Monthly);
                r.IntervalText = "1";
                r.SelectedEnd = r.Ends.Single(end => end.Value == CalendarRecurrenceEnd.Never);
                r.SelectedMonthlyOption = r.MonthlyOptions.Single(option => option.Value == CalendarMonthlyMode.NthWeekday);
            }));

        Assert.Equal(
            new CalendarRecurrenceRule { Frequency = CalendarFrequency.Monthly, MonthDay = 22 },
            Apply(r => r.SelectedMonthlyOption = r.MonthlyOptions.Single(option => option.Value == CalendarMonthlyMode.MonthDay)));

        Assert.Equal(
            new CalendarRecurrenceRule { Frequency = CalendarFrequency.Yearly, Interval = 2, Month = 6, NthWeekday = new CalendarNthWeekday(4, DayOfWeek.Tuesday) },
            Apply(r =>
            {
                r.SelectedFrequency = r.Frequencies.Single(option => option.Value == CalendarFrequency.Yearly);
                r.IntervalText = "2";
                r.SelectedMonth = r.Months.Single(month => month.Value == 6);
                r.SelectedMonthlyOption = r.MonthlyOptions.Single(option => option.Value == CalendarMonthlyMode.NthWeekday);
            }));

        Assert.Equal(
            new CalendarRecurrenceRule { Frequency = CalendarFrequency.Daily, Until = CalendarTime.At(new DateTimeOffset(2027, 1, 31, 23, 59, 59, TimeSpan.FromHours(8))) },
            Apply(r =>
            {
                r.SelectedFrequency = r.Frequencies.Single(option => option.Value == CalendarFrequency.Daily);
                r.IntervalText = "1";
                r.SelectedEnd = r.Ends.Single(end => end.Value == CalendarRecurrenceEnd.Until);
                r.UntilDate = new DateTime(2027, 1, 31);
            }));
        Assert.Equal(CalendarRecurrenceChoiceKind.Current, recurrence.SelectedChoice!.Kind);
        Assert.Equal(recurrence.Summary, recurrence.SelectedChoice.Label);
    }

    [Fact]
    public async Task A_custom_rule_follows_a_new_start_date_where_it_came_from_the_old_one_and_keeps_explicit_choices()
    {
        CalendarEventEditorViewModel editor = await _fixture.CreateAsync(CalendarTime.At(Taipei(2026, 12, 22, 10)));
        CalendarRecurrenceEditorViewModel recurrence = editor.Recurrence;

        void Apply(Action<CalendarRecurrenceEditorViewModel> configure)
        {
            recurrence.SelectedChoice = recurrence.Choices.Single(choice => choice.Kind == CalendarRecurrenceChoiceKind.Custom);
            configure(recurrence);
            recurrence.ApplyCustomCommand.Execute(null);
        }

        // 每週的星期預設是開始那一天（星期二）：開始改到星期三時跟著改，系列的第一次仍在開始那一天
        Apply(r => r.IntervalText = "2");
        Assert.Equal(new CalendarRecurrenceRule { Frequency = CalendarFrequency.Weekly, Interval = 2, Weekdays = CalendarWeekdays.Tuesday }, editor.Build().Recurrence);
        editor.StartDate = new DateTime(2026, 12, 23);
        Assert.Equal(new CalendarRecurrenceRule { Frequency = CalendarFrequency.Weekly, Interval = 2, Weekdays = CalendarWeekdays.Wednesday }, editor.Build().Recurrence);

        // 明確選的星期保留
        Apply(r => r.Weekdays.Single(day => day.Day == DayOfWeek.Monday).IsChecked = true);
        editor.StartDate = new DateTime(2026, 12, 24);
        Assert.Equal(CalendarWeekdays.Monday | CalendarWeekdays.Wednesday, editor.Build().Recurrence!.Weekdays);

        // 每年：開始的月份與第幾個星期幾跟著改
        editor.StartDate = new DateTime(2026, 12, 22);
        Apply(r =>
        {
            r.SelectedFrequency = r.Frequencies.Single(option => option.Value == CalendarFrequency.Yearly);
            r.IntervalText = "1";
            r.SelectedMonthlyOption = r.MonthlyOptions.Single(option => option.Value == CalendarMonthlyMode.NthWeekday);
        });
        Assert.Equal(new CalendarRecurrenceRule { Frequency = CalendarFrequency.Yearly, Month = 12, NthWeekday = new CalendarNthWeekday(4, DayOfWeek.Tuesday) }, editor.Build().Recurrence);
        editor.StartDate = new DateTime(2027, 1, 5);
        Assert.Equal(new CalendarRecurrenceRule { Frequency = CalendarFrequency.Yearly, Month = 1, NthWeekday = new CalendarNthWeekday(1, DayOfWeek.Tuesday) }, editor.Build().Recurrence);

        // 每月的某日
        Apply(r =>
        {
            r.SelectedFrequency = r.Frequencies.Single(option => option.Value == CalendarFrequency.Monthly);
            r.SelectedMonthlyOption = r.MonthlyOptions.Single(option => option.Value == CalendarMonthlyMode.MonthDay);
        });
        editor.StartDate = new DateTime(2027, 1, 9);
        Assert.Equal(new CalendarRecurrenceRule { Frequency = CalendarFrequency.Monthly, MonthDay = 9 }, editor.Build().Recurrence);
    }

    [Fact]
    public async Task The_open_custom_editor_follows_a_new_start_date_before_it_is_applied()
    {
        CalendarEventEditorViewModel editor = await _fixture.CreateAsync(CalendarTime.At(Taipei(2026, 12, 22, 10)));
        CalendarRecurrenceEditorViewModel recurrence = editor.Recurrence;
        recurrence.SelectedChoice = recurrence.Choices.Single(choice => choice.Kind == CalendarRecurrenceChoiceKind.Custom);

        editor.StartDate = new DateTime(2026, 12, 24);

        Assert.Equal([DayOfWeek.Thursday], recurrence.Weekdays.Where(day => day.IsChecked).Select(day => day.Day));
        recurrence.ApplyCustomCommand.Execute(null);
        Assert.Equal(new CalendarRecurrenceRule { Frequency = CalendarFrequency.Weekly, Weekdays = CalendarWeekdays.Thursday }, editor.Build().Recurrence);
    }

    [Fact]
    public async Task Moving_the_start_of_a_series_keeps_the_seen_rule_for_the_editing_service_to_rotate()
    {
        CalendarEventFields seen = Meeting(fields => fields with { Recurrence = new CalendarRecurrenceRule { Frequency = CalendarFrequency.Weekly, Weekdays = CalendarWeekdays.Tuesday } });
        CalendarEventEditorViewModel editor = await _fixture.OpenAsync(Occurrence(seen));

        editor.StartDate = new DateTime(2026, 12, 23);

        Assert.Same(seen.Recurrence, editor.Build().Recurrence);
        Assert.False(editor.Recurrence.IsChanged);
    }

    [Fact]
    public async Task An_all_day_rule_ends_on_a_date()
    {
        CalendarEventEditorViewModel editor = await _fixture.CreateAsync(CalendarTime.OnDate(new DateOnly(2026, 12, 22)));
        CalendarRecurrenceEditorViewModel recurrence = editor.Recurrence;

        recurrence.SelectedChoice = recurrence.Choices.Single(choice => choice.Kind == CalendarRecurrenceChoiceKind.Custom);
        recurrence.SelectedEnd = recurrence.Ends.Single(end => end.Value == CalendarRecurrenceEnd.Until);
        recurrence.UntilDate = new DateTime(2027, 2, 1);
        recurrence.ApplyCustomCommand.Execute(null);

        Assert.Equal(CalendarTime.OnDate(new DateOnly(2027, 2, 1)), editor.Build().Recurrence!.Until);
    }

    [Theory]
    [InlineData("0", null, null)]
    [InlineData("1000", null, null)]
    [InlineData("1", "0", null)]
    [InlineData("1", null, "2026-12-01")]
    public async Task Invalid_custom_values_are_explained_and_not_applied(string interval, string? count, string? until)
    {
        CalendarEventEditorViewModel editor = await _fixture.CreateAsync(CalendarTime.At(Taipei(2026, 12, 22, 10)));
        CalendarRecurrenceEditorViewModel recurrence = editor.Recurrence;
        recurrence.SelectedChoice = recurrence.Choices.Single(choice => choice.Kind == CalendarRecurrenceChoiceKind.Custom);

        recurrence.IntervalText = interval;
        if (count is not null)
        {
            recurrence.SelectedEnd = recurrence.Ends.Single(end => end.Value == CalendarRecurrenceEnd.Count);
            recurrence.CountText = count;
        }

        if (until is not null)
        {
            recurrence.SelectedEnd = recurrence.Ends.Single(end => end.Value == CalendarRecurrenceEnd.Until);
            recurrence.UntilDate = DateTime.Parse(until, System.Globalization.CultureInfo.InvariantCulture);
        }

        recurrence.ApplyCustomCommand.Execute(null);

        Assert.NotNull(recurrence.CustomError);
        Assert.True(recurrence.IsCustomOpen);
        Assert.Null(editor.Build().Recurrence);
    }

    [Fact]
    public async Task Cancelling_the_custom_editor_keeps_the_rule()
    {
        CalendarEventFields seen = Meeting(fields => fields with { Recurrence = Rules["every 2 weeks on Monday and Wednesday"] });
        CalendarEventEditorViewModel editor = await _fixture.OpenAsync(Occurrence(seen));
        CalendarRecurrenceEditorViewModel recurrence = editor.Recurrence;

        recurrence.SelectedChoice = recurrence.Choices.Single(choice => choice.Kind == CalendarRecurrenceChoiceKind.Custom);
        recurrence.IntervalText = "4";
        recurrence.CancelCustomCommand.Execute(null);

        Assert.Same(seen.Recurrence, editor.Build().Recurrence);
        Assert.Equal(CalendarRecurrenceChoiceKind.Current, recurrence.SelectedChoice!.Kind);
    }

    [Fact]
    public async Task A_rule_that_cannot_be_shown_is_read_only_and_sent_unchanged()
    {
        CalendarEventFields seen = Meeting();
        EditableCalendarEvent target = Occurrence(seen, value => value with { RecurrenceEditable = false, RecurrenceText = "FREQ=MONTHLY;BYDAY=MO,TU,WE,TH,FR;BYSETPOS=-1" });
        CalendarEventEditorViewModel editor = await _fixture.OpenAsync(target);

        editor.Recurrence.SelectedChoice = editor.Recurrence.Choices.Single(choice => choice.Kind == CalendarRecurrenceChoiceKind.Daily);
        editor.Summary = "Month end";
        Task save = editor.SaveCommand.ExecuteAsync(null);
        editor.ScopePrompt.Choose(CalendarEditScope.AllOccurrences);
        await save;

        Assert.True(editor.Recurrence.IsUnrepresentable);
        Assert.False(editor.Recurrence.IsEnabled);
        Assert.Equal(CalendarEditingStrings.Get("Recurrence.ReadOnly"), editor.Recurrence.Explanation);
        Assert.Equal(CalendarStrings.Get("Recurrence.Custom"), editor.Recurrence.ReadOnlySummary);
        Assert.Equal(CalendarEditingStrings.Format("Recurrence.RawRule", "FREQ=MONTHLY;BYDAY=MO,TU,WE,TH,FR;BYSETPOS=-1"), editor.Recurrence.RawText);
        CalendarUpdateRequest request = Assert.Single(_fixture.Editing.Updated);
        Assert.Equal(request.Seen.Recurrence, request.Changed.Recurrence);
        Assert.DoesNotContain(CalendarEditField.Recurrence, CalendarEventFieldsComparison.Differences(request.Seen, request.Changed));
    }

    [Fact]
    public async Task An_exception_cannot_change_the_rule()
    {
        CalendarEventEditorViewModel editor = await _fixture.OpenAsync(Occurrence(Meeting(), target => target with { IsException = true }));

        editor.Recurrence.SelectedChoice = editor.Recurrence.Choices.Single(choice => choice.Kind == CalendarRecurrenceChoiceKind.Daily);

        Assert.False(editor.Recurrence.IsEnabled);
        Assert.Equal(CalendarEditingStrings.Get("Recurrence.ExceptionLocked"), editor.Recurrence.Explanation);
        Assert.Null(editor.Build().Recurrence);
    }

    [Fact]
    public async Task Saving_an_occurrence_asks_which_occurrences_and_sends_the_choice()
    {
        CalendarEventFields seen = Meeting(fields => fields with { Recurrence = Rules["daily"] });
        CalendarEventEditorViewModel editor = await _fixture.OpenAsync(Occurrence(seen));

        editor.Location = "Room 9";
        Task save = editor.SaveCommand.ExecuteAsync(null);

        Assert.True(editor.ScopePrompt.IsOpen);
        Assert.Equal(
            [CalendarEditScope.ThisOccurrence, CalendarEditScope.ThisAndFollowing, CalendarEditScope.AllOccurrences],
            editor.ScopePrompt.Options.Select(option => option.Scope));
        Assert.True(editor.ScopePrompt.Options[0].IsSelected);
        Assert.Equal(editor.SaveText, editor.ScopePrompt.ConfirmText);
        Assert.Equal(CalendarEditingStrings.Get("Action.SendHelp"), editor.ScopePrompt.Message);
        editor.ScopePrompt.Options[1].IsSelected = true;
        editor.ScopePrompt.Options[0].IsSelected = false;
        editor.ScopePrompt.ConfirmCommand.Execute(null);
        await save;

        CalendarUpdateRequest request = Assert.Single(_fixture.Editing.Updated);
        Assert.Equal(CalendarEditScope.ThisAndFollowing, request.Scope);
        Assert.Equal(seen.Start, request.Occurrence);
    }

    [Fact]
    public async Task Cancelling_the_scope_question_does_not_save()
    {
        CalendarEventEditorViewModel editor = await _fixture.OpenAsync(Occurrence(Meeting(fields => fields with { Recurrence = Rules["daily"] })));

        editor.Location = "Room 9";
        Task save = editor.SaveCommand.ExecuteAsync(null);
        Assert.True(editor.HandleEscape());
        await save;

        Assert.False(editor.ScopePrompt.IsOpen);
        Assert.Empty(_fixture.Editing.Updated);
        Assert.False(editor.IsClosed);
    }

    [Fact]
    public async Task Changing_the_rule_does_not_offer_this_occurrence_only()
    {
        CalendarEventEditorViewModel editor = await _fixture.OpenAsync(Occurrence(Meeting(fields => fields with { Recurrence = Rules["daily"] })));

        editor.Recurrence.SelectedChoice = editor.Recurrence.Choices.Single(choice => choice.Kind == CalendarRecurrenceChoiceKind.Weekly);
        Task save = editor.SaveCommand.ExecuteAsync(null);

        Assert.Equal([CalendarEditScope.ThisAndFollowing, CalendarEditScope.AllOccurrences], editor.ScopePrompt.Options.Select(option => option.Scope));
        editor.ScopePrompt.Cancel();
        await save;
    }

    [Fact]
    public async Task Moving_a_series_that_cannot_move_to_other_dates_offers_only_this_occurrence_and_says_why()
    {
        CalendarEventEditorViewModel editor = await _fixture.OpenAsync(Occurrence(
            Meeting(fields => fields with { Recurrence = new CalendarRecurrenceRule { Frequency = CalendarFrequency.Monthly, MonthDay = 22 } }),
            target => target with { CanMoveSeriesDates = false }));

        editor.StartDate = new DateTime(2026, 12, 23);
        Task save = editor.SaveCommand.ExecuteAsync(null);

        Assert.Equal([CalendarEditScope.ThisOccurrence], editor.ScopePrompt.Options.Select(option => option.Scope));
        Assert.Equal(CalendarEditingStrings.Get("Scope.DatesLocked"), editor.ScopePrompt.Reason);
        editor.ScopePrompt.Cancel();
        await save;
    }

    [Fact]
    public async Task Changing_only_the_time_of_day_of_such_a_series_offers_every_scope()
    {
        CalendarEventEditorViewModel editor = await _fixture.OpenAsync(Occurrence(
            Meeting(fields => fields with { Recurrence = new CalendarRecurrenceRule { Frequency = CalendarFrequency.Monthly, MonthDay = 22 } }),
            target => target with { CanMoveSeriesDates = false }));

        editor.StartTime = "11:00";
        Task save = editor.SaveCommand.ExecuteAsync(null);

        Assert.Equal(3, editor.ScopePrompt.Options.Count);
        Assert.Null(editor.ScopePrompt.Reason);
        editor.ScopePrompt.Cancel();
        await save;
    }

    [Theory]
    [InlineData("start")]
    [InlineData("end")]
    public async Task Changing_the_time_of_a_series_rescheduled_from_one_occurrence_on_offers_only_this_occurrence_and_says_why(string part)
    {
        CalendarEventEditorViewModel editor = await _fixture.OpenAsync(Occurrence(
            Meeting(fields => fields with { Recurrence = Rules["daily"] }),
            target => target with { SeriesTimesLocked = true }));

        if (part == "start")
        {
            editor.StartTime = "11:00";
        }
        else
        {
            editor.EndTime = "11:30";
        }

        Task save = editor.SaveCommand.ExecuteAsync(null);

        Assert.Equal([CalendarEditScope.ThisOccurrence], editor.ScopePrompt.Options.Select(option => option.Scope));
        Assert.Equal(CalendarEditingStrings.Get("Scope.TimesLocked"), editor.ScopePrompt.Reason);
        editor.ScopePrompt.ConfirmCommand.Execute(null);
        await save;
        Assert.Equal(CalendarEditScope.ThisOccurrence, Assert.Single(_fixture.Editing.Updated).Scope);
    }

    [Fact]
    public async Task Other_fields_of_such_a_series_offer_this_occurrence_and_all_occurrences_but_never_this_and_following()
    {
        CalendarEventEditorViewModel editor = await _fixture.OpenAsync(Occurrence(
            Meeting(fields => fields with { Recurrence = Rules["daily"] }),
            target => target with { SeriesTimesLocked = true }));

        editor.Location = "Room 9";
        Task save = editor.SaveCommand.ExecuteAsync(null);

        Assert.Equal([CalendarEditScope.ThisOccurrence, CalendarEditScope.AllOccurrences], editor.ScopePrompt.Options.Select(option => option.Scope));
        Assert.Null(editor.ScopePrompt.Reason);
        editor.ScopePrompt.Cancel();
        await save;
    }

    [Fact]
    public async Task The_occurrence_where_such_a_reschedule_starts_changes_only_with_all_occurrences_and_not_its_time()
    {
        CalendarEventEditorViewModel editor = await _fixture.OpenAsync(Occurrence(
            Meeting(fields => fields with { Recurrence = Rules["daily"] }),
            target => target with { IsException = true, SeriesTimesLocked = true, ThisOccurrenceLocked = true }));

        editor.Location = "Room 9";
        Task save = editor.SaveCommand.ExecuteAsync(null);

        Assert.Equal([CalendarEditScope.AllOccurrences], editor.ScopePrompt.Options.Select(option => option.Scope));
        Assert.Equal(CalendarEditingStrings.Get("Scope.RangeStart"), editor.ScopePrompt.Reason);
        editor.ScopePrompt.Cancel();
        await save;

        editor.StartTime = "11:00";
        save = editor.SaveCommand.ExecuteAsync(null);

        Assert.Empty(editor.ScopePrompt.Options);
        Assert.False(editor.ScopePrompt.ConfirmCommand.CanExecute(null));
        Assert.Equal(CalendarEditingStrings.Get("Scope.RangeStartNoOption"), editor.ScopePrompt.Reason);
        editor.ScopePrompt.Cancel();
        await save;
        Assert.Empty(_fixture.Editing.Updated);
    }

    [Fact]
    public async Task Deleting_the_occurrence_where_such_a_reschedule_starts_does_not_offer_this_occurrence_only()
    {
        CalendarEventEditorViewModel editor = await _fixture.OpenAsync(Occurrence(
            Meeting(fields => fields with { Recurrence = Rules["daily"] }),
            target => target with { IsException = true, SeriesTimesLocked = true, ThisOccurrenceLocked = true }));

        Task delete = editor.DeleteCommand.ExecuteAsync(null);

        Assert.Equal([CalendarEditScope.ThisAndFollowing, CalendarEditScope.AllOccurrences], editor.ScopePrompt.Options.Select(option => option.Scope));
        Assert.Equal(CalendarEditingStrings.Get("Scope.RangeStartDelete"), editor.ScopePrompt.Reason);
        editor.ScopePrompt.Cancel();
        await delete;
        Assert.Empty(_fixture.Editing.Deleted);
    }

    [Fact]
    public void The_scope_choices_follow_the_rules_for_each_situation()
    {
        EditableCalendarEvent occurrence = Occurrence(Meeting());

        Assert.Equal([CalendarEditScope.AllOccurrences], CalendarScopeChoices.ForSave(Event(Meeting()), ruleChanged: false, dateChanged: false).Options);
        Assert.Equal(
            [CalendarEditScope.ThisOccurrence, CalendarEditScope.AllOccurrences],
            CalendarScopeChoices.ForSave(occurrence with { IsFirstOccurrence = true }, false, false).Options);
        Assert.Equal(
            [CalendarEditScope.ThisOccurrence, CalendarEditScope.AllOccurrences],
            CalendarScopeChoices.ForSave(occurrence with { CanSplit = false }, false, false).Options);
        Assert.Equal(
            [CalendarEditScope.ThisOccurrence, CalendarEditScope.AllOccurrences],
            CalendarScopeChoices.ForSave(occurrence with { Role = CalendarEventRole.Guest }, false, false).Options);
        Assert.Equal(
            [CalendarEditScope.ThisAndFollowing, CalendarEditScope.AllOccurrences],
            CalendarScopeChoices.ForSave(occurrence, ruleChanged: true, dateChanged: false).Options);
        Assert.Equal(
            [CalendarEditScope.AllOccurrences],
            CalendarScopeChoices.ForSave(occurrence with { IsFirstOccurrence = true }, ruleChanged: true, dateChanged: false).Options);

        CalendarScopeChoice locked = CalendarScopeChoices.ForSave(occurrence with { CanMoveSeriesDates = false }, ruleChanged: false, dateChanged: true);
        Assert.Equal([CalendarEditScope.ThisOccurrence], locked.Options);
        Assert.Equal(CalendarEditingStrings.Get("Scope.DatesLocked"), locked.Reason);

        CalendarScopeChoice none = CalendarScopeChoices.ForSave(occurrence with { CanMoveSeriesDates = false }, ruleChanged: true, dateChanged: true);
        Assert.Empty(none.Options);
        Assert.Equal(CalendarEditingStrings.Get("Scope.NoOption"), none.Reason);

        EditableCalendarEvent rescheduled = occurrence with { SeriesTimesLocked = true };
        CalendarScopeChoice timesLocked = CalendarScopeChoices.ForSave(rescheduled, ruleChanged: false, dateChanged: false, timeChanged: true);
        Assert.Equal([CalendarEditScope.ThisOccurrence], timesLocked.Options);
        Assert.Equal(CalendarEditingStrings.Get("Scope.TimesLocked"), timesLocked.Reason);
        Assert.Equal([CalendarEditScope.ThisOccurrence], CalendarScopeChoices.ForSave(rescheduled, ruleChanged: false, dateChanged: true).Options);
        CalendarScopeChoice timesAndRule = CalendarScopeChoices.ForSave(rescheduled, ruleChanged: true, dateChanged: false, timeChanged: true);
        Assert.Empty(timesAndRule.Options);
        Assert.Equal(CalendarEditingStrings.Get("Scope.TimesLockedNoOption"), timesAndRule.Reason);
        Assert.Equal(
            [CalendarEditScope.ThisOccurrence, CalendarEditScope.AllOccurrences],
            CalendarScopeChoices.ForSave(rescheduled, ruleChanged: false, dateChanged: false).Options);
        Assert.Equal([CalendarEditScope.AllOccurrences], CalendarScopeChoices.ForSave(rescheduled, ruleChanged: true, dateChanged: false).Options);
        Assert.Equal(
            [CalendarEditScope.ThisOccurrence, CalendarEditScope.ThisAndFollowing, CalendarEditScope.AllOccurrences],
            CalendarScopeChoices.ForDelete(rescheduled).Options);

        // 範圍的起點：只有這一次的修改（任何欄位）與刪除都沒有；改時間時沒有任何範圍
        EditableCalendarEvent rangeStart = rescheduled with { IsException = true, ThisOccurrenceLocked = true };
        CalendarScopeChoice startFields = CalendarScopeChoices.ForSave(rangeStart, ruleChanged: false, dateChanged: false);
        Assert.Equal([CalendarEditScope.AllOccurrences], startFields.Options);
        Assert.Equal(CalendarEditingStrings.Get("Scope.RangeStart"), startFields.Reason);
        Assert.Equal([CalendarEditScope.AllOccurrences], CalendarScopeChoices.ForSave(rangeStart, ruleChanged: true, dateChanged: false).Options);
        foreach ((bool date, bool time) in new[] { (false, true), (true, true) })
        {
            CalendarScopeChoice startTime = CalendarScopeChoices.ForSave(rangeStart, ruleChanged: false, dateChanged: date, timeChanged: time);
            Assert.Empty(startTime.Options);
            Assert.Equal(CalendarEditingStrings.Get("Scope.RangeStartNoOption"), startTime.Reason);
        }

        CalendarScopeChoice startDelete = CalendarScopeChoices.ForDelete(rangeStart);
        Assert.Equal([CalendarEditScope.ThisAndFollowing, CalendarEditScope.AllOccurrences], startDelete.Options);
        Assert.Equal(CalendarEditingStrings.Get("Scope.RangeStartDelete"), startDelete.Reason);
        Assert.Equal([CalendarEditScope.AllOccurrences], CalendarScopeChoices.ForDelete(rangeStart with { Role = CalendarEventRole.Guest }).Options);

        Assert.Equal(
            [CalendarEditScope.ThisOccurrence, CalendarEditScope.ThisAndFollowing, CalendarEditScope.AllOccurrences],
            CalendarScopeChoices.ForDelete(occurrence).Options);
        Assert.Equal([CalendarEditScope.ThisOccurrence, CalendarEditScope.AllOccurrences], CalendarScopeChoices.ForDelete(occurrence with { IsFirstOccurrence = true }).Options);
        Assert.Equal([CalendarEditScope.AllOccurrences], CalendarScopeChoices.ForDelete(occurrence with { Role = CalendarEventRole.Guest }).Options);
    }

    [Fact]
    public async Task With_no_scope_available_the_question_explains_and_cannot_be_confirmed()
    {
        CalendarEventEditorViewModel editor = await _fixture.OpenAsync(Occurrence(
            Meeting(fields => fields with { Recurrence = new CalendarRecurrenceRule { Frequency = CalendarFrequency.Monthly, MonthDay = 22 } }),
            target => target with { CanMoveSeriesDates = false }));

        editor.StartDate = new DateTime(2026, 12, 23);
        editor.Recurrence.SelectedChoice = editor.Recurrence.Choices.Single(choice => choice.Kind == CalendarRecurrenceChoiceKind.Weekly);
        Task save = editor.SaveCommand.ExecuteAsync(null);

        Assert.Empty(editor.ScopePrompt.Options);
        Assert.False(editor.ScopePrompt.ConfirmCommand.CanExecute(null));
        Assert.Equal(CalendarEditingStrings.Get("Scope.NoOption"), editor.ScopePrompt.Reason);
        editor.ScopePrompt.Cancel();
        await save;
        Assert.Empty(_fixture.Editing.Updated);
    }

    [Fact]
    public async Task Deleting_an_occurrence_asks_which_occurrences_and_mentions_cancellations_to_guests()
    {
        CalendarEventEditorViewModel editor = await _fixture.OpenAsync(Occurrence(Meeting()));

        Task delete = editor.DeleteCommand.ExecuteAsync(null);

        Assert.True(editor.ScopePrompt.IsOpen);
        Assert.True(editor.ScopePrompt.IsDestructive);
        Assert.Equal(CalendarEditingStrings.Get("Scope.GuestsCancel"), editor.ScopePrompt.Message);
        editor.ScopePrompt.Choose(CalendarEditScope.ThisOccurrence);
        await delete;

        CalendarDeleteRequest request = Assert.Single(_fixture.Editing.Deleted);
        Assert.Equal(CalendarEditScope.ThisOccurrence, request.Scope);
        Assert.Empty(_fixture.Confirmations.Shown);
    }

    [Theory]
    [InlineData("台北")]
    [InlineData("Taipei")]
    [InlineData("taipei")]
    [InlineData("Asia/")]
    [InlineData("+8")]
    [InlineData("UTC+08:00")]
    [InlineData("GMT+8")]
    public async Task The_time_zone_search_finds_a_zone_by_name_city_or_offset(string query)
    {
        CalendarEventEditorViewModel editor = await _fixture.OpenAsync(Event(Meeting(fields => fields with { TimeZone = "Europe/London", Start = CalendarTime.At(new DateTimeOffset(2026, 12, 22, 10, 0, 0, TimeSpan.Zero)), End = CalendarTime.At(new DateTimeOffset(2026, 12, 22, 11, 0, 0, TimeSpan.Zero)) })));

        editor.TimeZone.IsOpen = true;
        editor.TimeZone.SearchText = query;

        Assert.Contains(editor.TimeZone.Results, zone => zone.Id == "Asia/Taipei");
        Assert.DoesNotContain(editor.TimeZone.Results, zone => zone.Id == "America/New_York");
    }

    [Fact]
    public async Task The_offset_search_matches_half_hour_offsets_and_nothing_found_is_said()
    {
        CalendarEventEditorViewModel editor = await _fixture.OpenAsync(Event(Meeting()));
        editor.TimeZone.IsOpen = true;

        editor.TimeZone.SearchText = "+5:30";
        Assert.Equal(["Asia/Kolkata"], editor.TimeZone.Results.Select(zone => zone.Id));

        editor.TimeZone.SearchText = "Atlantis";
        Assert.True(editor.TimeZone.HasNoResults);
    }

    [Fact]
    public async Task Choosing_a_zone_keeps_the_wall_times_in_the_new_zone()
    {
        CalendarEventEditorViewModel editor = await _fixture.OpenAsync(Event(Meeting()));

        editor.TimeZone.IsOpen = true;
        editor.TimeZone.ChooseCommand.Execute(editor.TimeZone.Results.Single(zone => zone.Id == "America/New_York"));
        CalendarEventFields fields = editor.Build();

        Assert.False(editor.TimeZone.IsOpen);
        Assert.Equal("America/New_York", fields.TimeZone);
        Assert.Equal(CalendarTime.At(new DateTimeOffset(2026, 12, 22, 10, 0, 0, TimeSpan.FromHours(-5))), fields.Start);
        Assert.Equal(CalendarTime.At(new DateTimeOffset(2026, 12, 22, 11, 0, 0, TimeSpan.FromHours(-5))), fields.End);
    }

    [Fact]
    public async Task An_event_in_another_zone_shows_its_wall_time_in_that_zone()
    {
        CalendarEventFields seen = Meeting(fields => fields with
        {
            TimeZone = "America/New_York",
            Start = CalendarTime.At(new DateTimeOffset(2026, 7, 1, 9, 0, 0, TimeSpan.FromHours(-4))),
            End = CalendarTime.At(new DateTimeOffset(2026, 7, 1, 9, 30, 0, TimeSpan.FromHours(-4))),
        });

        CalendarEventEditorViewModel editor = await _fixture.OpenAsync(Event(seen));

        Assert.Equal("09:00", editor.StartTime);
        Assert.Equal("09:30", editor.EndTime);
        Assert.Contains("America/New_York", editor.TimeZone.Text, StringComparison.Ordinal);
        Assert.Contains("UTC-04:00", editor.TimeZone.Text, StringComparison.Ordinal);
    }

    [Fact]
    public async Task An_unrecognized_zone_shows_its_original_name_and_is_kept()
    {
        CalendarEventFields seen = Meeting(fields => fields with { TimeZone = "Customized Time Zone" });
        CalendarEventEditorViewModel editor = await _fixture.OpenAsync(Event(seen));

        Assert.True(editor.TimeZone.IsUnrecognized);
        Assert.Equal(CalendarEditingStrings.Format("TimeZone.Unrecognized", "Customized Time Zone"), editor.TimeZone.Text);
        editor.Summary = "Renamed";
        Assert.Equal("Customized Time Zone", editor.Build().TimeZone);
        Assert.Equal(seen.Start, editor.Build().Start);

        // 改時間時以原文的位移換算，名稱不變
        editor.StartTime = "11:00";
        CalendarEventFields moved = editor.Build();
        Assert.Equal("Customized Time Zone", moved.TimeZone);
        Assert.Equal(CalendarTime.At(Taipei(2026, 12, 22, 11)), moved.Start);
        Assert.Equal(CalendarTime.At(Taipei(2026, 12, 22, 12)), moved.End);
    }

    [Fact]
    public async Task A_floating_event_stays_floating_until_a_zone_is_chosen()
    {
        CalendarEventFields seen = Meeting(fields => fields with
        {
            TimeZone = null,
            Start = CalendarTime.FloatingAt(new DateTime(2026, 12, 22, 10, 0, 0)),
            End = CalendarTime.FloatingAt(new DateTime(2026, 12, 22, 11, 0, 0)),
        });
        CalendarEventEditorViewModel editor = await _fixture.OpenAsync(Event(seen));

        Assert.True(editor.TimeZone.IsFloating);
        editor.StartTime = "12:00";
        Assert.Equal(CalendarTime.FloatingAt(new DateTime(2026, 12, 22, 12, 0, 0)), editor.Build().Start);

        editor.TimeZone.Choose("Asia/Taipei");
        Assert.Equal(CalendarTime.At(Taipei(2026, 12, 22, 12)), editor.Build().Start);
        Assert.Equal("Asia/Taipei", editor.Build().TimeZone);
    }

    [Fact]
    public async Task A_skipped_wall_time_moves_forward_like_the_time_zone_layer()
    {
        CalendarEventFields seen = Meeting(fields => fields with
        {
            TimeZone = "America/New_York",
            Start = CalendarTime.At(new DateTimeOffset(2026, 3, 8, 1, 0, 0, TimeSpan.FromHours(-5))),
            End = CalendarTime.At(new DateTimeOffset(2026, 3, 8, 4, 0, 0, TimeSpan.FromHours(-4))),
        });
        CalendarEventEditorViewModel editor = await _fixture.OpenAsync(Event(seen));

        editor.StartTime = "02:30";

        Assert.Equal("05:30", editor.EndTime);
        Assert.Equal(CalendarTime.At(new DateTimeOffset(2026, 3, 8, 3, 30, 0, TimeSpan.FromHours(-4))), editor.Build().Start);
    }
}
