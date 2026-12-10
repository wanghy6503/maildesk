using System.Globalization;
using MailDesk.Core.Calendar;
using MailDesk.Presentation.Calendar;
using MailDesk.Presentation.Tests.Calendar.Editing;
using MailDesk.Presentation.Tests.Commands;

namespace MailDesk.Presentation.Tests.Calendar;

/// <summary>
/// 拖曳與鍵盤的時間計算：放下的位置是本機的牆上時間、對齊、時間格與全天列互換、月檢視以天移動、計時事件保持經過的時間長度，
/// 以及日光節約時間的開始與結束（本機是紐約）、不存在與重複的牆上時間、原時區與本機不同的事件。
/// </summary>
public sealed class CalendarMovesTests
{
    private static readonly TimeSpan Est = TimeSpan.FromHours(-5);
    private static readonly TimeSpan Edt = TimeSpan.FromHours(-4);
    private static readonly DateOnly Tuesday = new(2026, 12, 22);

    private readonly FakeTimeZones _newYork = new() { LocalZoneId = "America/New_York" };
    private readonly FakeTimeZones _taipei = new();

    [Fact]
    public void Dragging_the_body_moves_the_start_by_the_pointer_distance_and_snaps_to_fifteen_minutes()
    {
        CalendarOccurrence meeting = Timed(new DateTimeOffset(2026, 12, 22, 9, 0, 0, Est), TimeSpan.FromHours(1));

        CalendarMoveTimes? moved = CalendarMoves.ForDrag(meeting, CalendarDragKind.Move, Grid(Tuesday, (9 * 60) + 10), Grid(Tuesday, (11 * 60) + 17), fine: false, _newYork);

        Assert.Equal(At(2026, 12, 22, 11, 0, Est), moved!.Value.Start.Instant);
        Assert.Equal(At(2026, 12, 22, 12, 0, Est), moved.Value.End.Instant);
    }

    [Fact]
    public void Holding_alt_snaps_to_one_minute()
    {
        CalendarOccurrence meeting = Timed(new DateTimeOffset(2026, 12, 22, 9, 0, 0, Est), TimeSpan.FromHours(1));

        CalendarMoveTimes? moved = CalendarMoves.ForDrag(meeting, CalendarDragKind.Move, Grid(Tuesday, (9 * 60) + 10), Grid(Tuesday, (11 * 60) + 17), fine: true, _newYork);

        Assert.Equal(At(2026, 12, 22, 11, 7, Est), moved!.Value.Start.Instant);
    }

    [Fact]
    public void Dragging_to_another_day_of_the_week_keeps_the_pointer_offset()
    {
        CalendarOccurrence meeting = Timed(new DateTimeOffset(2026, 12, 22, 10, 0, 0, Est), TimeSpan.FromMinutes(90));

        CalendarMoveTimes? moved = CalendarMoves.ForDrag(meeting, CalendarDragKind.Move, Grid(Tuesday, 10 * 60), Grid(Tuesday.AddDays(2), 14 * 60), fine: false, _newYork);

        Assert.Equal(At(2026, 12, 24, 14, 0, Est), moved!.Value.Start.Instant);
        Assert.Equal(At(2026, 12, 24, 15, 30, Est), moved.Value.End.Instant);
    }

    [Fact]
    public void An_all_day_event_dragged_to_the_grid_becomes_a_one_hour_timed_event_in_the_local_zone()
    {
        CalendarOccurrence holiday = AllDay(Tuesday, 2);

        CalendarMoveTimes? moved = CalendarMoves.ForDrag(holiday, CalendarDragKind.Move, AllDayRow(Tuesday), Grid(Tuesday.AddDays(1), (13 * 60) + 5), fine: false, _newYork);
        CalendarEventFields seen = AllDayFields(Tuesday, 2) with { Alarms = [new CalendarAlarm(TimeSpan.FromHours(9)), new CalendarAlarm(TimeSpan.FromHours(-15))] };
        CalendarEventFields fields = CalendarMoves.Apply(seen, moved!.Value, _newYork);

        Assert.Equal(At(2026, 12, 23, 13, 0, Est), fields.Start.Instant);
        Assert.Equal(At(2026, 12, 23, 14, 0, Est), fields.End.Instant);
        Assert.Equal("America/New_York", fields.TimeZone);
        Assert.False(fields.IsAllDay);

        // 與編輯器切換全天相同：計時的預設是忙碌，開始之後的提醒（當天上午 9 點）去掉，開始之前的保留
        Assert.Equal(CalendarTransparency.Busy, fields.Transparency);
        Assert.Equal([new CalendarAlarm(TimeSpan.FromHours(-15))], fields.Alarms);
        Assert.Equal(seen.Alarms, CalendarMoves.Apply(seen, moved.Value, _newYork, alarmsEditable: false).Alarms);
    }

