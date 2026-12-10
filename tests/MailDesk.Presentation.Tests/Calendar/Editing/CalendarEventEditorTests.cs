using MailDesk.Core.Calendar;
using MailDesk.Core.Invites;
using MailDesk.Core.Mailbox;
using MailDesk.Presentation.Calendar;
using MailDesk.Presentation.Calendar.Editing;
using MailDesk.Presentation.Compose.Recipients;
using MailDesk.Presentation.Feedback;
using static MailDesk.Presentation.Tests.Calendar.Editing.EditorFixture;

namespace MailDesk.Presentation.Tests.Calendar.Editing;

/// <summary>
/// 事件編輯器：新事件的預設值、全天的切換、驗證、依角色的限制、沒有改過的欄位原樣送出、來賓、提醒、暫存與送出、
/// 範圍的詢問、捨棄修改的確認、刪除與每個結果的說明。
/// </summary>
public sealed class CalendarEventEditorTests
{
    private readonly EditorFixture _fixture = new();

    [Fact]
    public async Task A_new_event_starts_at_the_next_half_hour_for_one_hour_in_the_local_zone_with_the_default_calendar_and_reminder()
    {
        CalendarEventEditorViewModel editor = await _fixture.CreateAsync();
        CalendarEventFields fields = editor.Build();

        Assert.True(editor.IsNew);
        Assert.Equal(CalendarTime.At(Taipei(2026, 12, 24, 15, 30)), fields.Start);
        Assert.Equal(CalendarTime.At(Taipei(2026, 12, 24, 16, 30)), fields.End);
        Assert.Equal("Asia/Taipei", fields.TimeZone);
        Assert.Equal("Asia/Taipei", editor.TimeZone.SelectedId);
        Assert.Equal(FakeCalendarEditing.Family, editor.SelectedCalendar!.Value.Id);
        Assert.Equal([new CalendarAlarm(TimeSpan.FromMinutes(-10))], fields.Alarms);
        Assert.Equal(CalendarTransparency.Busy, fields.Transparency);
        Assert.Equal("15:30", editor.StartTime);
        Assert.Equal("16:30", editor.EndTime);
        Assert.False(editor.IsDirty);
        Assert.Equal(CalendarEditingStrings.Get("Title.New"), editor.Title);
    }

    [Fact]
    public async Task At_exactly_a_half_hour_the_new_event_starts_at_the_following_one()
    {
        var fixture = new EditorFixture(Taipei(2026, 12, 24, 15, 30));

        CalendarEventEditorViewModel editor = await fixture.CreateAsync();

        Assert.Equal(CalendarTime.At(Taipei(2026, 12, 24, 16)), editor.Build().Start);
    }

    [Fact]
    public async Task Without_a_last_used_calendar_the_first_writable_calendar_is_chosen()
    {
        _fixture.Editing.DefaultCalendar = null;

        CalendarEventEditorViewModel editor = await _fixture.CreateAsync();

        Assert.Equal(FakeCalendarEditing.Work, editor.SelectedCalendar!.Value.Id);
        Assert.Equal([new AccountId(1)], editor.GuestFields.SuggestionAccounts);
    }

    [Fact]
    public async Task Without_any_writable_calendar_a_new_event_cannot_be_saved_and_says_why()
    {
        _fixture.Editing.Calendars.Clear();
        _fixture.Editing.DefaultCalendar = null;

        CalendarEventEditorViewModel editor = await _fixture.CreateAsync();

        Assert.Null(editor.SelectedCalendar);
        Assert.False(editor.SaveCommand.CanExecute(null));
        Assert.Contains(CalendarEditingStrings.Get("Notice.NoCalendars"), editor.Notices);
    }

    [Fact]
    public async Task A_new_event_from_a_time_slot_uses_that_slot()
    {
        CalendarEventEditorViewModel editor = await _fixture.CreateAsync(CalendarTime.At(Taipei(2026, 12, 25, 9)), CalendarTime.At(Taipei(2026, 12, 25, 9, 45)));

        Assert.Equal(CalendarTime.At(Taipei(2026, 12, 25, 9)), editor.Build().Start);
        Assert.Equal(CalendarTime.At(Taipei(2026, 12, 25, 9, 45)), editor.Build().End);
    }