    [Fact]
    public void A_timed_event_dragged_to_the_all_day_row_becomes_a_one_day_all_day_event_without_a_zone()
    {
        CalendarOccurrence meeting = Timed(new DateTimeOffset(2026, 12, 22, 10, 0, 0, Est), TimeSpan.FromHours(2));

        CalendarMoveTimes? moved = CalendarMoves.ForDrag(meeting, CalendarDragKind.Move, Grid(Tuesday, 10 * 60), AllDayRow(Tuesday.AddDays(3)), fine: false, _newYork);
        CalendarEventFields fields = CalendarMoves.Apply(TimedFields(meeting, "America/New_York"), moved!.Value, _newYork);

        Assert.Equal(CalendarTime.OnDate(Tuesday.AddDays(3)), fields.Start);
        Assert.Equal(CalendarTime.OnDate(Tuesday.AddDays(4)), fields.End);
        Assert.Null(fields.TimeZone);
        Assert.Equal(CalendarTransparency.Free, fields.Transparency);
    }

    [Fact]
    public void All_day_events_move_by_days_in_the_all_day_row_and_keep_their_length()
    {
        CalendarOccurrence trip = AllDay(Tuesday, 3);

        CalendarMoveTimes? moved = CalendarMoves.ForDrag(trip, CalendarDragKind.Move, AllDayRow(Tuesday.AddDays(1)), AllDayRow(Tuesday.AddDays(-1)), fine: false, _newYork);

        Assert.Equal(CalendarTime.OnDate(Tuesday.AddDays(-2)), moved!.Value.Start);
        Assert.Equal(CalendarTime.OnDate(Tuesday.AddDays(1)), moved.Value.End);
    }

    [Fact]
    public void The_month_view_moves_a_timed_event_to_another_day_at_the_same_local_time()
    {
        CalendarOccurrence meeting = Timed(new DateTimeOffset(2026, 12, 22, 16, 45, 0, Est), TimeSpan.FromMinutes(30));

        CalendarMoveTimes? moved = CalendarMoves.ForDrag(meeting, CalendarDragKind.Move, Month(Tuesday), Month(new DateOnly(2027, 1, 5)), fine: false, _newYork);

        Assert.Equal(At(2027, 1, 5, 16, 45, Est), moved!.Value.Start.Instant);
        Assert.Equal(At(2027, 1, 5, 17, 15, Est), moved.Value.End.Instant);
    }

    [Fact]
    public void Dragging_the_edges_changes_only_the_start_or_the_end_and_keeps_at_least_one_step()
    {
        CalendarOccurrence meeting = Timed(new DateTimeOffset(2026, 12, 22, 10, 0, 0, Est), TimeSpan.FromHours(1));

        CalendarMoveTimes? longer = CalendarMoves.ForDrag(meeting, CalendarDragKind.ResizeEnd, Grid(Tuesday, 11 * 60), Grid(Tuesday, (12 * 60) + 20), fine: false, _newYork);
        CalendarMoveTimes? earlier = CalendarMoves.ForDrag(meeting, CalendarDragKind.ResizeStart, Grid(Tuesday, 10 * 60), Grid(Tuesday, (8 * 60) + 50), fine: false, _newYork);
        CalendarMoveTimes? collapsed = CalendarMoves.ForDrag(meeting, CalendarDragKind.ResizeEnd, Grid(Tuesday, 11 * 60), Grid(Tuesday, 9 * 60), fine: false, _newYork);
        CalendarMoveTimes? toAllDay = CalendarMoves.ForDrag(meeting, CalendarDragKind.ResizeEnd, Grid(Tuesday, 11 * 60), AllDayRow(Tuesday), fine: false, _newYork);

        Assert.Equal((At(2026, 12, 22, 10, 0, Est), At(2026, 12, 22, 12, 15, Est)), (longer!.Value.Start.Instant, longer.Value.End.Instant));
        Assert.Equal((At(2026, 12, 22, 8, 45, Est), At(2026, 12, 22, 11, 0, Est)), (earlier!.Value.Start.Instant, earlier.Value.End.Instant));
        Assert.Equal(At(2026, 12, 22, 10, 15, Est), collapsed!.Value.End.Instant);
        Assert.Null(toAllDay);
    }

    [Fact]
    public void Moving_saturday_nine_to_sunday_nine_across_the_start_of_daylight_saving_keeps_the_wall_time_and_the_hour()
    {
        CalendarOccurrence meeting = Timed(new DateTimeOffset(2027, 3, 13, 9, 0, 0, Est), TimeSpan.FromHours(1));
        DateOnly saturday = new(2027, 3, 13);

        CalendarMoveTimes? dragged = CalendarMoves.ForDrag(meeting, CalendarDragKind.Move, Grid(saturday, 9 * 60), Grid(saturday.AddDays(1), 9 * 60), fine: false, _newYork);
        CalendarMoveTimes? keyed = CalendarMoves.ForKey(meeting, CalendarKeyMove.NextDay, _newYork);

        Assert.Equal(new DateTimeOffset(2027, 3, 14, 9, 0, 0, Edt), dragged!.Value.Start.Instant);
        Assert.Equal(new DateTimeOffset(2027, 3, 14, 10, 0, 0, Edt), dragged.Value.End.Instant);
        Assert.Equal(dragged, keyed);
    }

    [Fact]
    public void Moving_saturday_nine_to_sunday_nine_across_the_end_of_daylight_saving_keeps_the_wall_time_and_the_hour()
    {
        CalendarOccurrence meeting = Timed(new DateTimeOffset(2026, 10, 31, 9, 0, 0, Edt), TimeSpan.FromHours(1));

        CalendarMoveTimes? keyed = CalendarMoves.ForKey(meeting, CalendarKeyMove.NextDay, _newYork);

        Assert.Equal(new DateTimeOffset(2026, 11, 1, 9, 0, 0, Est), keyed!.Value.Start.Instant);
        Assert.Equal(new DateTimeOffset(2026, 11, 1, 10, 0, 0, Est), keyed.Value.End.Instant);
    }

    [Fact]
    public void A_move_keeps_the_elapsed_length_even_when_the_new_time_spans_the_skipped_hour()
    {
        // 星期六 01:00 起的三小時移到星期日 01:00：經過的時間仍是三小時，牆上時間到 05:00（02:00 到 03:00 不存在）
        CalendarOccurrence night = Timed(new DateTimeOffset(2027, 3, 13, 1, 0, 0, Est), TimeSpan.FromHours(3));

        CalendarMoveTimes? keyed = CalendarMoves.ForKey(night, CalendarKeyMove.NextDay, _newYork);

        Assert.Equal(new DateTimeOffset(2027, 3, 14, 1, 0, 0, Est), keyed!.Value.Start.Instant);
        Assert.Equal(new DateTimeOffset(2027, 3, 14, 5, 0, 0, Edt), keyed.Value.End.Instant);
        Assert.Equal(TimeSpan.FromHours(3), keyed.Value.End.Instant - keyed.Value.Start.Instant);
    }

    [Fact]
    public void A_drop_on_a_wall_time_that_does_not_exist_moves_forward_to_one_that_does()
    {
        CalendarOccurrence meeting = Timed(new DateTimeOffset(2027, 3, 13, 9, 0, 0, Est), TimeSpan.FromHours(1));
        DateOnly sunday = new(2027, 3, 14);

        CalendarMoveTimes? moved = CalendarMoves.ForDrag(meeting, CalendarDragKind.Move, Grid(sunday.AddDays(-1), 9 * 60), Grid(sunday, (2 * 60) + 30), fine: false, _newYork);

        Assert.Equal(new DateTimeOffset(2027, 3, 14, 3, 30, 0, Edt), moved!.Value.Start.Instant);
        Assert.Equal(TimeSpan.FromHours(1), moved.Value.End.Instant - moved.Value.Start.Instant);
    }

    [Fact]
    public void A_drop_on_a_repeated_wall_time_takes_the_earlier_one()
    {
        CalendarOccurrence meeting = Timed(new DateTimeOffset(2026, 10, 31, 9, 0, 0, Edt), TimeSpan.FromHours(1));
        DateOnly sunday = new(2026, 11, 1);

        CalendarMoveTimes? moved = CalendarMoves.ForDrag(meeting, CalendarDragKind.Move, Grid(sunday.AddDays(-1), 9 * 60), Grid(sunday, (1 * 60) + 30), fine: false, _newYork);

        Assert.Equal(new DateTimeOffset(2026, 11, 1, 1, 30, 0, Edt), moved!.Value.Start.Instant);
    }