    [Fact]
    public async Task A_new_event_from_a_day_is_an_all_day_event_shown_as_free_without_reminders()
    {
        CalendarEventEditorViewModel editor = await _fixture.CreateAsync(CalendarTime.OnDate(new DateOnly(2026, 12, 25)));
        CalendarEventFields fields = editor.Build();

        Assert.True(editor.IsAllDay);
        Assert.Equal(CalendarTime.OnDate(new DateOnly(2026, 12, 25)), fields.Start);
        Assert.Equal(CalendarTime.OnDate(new DateOnly(2026, 12, 26)), fields.End);
        Assert.Null(fields.TimeZone);
        Assert.Empty(fields.Alarms);
        Assert.Equal(CalendarTransparency.Free, fields.Transparency);
        Assert.Equal(new DateTime(2026, 12, 25), editor.EndDate);
    }

    [Fact]
    public async Task Switching_to_all_day_takes_the_start_and_end_dates_and_shows_the_event_as_free()
    {
        CalendarEventEditorViewModel editor = await _fixture.OpenAsync(Event(Meeting(fields => fields with { End = CalendarTime.At(Taipei(2026, 12, 23, 11)) })));

        editor.IsAllDay = true;
        CalendarEventFields fields = editor.Build();

        Assert.Equal(CalendarTime.OnDate(new DateOnly(2026, 12, 22)), fields.Start);
        Assert.Equal(CalendarTime.OnDate(new DateOnly(2026, 12, 24)), fields.End);
        Assert.Null(fields.TimeZone);
        Assert.Equal(CalendarTransparency.Free, fields.Transparency);
        Assert.True(editor.IsDirty);
    }

    [Fact]
    public async Task Switching_to_timed_takes_nine_to_ten_on_the_start_date_in_the_local_zone_and_drops_reminders_after_the_start()
    {
        CalendarEventFields allDay = new()
        {
            Start = CalendarTime.OnDate(new DateOnly(2026, 12, 22)),
            End = CalendarTime.OnDate(new DateOnly(2026, 12, 24)),
            Transparency = CalendarTransparency.Free,
            Alarms = [new CalendarAlarm(TimeSpan.FromHours(-15)), new CalendarAlarm(TimeSpan.FromHours(9))],
        };
        CalendarEventEditorViewModel editor = await _fixture.OpenAsync(Event(allDay));

        editor.IsAllDay = false;
        CalendarEventFields fields = editor.Build();

        Assert.Equal(CalendarTime.At(Taipei(2026, 12, 22, 9)), fields.Start);
        Assert.Equal(CalendarTime.At(Taipei(2026, 12, 22, 10)), fields.End);
        Assert.Equal("Asia/Taipei", fields.TimeZone);
        Assert.Equal(CalendarTransparency.Busy, fields.Transparency);
        Assert.Equal([new CalendarAlarm(TimeSpan.FromHours(-15))], fields.Alarms);
    }

    [Fact]
    public async Task Moving_the_start_moves_the_end_and_keeps_the_length()
    {
        CalendarEventEditorViewModel editor = await _fixture.OpenAsync(Event(Meeting()));

        editor.StartTime = "14:30";
        editor.StartDate = new DateTime(2026, 12, 23);

        Assert.Equal("15:30", editor.EndTime);
        Assert.Equal(new DateTime(2026, 12, 23), editor.EndDate);
        Assert.Equal(CalendarTime.At(Taipei(2026, 12, 23, 14, 30)), editor.Build().Start);
    }

    [Fact]
    public async Task An_end_before_the_start_blocks_saving_and_is_explained_where_the_time_is()
    {
        CalendarEventEditorViewModel editor = await _fixture.OpenAsync(Event(Meeting()));

        editor.EndTime = "09:00";
        await editor.SaveCommand.ExecuteAsync(null);

        Assert.Equal(CalendarEditingStrings.Get("Time.Error.EndBeforeStart"), editor.TimeError);
        Assert.Equal(editor.TimeError, editor.Problem);
        Assert.Empty(_fixture.Editing.Updated);
        Assert.False(editor.IsClosed);
    }