    [Fact]
    public void A_fifteen_minute_nudge_inside_the_repeated_hour_moves_by_fifteen_minutes_of_real_time()
    {
        // 第二次的 01:30（標準時間）延後 15 分鐘是第二次的 01:45，不是較早那一次的 01:45（那會往前移 45 分鐘）
        CalendarOccurrence second = Timed(new DateTimeOffset(2026, 11, 1, 1, 30, 0, Est), TimeSpan.FromMinutes(30));

        CalendarMoveTimes? later = CalendarMoves.ForKey(second, CalendarKeyMove.Later, _newYork);
        CalendarMoveTimes? longer = CalendarMoves.ForKey(second, CalendarKeyMove.EndLater, _newYork);

        Assert.Equal(new DateTimeOffset(2026, 11, 1, 1, 45, 0, Est), later!.Value.Start.Instant);
        Assert.Equal(new DateTimeOffset(2026, 11, 1, 2, 15, 0, Est), later.Value.End.Instant);
        Assert.Equal(new DateTimeOffset(2026, 11, 1, 2, 15, 0, Est), longer!.Value.End.Instant);
    }

    [Fact]
    public void An_event_in_another_zone_keeps_its_zone_and_is_written_with_that_zones_offset()
    {
        // 本機是紐約、事件在倫敦：拖到紐約的 11:00（倫敦 16:00），寫回時時區不變、位移是倫敦的
        var seen = new CalendarEventFields
        {
            Summary = "Call",
            Start = CalendarTime.At(new DateTimeOffset(2026, 12, 22, 15, 0, 0, TimeSpan.Zero)),
            End = CalendarTime.At(new DateTimeOffset(2026, 12, 22, 16, 0, 0, TimeSpan.Zero)),
            TimeZone = "Europe/London",
        };
        CalendarOccurrence call = Timed(new DateTimeOffset(2026, 12, 22, 15, 0, 0, TimeSpan.Zero), TimeSpan.FromHours(1));

        CalendarMoveTimes? moved = CalendarMoves.ForDrag(call, CalendarDragKind.Move, Grid(Tuesday, 10 * 60), Grid(Tuesday, 11 * 60), fine: false, _newYork);
        CalendarEventFields changed = CalendarMoves.Apply(seen, moved!.Value, _newYork);

        Assert.Equal(new DateTimeOffset(2026, 12, 22, 16, 0, 0, TimeSpan.Zero), changed.Start.Instant);
        Assert.Equal(TimeSpan.Zero, changed.Start.Instant!.Value.Offset);
        Assert.Equal("Europe/London", changed.TimeZone);
        Assert.Equal(seen with { Start = changed.Start, End = changed.End }, changed);
    }

    [Fact]
    public void The_original_zones_offset_is_used_in_summer_too()
    {
        var seen = new CalendarEventFields
        {
            Start = CalendarTime.At(new DateTimeOffset(2026, 12, 22, 15, 0, 0, TimeSpan.Zero)),
            End = CalendarTime.At(new DateTimeOffset(2026, 12, 22, 16, 0, 0, TimeSpan.Zero)),
            TimeZone = "Europe/London",
        };
        var summer = new CalendarMoveTimes(
            CalendarTime.At(new DateTimeOffset(2027, 7, 1, 10, 0, 0, Edt)),
            CalendarTime.At(new DateTimeOffset(2027, 7, 1, 11, 0, 0, Edt)));

        CalendarEventFields changed = CalendarMoves.Apply(seen, summer, _newYork);

        Assert.Equal(TimeSpan.FromHours(1), changed.Start.Instant!.Value.Offset);
        Assert.Equal(new DateTime(2027, 7, 1, 15, 0, 0), changed.Start.Instant.Value.DateTime);
    }

    [Fact]
    public void A_zone_the_database_does_not_know_keeps_the_original_offset()
    {
        var seen = new CalendarEventFields
        {
            Start = CalendarTime.At(new DateTimeOffset(2026, 12, 22, 18, 0, 0, TimeSpan.FromHours(3))),
            End = CalendarTime.At(new DateTimeOffset(2026, 12, 22, 19, 0, 0, TimeSpan.FromHours(3))),
            TimeZone = "Customized Time Zone",
        };
        var times = new CalendarMoveTimes(
            CalendarTime.At(new DateTimeOffset(2026, 12, 22, 11, 0, 0, Est)),
            CalendarTime.At(new DateTimeOffset(2026, 12, 22, 12, 0, 0, Est)));

        CalendarEventFields changed = CalendarMoves.Apply(seen, times, _newYork);

        Assert.Equal(new DateTimeOffset(2026, 12, 22, 19, 0, 0, TimeSpan.FromHours(3)), changed.Start.Instant);
        Assert.Equal(TimeSpan.FromHours(3), changed.Start.Instant!.Value.Offset);
        Assert.Equal("Customized Time Zone", changed.TimeZone);
    }

    [Fact]
    public void A_floating_event_stays_floating_and_keeps_its_wall_length()
    {
        var start = new DateTime(2026, 12, 22, 9, 0, 0);
        var floating = new CalendarOccurrence
        {
            Resource = new CalendarResourceId(1),
            Calendar = new CalendarId(1),
            Uid = "floating",
            Start = CalendarTime.FloatingAt(start),
            End = CalendarTime.FloatingAt(start.AddMinutes(45)),
            StartsAt = new DateTimeOffset(start, Est),
            EndsAt = new DateTimeOffset(start.AddMinutes(45), Est),
        };

        CalendarMoveTimes? moved = CalendarMoves.ForDrag(floating, CalendarDragKind.Move, Grid(Tuesday, 9 * 60), Grid(Tuesday, 14 * 60), fine: false, _newYork);

        Assert.Equal(CalendarTime.FloatingAt(new DateTime(2026, 12, 22, 14, 0, 0)), moved!.Value.Start);
        Assert.Equal(CalendarTime.FloatingAt(new DateTime(2026, 12, 22, 14, 45, 0)), moved.Value.End);
    }

    [Fact]
    public void The_date_change_is_judged_in_the_events_own_zone()
    {
        // 台北的事件 2026-12-23 09:00（紐約 12-22 20:00）：在紐約往後移兩小時仍是台北的 23 日；移到紐約的 12-23 11:00 是台北的 24 日
        var seen = new CalendarEventFields
        {
            Start = CalendarTime.At(new DateTimeOffset(2026, 12, 23, 9, 0, 0, TimeSpan.FromHours(8))),
            End = CalendarTime.At(new DateTimeOffset(2026, 12, 23, 10, 0, 0, TimeSpan.FromHours(8))),
            TimeZone = "Asia/Taipei",
        };
        CalendarEventFields later = CalendarMoves.Apply(seen, Times(At(2026, 12, 22, 22, 0, Est), TimeSpan.FromHours(1)), _newYork);
        CalendarEventFields nextDay = CalendarMoves.Apply(seen, Times(At(2026, 12, 23, 11, 0, Est), TimeSpan.FromHours(1)), _newYork);

        Assert.False(CalendarMoves.DateChanged(seen, later, _newYork));
        Assert.True(CalendarMoves.DateChanged(seen, nextDay, _newYork));
    }

    [Fact]
    public void Keyboard_moves_change_fifteen_minutes_or_a_day_and_refuse_what_cannot_be_done()
    {
        CalendarOccurrence meeting = Timed(new DateTimeOffset(2026, 12, 22, 10, 0, 0, TimeSpan.FromHours(8)), TimeSpan.FromMinutes(15));
        CalendarOccurrence holiday = AllDay(Tuesday, 1);

        Assert.Equal(At(2026, 12, 22, 9, 45, TimeSpan.FromHours(8)), CalendarMoves.ForKey(meeting, CalendarKeyMove.Earlier, _taipei)!.Value.Start.Instant);
        Assert.Equal(At(2026, 12, 21, 10, 0, TimeSpan.FromHours(8)), CalendarMoves.ForKey(meeting, CalendarKeyMove.PreviousDay, _taipei)!.Value.Start.Instant);
        Assert.Equal(At(2026, 12, 22, 10, 30, TimeSpan.FromHours(8)), CalendarMoves.ForKey(meeting, CalendarKeyMove.EndLater, _taipei)!.Value.End.Instant);
        Assert.Null(CalendarMoves.ForKey(meeting, CalendarKeyMove.EndEarlier, _taipei));
        Assert.Null(CalendarMoves.ForKey(holiday, CalendarKeyMove.Later, _taipei));
        Assert.Null(CalendarMoves.ForKey(holiday, CalendarKeyMove.EndEarlier, _taipei));
        Assert.Equal(CalendarTime.OnDate(Tuesday.AddDays(2)), CalendarMoves.ForKey(holiday, CalendarKeyMove.EndLater, _taipei)!.Value.End);
        Assert.Equal(CalendarTime.OnDate(Tuesday.AddDays(1)), CalendarMoves.ForKey(holiday, CalendarKeyMove.NextDay, _taipei)!.Value.Start);
    }