    [Theory]
    [InlineData("9")]
    [InlineData("25:00")]
    [InlineData("noon")]
    public async Task A_time_that_is_not_hours_and_minutes_is_an_error(string text)
    {
        CalendarEventEditorViewModel editor = await _fixture.OpenAsync(Event(Meeting()));

        editor.EndTime = text;

        Assert.Equal(CalendarEditingStrings.Get("Time.Error.Format"), editor.TimeError);
        Assert.True(editor.IsDirty);
    }

    [Fact]
    public async Task An_all_day_event_ending_before_it_starts_is_an_error_but_an_equal_end_is_allowed()
    {
        CalendarEventEditorViewModel editor = await _fixture.CreateAsync(CalendarTime.OnDate(new DateOnly(2026, 12, 25)));

        editor.EndDate = new DateTime(2026, 12, 25);
        Assert.Null(editor.TimeError);
        editor.EndDate = new DateTime(2026, 12, 24);

        Assert.Equal(CalendarEditingStrings.Get("Time.Error.EndDayBeforeStart"), editor.TimeError);
    }

    [Fact]
    public async Task An_empty_title_is_allowed()
    {
        CalendarEventEditorViewModel editor = await _fixture.CreateAsync();

        await editor.SaveCommand.ExecuteAsync(null);

        CalendarCreateRequest request = Assert.Single(_fixture.Editing.Created);
        Assert.Equal(string.Empty, request.Fields.Summary);
        Assert.Equal(FakeCalendarEditing.Family, request.Calendar);
    }

    [Fact]
    public async Task An_invalid_guest_address_blocks_saving()
    {
        CalendarEventEditorViewModel editor = await _fixture.OpenAsync(Event(Meeting()));

        editor.Guests.InputText = "not an address";
        await editor.SaveCommand.ExecuteAsync(null);

        Assert.Equal(CalendarEditingStrings.Format("Guests.Invalid", "not an address"), editor.Problem);
        Assert.Empty(_fixture.Editing.Updated);
    }

    [Fact]
    public async Task Untouched_fields_are_sent_exactly_as_seen()
    {
        CalendarEventFields seen = Meeting(fields => fields with
        {
            Description = "Line one\nLine two",
            Guests =
            [
                .. fields.Guests,
                new CalendarAttendee(new InvitePerson("Room booking", string.Empty), CalendarAttendeeRole.NonParticipant, InviteParticipation.Accepted),
                new CalendarAttendee(new InvitePerson(null, "bob@example.org"), CalendarAttendeeRole.Optional, InviteParticipation.Tentative),
            ],
        });
        CalendarEventEditorViewModel editor = await _fixture.OpenAsync(Event(seen));

        editor.Description = "Line one\r\nLine two";
        editor.Summary = "Design review (moved)";
        CalendarEventFields changed = editor.Build();

        Assert.Same(seen.Guests, changed.Guests);
        Assert.Same(seen.Alarms, changed.Alarms);
        Assert.Equal(seen.Start, changed.Start);
        Assert.Equal(seen.End, changed.End);
        Assert.Equal(seen.Description, changed.Description);
        Assert.Equal([CalendarEditField.Summary], CalendarEventFieldsComparison.Differences(seen, changed));
    }

    [Fact]
    public async Task Guests_keep_their_role_and_answer_and_new_guests_have_not_answered()
    {
        CalendarEventFields seen = Meeting(fields => fields with
        {
            Guests =
            [
                .. fields.Guests,
                new CalendarAttendee(new InvitePerson("Room booking", string.Empty), CalendarAttendeeRole.NonParticipant, InviteParticipation.Accepted),
            ],
        });
        CalendarEventEditorViewModel editor = await _fixture.OpenAsync(Event(seen));

        editor.Guests.Add([new EmailAddress("Carol", "carol@example.net")], RecipientChangeSource.User);
        CalendarEventFields changed = editor.Build();

        Assert.Equal(3, changed.Guests.Count);
        Assert.Equal(seen.Guests[0], changed.Guests[0]);
        Assert.Equal(seen.Guests[1], changed.Guests[1]);
        Assert.Equal(new CalendarAttendee(new InvitePerson("Carol", "carol@example.net"), CalendarAttendeeRole.Required, InviteParticipation.NeedsAction), changed.Guests[2]);
        Assert.Equal(
            [
                CalendarEditingStrings.Format("Guests.Status", "Alice Chen", CalendarStrings.Get("Answer.Accepted")),
                CalendarEditingStrings.Format("Guests.Status", "Carol", CalendarStrings.Get("Answer.NeedsAction")),
                CalendarEditingStrings.Format("Guests.NonEmail", "Room booking"),
            ],
            editor.GuestRows.Select(row => row.Text));
    }

    [Fact]
    public async Task Removing_a_guest_removes_only_that_guest()
    {
        CalendarEventEditorViewModel editor = await _fixture.OpenAsync(Event(Meeting()));

        editor.Guests.Remove(editor.Guests.Tokens[0], RecipientChangeSource.User);

        Assert.Empty(editor.Build().Guests);
        Assert.True(editor.IsDirty);
    }

    [Fact]
    public async Task With_guests_the_organizer_sends_instead_of_saving_and_is_told_guests_get_an_update()
    {
        CalendarEventEditorViewModel editor = await _fixture.OpenAsync(Event(Meeting()));
        Assert.Equal(CalendarEditingStrings.Get("Action.Save"), editor.SaveText);

        editor.Location = "Room 4";

        Assert.Equal(CalendarEditingStrings.Get("Action.Send"), editor.SaveText);
        Assert.Equal(CalendarEditingStrings.Get("Action.SendHelp"), editor.SaveHelp);
    }

    [Fact]
    public async Task Changing_only_reminders_or_show_as_saves_without_sending()
    {
        CalendarEventEditorViewModel editor = await _fixture.OpenAsync(Event(Meeting()));

        editor.SelectedShowAs = editor.ShowAsChoices.Single(choice => choice.Value == CalendarTransparency.Free);
        editor.Alarms.Add();

        Assert.True(editor.IsDirty);
        Assert.Equal(CalendarEditingStrings.Get("Action.Save"), editor.SaveText);
        Assert.Null(editor.SaveHelp);
    }

    [Fact]
    public async Task A_new_event_with_guests_tells_that_guests_get_an_invitation()
    {
        CalendarEventEditorViewModel editor = await _fixture.CreateAsync();

        editor.Guests.Add([new EmailAddress(null, "dave@example.com")], RecipientChangeSource.User);

        Assert.Equal(CalendarEditingStrings.Get("Action.Send"), editor.SaveText);
        Assert.Equal(CalendarEditingStrings.Get("Action.SendHelp.New"), editor.SaveHelp);
    }

    [Fact]
    public async Task A_guest_can_change_only_reminders_and_show_as_and_can_propose_a_new_time()
    {
        CalendarEventFields seen = Meeting();
        CalendarEventEditorViewModel editor = await _fixture.OpenAsync(Event(seen, target => target with { Role = CalendarEventRole.Guest, CanSplit = false }));

        editor.Summary = "Renamed";
        editor.Location = "Elsewhere";
        editor.IsAllDay = true;
        editor.StartTime = "08:00";
        editor.SelectedShowAs = editor.ShowAsChoices.Single(choice => choice.Value == CalendarTransparency.Free);
        editor.Alarms.Rows[0].SelectedChoice = editor.Alarms.Rows[0].Choices.Single(choice => choice.Offset == TimeSpan.FromMinutes(-30));
        CalendarEventFields changed = editor.Build();

        Assert.True(editor.IsGuest);
        Assert.False(editor.CanEditDetails);
        Assert.False(editor.IsAllDay);
        Assert.False(editor.TimeZone.IsEnabled);
        Assert.False(editor.Recurrence.IsEnabled);
        Assert.True(editor.Alarms.IsEditable);
        Assert.Equal(
            [CalendarEditField.Transparency, CalendarEditField.Alarms],
            CalendarEventFieldsComparison.Differences(seen, changed));
        Assert.Contains(CalendarEditingStrings.Get("Notice.Guest"), editor.Notices);
        Assert.Equal(CalendarEditingStrings.Get("Title.Guest"), editor.Title);
        Assert.Equal(CalendarEditingStrings.Get("Action.Remove"), editor.DeleteText);
        Assert.Equal(
            CalendarEditingStrings.Format("Guests.Status", CalendarEditingStrings.Format("Guests.Person", "Alice Chen", "alice@example.com"), CalendarStrings.Get("Answer.Accepted")),
            Assert.Single(editor.GuestRows).Text);

        Assert.True(editor.CanProposeNewTime);
        await editor.ProposeNewTimeCommand.ExecuteAsync(null);
        Assert.Same(editor.Event, Assert.Single(_fixture.Proposals));
    }