    [Fact]
    public void A_selection_in_the_grid_covers_the_slots_between_the_two_points_and_the_all_day_row_gives_whole_days()
    {
        CalendarMoveTimes grid = CalendarMoves.ForSelection(Grid(Tuesday, (10 * 60) + 20), Grid(Tuesday, (9 * 60) + 10), _taipei);
        CalendarMoveTimes tap = CalendarMoves.ForSelection(Grid(Tuesday, 9 * 60), Grid(Tuesday, 9 * 60), _taipei);
        CalendarMoveTimes days = CalendarMoves.ForSelection(AllDayRow(Tuesday.AddDays(2)), AllDayRow(Tuesday), _taipei);

        Assert.Equal((At(2026, 12, 22, 9, 0, TimeSpan.FromHours(8)), At(2026, 12, 22, 10, 30, TimeSpan.FromHours(8))), (grid.Start.Instant, grid.End.Instant));
        Assert.Equal(At(2026, 12, 22, 9, 15, TimeSpan.FromHours(8)), tap.End.Instant);
        Assert.Equal((CalendarTime.OnDate(Tuesday), CalendarTime.OnDate(Tuesday.AddDays(3))), (days.Start, days.End));
    }

    [Fact]
    public void The_hint_shows_the_new_local_time()
    {
        using UiCultureScope culture = new("en-US");
        CultureInfo format = CultureInfo.GetCultureInfo("en-US");

        string timed = CalendarMoves.Describe(Times(At(2026, 12, 22, 10, 0, TimeSpan.FromHours(8)), TimeSpan.FromMinutes(90)), _taipei, format);
        string allDay = CalendarMoves.Describe(new CalendarMoveTimes(CalendarTime.OnDate(Tuesday), CalendarTime.OnDate(Tuesday.AddDays(2))), _taipei, format);

        Assert.Equal("December 22, 10:00 AM – 11:30 AM", timed);
        Assert.Equal("December 22 – December 23 (all day)", allDay);
    }

    private static DateTimeOffset At(int year, int month, int day, int hour, int minute, TimeSpan offset) => new(year, month, day, hour, minute, 0, offset);

    private static CalendarMoveTimes Times(DateTimeOffset start, TimeSpan length) => new(CalendarTime.At(start), CalendarTime.At(start + length));

    private static CalendarDropPoint Grid(DateOnly date, double minute) => new(CalendarDropArea.TimeGrid, date, minute);

    private static CalendarDropPoint AllDayRow(DateOnly date) => new(CalendarDropArea.AllDayRow, date);

    private static CalendarDropPoint Month(DateOnly date) => new(CalendarDropArea.MonthCell, date);

    private static CalendarOccurrence Timed(DateTimeOffset start, TimeSpan length) => new()
    {
        Resource = new CalendarResourceId(1),
        Calendar = new CalendarId(1),
        Uid = "meeting",
        Start = CalendarTime.At(start),
        End = CalendarTime.At(start + length),
        StartsAt = start,
        EndsAt = start + length,
    };

    private static CalendarOccurrence AllDay(DateOnly day, int days) => new()
    {
        Resource = new CalendarResourceId(2),
        Calendar = new CalendarId(1),
        Uid = "holiday",
        Start = CalendarTime.OnDate(day),
        End = CalendarTime.OnDate(day.AddDays(days)),
        StartsAt = new DateTimeOffset(day.ToDateTime(TimeOnly.MinValue), Est),
        EndsAt = new DateTimeOffset(day.AddDays(days).ToDateTime(TimeOnly.MinValue), Est),
    };

    private static CalendarEventFields AllDayFields(DateOnly day, int days) => new()
    {
        Summary = "Holiday",
        Start = CalendarTime.OnDate(day),
        End = CalendarTime.OnDate(day.AddDays(days)),
        Transparency = CalendarTransparency.Free,
    };

    private static CalendarEventFields TimedFields(CalendarOccurrence occurrence, string zone) => new()
    {
        Summary = "Meeting",
        Start = occurrence.Start,
        End = occurrence.End,
        TimeZone = zone,
    };
}