    [Fact]
    public async Task A_read_only_event_does_not_open_the_editor()
    {
        _fixture.Editing.Loaded = Event(Meeting(), target => target with { Role = CalendarEventRole.ReadOnly });

        Assert.Null(await _fixture.Factory.OpenAsync(new CalendarResourceId(5), null, TestContext.Current.CancellationToken));
    }

    [Fact]
    public async Task A_missing_event_does_not_open_the_editor()
    {
        _fixture.Editing.Loaded = null;

        Assert.Null(await _fixture.Factory.OpenAsync(new CalendarResourceId(5), null, TestContext.Current.CancellationToken));
    }

    [Fact]
    public async Task Reminders_can_be_added_up_to_the_limit()
    {
        CalendarEventEditorViewModel editor = await _fixture.OpenAsync(Event(Meeting(), target => target with { MaxAlarms = 3 }));

        editor.Alarms.Add();
        editor.Alarms.Add();
        editor.Alarms.Add();

        Assert.Equal(3, editor.Alarms.Rows.Count);
        Assert.False(editor.Alarms.AddCommand.CanExecute(null));
        Assert.Equal(CalendarEditingStrings.Format("Alarms.Limit", 3), editor.Alarms.LimitText);
    }

    [Fact]
    public async Task A_custom_reminder_is_hours_before_the_start_and_out_of_range_values_are_errors()
    {
        CalendarEventEditorViewModel editor = await _fixture.OpenAsync(Event(Meeting()));
        CalendarAlarmRowViewModel row = editor.Alarms.Rows[0];

        row.SelectedChoice = row.Choices.Single(choice => choice.IsCustom);
        Assert.Equal("10", row.AmountText);
        row.SelectedUnit = row.Units[1];
        row.AmountText = "3";

        Assert.Equal([new CalendarAlarm(TimeSpan.FromHours(-3))], editor.Build().Alarms);

        row.AmountText = "5";
        row.SelectedUnit = row.Units[3];
        Assert.Equal(CalendarEditingStrings.Get("Alarms.CustomError"), editor.Alarms.Error);
        await editor.SaveCommand.ExecuteAsync(null);
        Assert.Empty(_fixture.Editing.Updated);
    }

    [Fact]
    public async Task Reminders_that_cannot_be_shown_are_read_only_and_sent_as_seen()
    {
        CalendarEventFields seen = Meeting();
        CalendarEventEditorViewModel editor = await _fixture.OpenAsync(Event(seen, target => target with { AlarmsEditable = false }));

        editor.Alarms.Add();

        Assert.False(editor.Alarms.IsEditable);
        Assert.False(editor.Alarms.AddCommand.CanExecute(null));
        Assert.Equal(CalendarEditingStrings.Get("Alarms.ReadOnly"), editor.Alarms.ReadOnlyNotice);
        Assert.Same(seen.Alarms, editor.Build().Alarms);
    }

    [Fact]
    public async Task Reminder_choices_differ_for_timed_and_all_day_events()
    {
        CalendarEventEditorViewModel editor = await _fixture.OpenAsync(Event(Meeting()));
        Assert.Equal(
            [TimeSpan.Zero, TimeSpan.FromMinutes(-5), TimeSpan.FromMinutes(-10), TimeSpan.FromMinutes(-15), TimeSpan.FromMinutes(-30), TimeSpan.FromHours(-1), TimeSpan.FromHours(-2), TimeSpan.FromDays(-1), TimeSpan.FromDays(-7), null],
            editor.Alarms.Rows[0].Choices.Select(choice => choice.Offset));

        editor.IsAllDay = true;
        editor.Alarms.Add();

        Assert.Equal(
            [TimeSpan.FromHours(9), TimeSpan.FromHours(-15), TimeSpan.FromDays(-7) + TimeSpan.FromHours(9), null],
            editor.Alarms.Rows[1].Choices.Select(choice => choice.Offset));
        Assert.Equal(TimeSpan.FromHours(9), editor.Alarms.Rows[1].Offset);
    }

    [Fact]
    public async Task Saving_a_single_event_updates_all_occurrences_and_closes_with_the_result()
    {
        CalendarEventEditorViewModel editor = await _fixture.OpenAsync(Event(Meeting()));
        CalendarEventSavedEventArgs? saved = null;
        int closed = 0;
        editor.Saved += (_, e) => saved = e;
        editor.Closed += (_, _) => closed++;

        editor.Summary = "Design review v2";
        await editor.SaveCommand.ExecuteAsync(null);

        CalendarUpdateRequest request = Assert.Single(_fixture.Editing.Updated);
        Assert.Equal(CalendarEditScope.AllOccurrences, request.Scope);
        Assert.Equal(new CalendarResourceId(5), request.Resource);
        Assert.Null(request.Occurrence);
        Assert.Same(editor.Seen, request.Seen);
        Assert.Equal("Design review v2", request.Changed.Summary);
        Assert.Equal(CalendarEditOutcome.Queued, saved?.Result.Outcome);
        Assert.False(saved!.Deleted);
        Assert.Equal(1, closed);
        Assert.True(editor.IsClosed);
        Assert.Equal([CalendarEventEditorViewModel.DescribeOutcome(CalendarEditOutcome.Queued)], _fixture.Notices);
    }

    [Fact]
    public async Task Saving_without_changes_closes_without_writing()
    {
        CalendarEventEditorViewModel editor = await _fixture.OpenAsync(Event(Meeting()));

        await editor.SaveCommand.ExecuteAsync(null);

        Assert.Empty(_fixture.Editing.Updated);
        Assert.True(editor.IsClosed);
    }

    [Theory]
    [InlineData(CalendarEditOutcome.NotSyncing)]
    [InlineData(CalendarEditOutcome.CalendarNotWritable)]
    [InlineData(CalendarEditOutcome.NotAllowed)]
    [InlineData(CalendarEditOutcome.EventNotFound)]
    [InlineData(CalendarEditOutcome.InvalidFields)]
    [InlineData(CalendarEditOutcome.ScopeNotAvailable)]
    [InlineData(CalendarEditOutcome.UnsafeContent)]
    public async Task An_outcome_other_than_queued_is_explained_in_the_editor_which_stays_open(CalendarEditOutcome outcome)
    {
        CalendarEventEditorViewModel editor = await _fixture.OpenAsync(Event(Meeting()));
        bool saved = false;
        editor.Saved += (_, _) => saved = true;
        _fixture.Editing.Outcome = outcome;

        editor.Summary = "Changed";
        await editor.SaveCommand.ExecuteAsync(null);

        Assert.Equal(CalendarEventEditorViewModel.DescribeOutcome(outcome), editor.Problem);
        Assert.False(editor.IsClosed);
        Assert.False(saved);
    }

    [Fact]
    public async Task No_change_from_the_service_closes_and_says_so()
    {
        CalendarEventEditorViewModel editor = await _fixture.OpenAsync(Event(Meeting()));
        _fixture.Editing.Outcome = CalendarEditOutcome.NoChange;

        editor.Summary = "Changed";
        await editor.SaveCommand.ExecuteAsync(null);

        Assert.True(editor.IsClosed);
        Assert.Equal([CalendarEventEditorViewModel.DescribeOutcome(CalendarEditOutcome.NoChange)], _fixture.Notices);
    }

    [Fact]
    public void Every_outcome_has_its_own_explanation()
    {
        List<string> texts = [.. Enum.GetValues<CalendarEditOutcome>().Select(outcome => CalendarEventEditorViewModel.DescribeOutcome(outcome))];
        texts.Add(CalendarEventEditorViewModel.DescribeOutcome(CalendarEditOutcome.Queued, deleted: true));

        Assert.All(texts, text => Assert.False(string.IsNullOrWhiteSpace(text)));
        Assert.Equal(texts.Count, texts.Distinct(StringComparer.Ordinal).Count());
    }

    [Fact]
    public async Task A_failure_of_the_service_is_reported_and_explained()
    {
        CalendarEventEditorViewModel editor = await _fixture.OpenAsync(Event(Meeting()));
        _fixture.Editing.Failure = new InvalidOperationException("boom");

        editor.Summary = "Changed";
        await editor.SaveCommand.ExecuteAsync(null);

        Assert.Equal(CalendarEditingStrings.Get("Error.Failed"), editor.Problem);
        Assert.Single(_fixture.Failures);
        Assert.False(editor.IsBusy);
    }

    [Fact]
    public async Task Closing_with_changes_asks_to_discard_and_keeps_editing_when_declined()
    {
        CalendarEventEditorViewModel editor = await _fixture.OpenAsync(Event(Meeting()));
        editor.Summary = "Changed";
        _fixture.Confirmations.Answers.Enqueue(ConfirmationChoice.Cancel);

        Assert.False(await editor.TryCloseAsync());

        ConfirmationDialog dialog = Assert.Single(_fixture.Confirmations.Shown);
        Assert.Equal(CalendarEditingStrings.Get("Discard.Title"), dialog.Title);
        Assert.Equal(CalendarEditingStrings.Get("Discard.Primary"), dialog.PrimaryText);
        Assert.Equal(ConfirmationChoice.Cancel, dialog.DefaultChoice);
        Assert.False(editor.IsClosed);

        _fixture.Confirmations.Answers.Enqueue(ConfirmationChoice.Primary);
        Assert.True(await editor.TryCloseAsync());
        Assert.True(editor.IsClosed);
    }

    [Fact]
    public async Task Closing_without_changes_does_not_ask()
    {
        CalendarEventEditorViewModel editor = await _fixture.OpenAsync(Event(Meeting()));
        bool closed = false;
        editor.Closed += (_, _) => closed = true;

        Assert.True(await editor.TryCloseAsync());

        Assert.Empty(_fixture.Confirmations.Shown);
        Assert.True(closed);
    }

    [Fact]
    public async Task Text_typed_into_the_guest_field_counts_as_a_change()
    {
        CalendarEventEditorViewModel editor = await _fixture.OpenAsync(Event(Meeting()));

        editor.Guests.InputText = "dav";

        Assert.True(editor.IsDirty);
    }

    [Fact]
    public async Task Escape_closes_the_innermost_open_part_first_and_then_the_editor()
    {
        CalendarEventEditorViewModel editor = await _fixture.OpenAsync(Event(Meeting()));
        editor.TimeZone.IsOpen = true;

        Assert.True(editor.HandleEscape());
        Assert.False(editor.TimeZone.IsOpen);
        Assert.False(editor.IsClosed);

        editor.Recurrence.SelectedChoice = editor.Recurrence.Choices.Single(choice => choice.Kind == CalendarRecurrenceChoiceKind.Custom);
        Assert.True(editor.HandleEscape());
        Assert.False(editor.Recurrence.IsCustomOpen);
        Assert.False(editor.IsClosed);

        Assert.True(editor.HandleEscape());
        await editor.CurrentClose;
        Assert.True(editor.IsClosed);
    }

    [Fact]
    public async Task Escape_with_changes_asks_before_closing()
    {
        CalendarEventEditorViewModel editor = await _fixture.OpenAsync(Event(Meeting()));
        editor.Location = "Changed";

        editor.HandleEscape();
        await editor.CurrentClose;

        Assert.Single(_fixture.Confirmations.Shown);
        Assert.False(editor.IsClosed);
    }

    [Fact]
    public async Task Escape_with_a_time_typed_but_not_applied_yet_asks_before_closing_and_keeps_the_typing()
    {
        CalendarEventEditorViewModel editor = await _fixture.OpenAsync(Event(Meeting()));
        string applied = editor.EndTime;
        editor.StartTimeInput = editor.StartTime;
        editor.EndTimeInput = "11:4";
        Assert.True(editor.IsDirty);
        _fixture.Confirmations.Answers.Enqueue(ConfirmationChoice.Cancel);

        editor.HandleEscape();
        await editor.CurrentClose;

        Assert.Single(_fixture.Confirmations.Shown);
        Assert.False(editor.IsClosed);
        Assert.Equal("11:4", editor.EndTimeInput);
        Assert.Equal(applied, editor.EndTime);
    }

    [Fact]
    public async Task A_typed_time_stops_counting_once_it_is_applied_typed_back_or_replaced_by_moving_the_start()
    {
        CalendarEventEditorViewModel editor = await _fixture.OpenAsync(Event(Meeting()));
        string start = editor.StartTime;

        editor.StartTimeInput = "08:15";
        Assert.True(editor.IsDirty);
        editor.StartTimeInput = " " + start;
        Assert.False(editor.IsDirty);

        // 移動開始時結束跟著移動，結束的文字框改顯示新的時間，之前打到一半的結束不再算
        editor.EndTimeInput = "23:0";
        editor.StartTimeInput = "08:15";
        editor.StartTime = "08:15";
        Assert.Null(editor.StartTimeInput);
        Assert.Null(editor.EndTimeInput);
        Assert.True(editor.IsDirty);
        editor.StartTime = start;
        Assert.False(editor.IsDirty);
    }

    [Fact]
    public async Task A_guest_cannot_change_the_time_so_text_in_the_read_only_time_box_is_not_a_change()
    {
        CalendarEventEditorViewModel editor = await _fixture.OpenAsync(Occurrence(Meeting(), target => target with { Role = CalendarEventRole.Guest, CanSplit = false }));

        editor.StartTimeInput = "08:15";

        Assert.False(editor.IsDirty);
    }

    [Fact]
    public async Task Deleting_a_single_event_with_guests_confirms_that_guests_get_a_cancellation()
    {
        CalendarEventEditorViewModel editor = await _fixture.OpenAsync(Event(Meeting()));
        CalendarEventSavedEventArgs? saved = null;
        editor.Saved += (_, e) => saved = e;
        _fixture.Confirmations.Answers.Enqueue(ConfirmationChoice.Primary);

        await editor.DeleteCommand.ExecuteAsync(null);

        ConfirmationDialog dialog = Assert.Single(_fixture.Confirmations.Shown);
        Assert.Equal(CalendarEditingStrings.Get("Delete.MessageGuests"), dialog.Message);
        Assert.True(dialog.IsDestructive);
        CalendarDeleteRequest request = Assert.Single(_fixture.Editing.Deleted);
        Assert.Equal(CalendarEditScope.AllOccurrences, request.Scope);
        Assert.True(saved?.Deleted);
        Assert.Equal([CalendarEventEditorViewModel.DescribeOutcome(CalendarEditOutcome.Queued, deleted: true)], _fixture.Notices);
    }

    [Fact]
    public async Task Deleting_without_guests_does_not_mention_cancellations_and_declining_keeps_the_event()
    {
        CalendarEventEditorViewModel editor = await _fixture.OpenAsync(Event(Meeting(fields => fields with { Guests = [] })));

        await editor.DeleteCommand.ExecuteAsync(null);

        Assert.Equal(CalendarEditingStrings.Get("Delete.Message"), Assert.Single(_fixture.Confirmations.Shown).Message);
        Assert.Empty(_fixture.Editing.Deleted);
        Assert.False(editor.IsClosed);
    }

    [Fact]
    public async Task A_guest_removes_the_whole_event_from_the_calendar()
    {
        CalendarEventEditorViewModel editor = await _fixture.OpenAsync(Occurrence(Meeting(), target => target with { Role = CalendarEventRole.Guest, CanSplit = false }));
        _fixture.Confirmations.Answers.Enqueue(ConfirmationChoice.Primary);

        await editor.DeleteCommand.ExecuteAsync(null);

        Assert.Equal(CalendarEditingStrings.Get("Remove.Title"), Assert.Single(_fixture.Confirmations.Shown).Title);
        Assert.False(editor.ScopePrompt.IsOpen);
        Assert.Equal(CalendarEditScope.AllOccurrences, Assert.Single(_fixture.Editing.Deleted).Scope);
    }
}
