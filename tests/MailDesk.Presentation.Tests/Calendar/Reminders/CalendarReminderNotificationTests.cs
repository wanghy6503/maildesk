using System.Xml.Linq;
using MailDesk.Core.Calendar;
using MailDesk.Presentation.Calendar.Reminders;
using MailDesk.Presentation.Notifications;
using static MailDesk.Presentation.Tests.Calendar.Reminders.ReminderData;

namespace MailDesk.Presentation.Tests.Calendar.Reminders;

/// <summary>
/// 行事曆提醒的通知的文字：標題、時間與地點；隱私選項只顯示「行事曆提醒」；全天；沒有地點；不是今天的加上日期；錯過的提醒合併；
/// 以及通知的 XML（跳脫、與新郵件相同的一般通知、稍後提醒的按鈕、合併的沒有按鈕、無聲）。
/// </summary>
public sealed class CalendarReminderNotificationTests
{
    private int _tags;

    [Fact]
    public void A_reminder_shows_its_title_its_time_and_its_location_with_a_snooze_button()
    {
        using var culture = new InvariantCultureScope();

        CalendarReminderNotification notification = Assert.Single(Decide([Timed()]));

        Assert.Equal("Review", notification.Title);
        Assert.Equal(["10:00 – 11:00", "Room 1"], notification.Body);
        Assert.Equal([CalendarReminderActions.Snooze], notification.Actions.Select(action => action.Id));
        Assert.Equal(CalendarReminderStrings.Get("Action.Snooze"), notification.Actions[0].Label);
        Assert.True(notification.Sound);
        Assert.False(notification.IsMerged);
    }

    [Theory]
    [InlineData(NotificationPrivacy.SenderOnly)]
    [InlineData(NotificationPrivacy.AccountOnly)]
    public void With_a_private_privacy_choice_the_notification_only_says_calendar_reminder(NotificationPrivacy privacy)
    {
        CalendarReminderNotification notification = Assert.Single(Decide([Timed()], NotificationPreferences.Default with { Privacy = privacy }));

        Assert.Equal(CalendarReminderStrings.Get("Private"), notification.Title);
        Assert.Empty(notification.Body);
        Assert.Equal([CalendarReminderActions.Snooze], notification.Actions.Select(action => action.Id));
    }

    [Fact]
    public void An_all_day_reminder_says_all_day_and_one_on_another_day_names_the_day()
    {
        using var culture = new InvariantCultureScope();

        IReadOnlyList<CalendarReminderNotification> notifications = Decide([AllDay(new DateOnly(2026, 12, 10)), AllDay(new DateOnly(2026, 12, 11))]);

        Assert.Equal([CalendarReminderStrings.Get("Time.AllDay")], notifications[0].Body);
        Assert.Equal([CalendarReminderStrings.Format("Time.AllDayOn", "December 11")], notifications[1].Body);
    }

    [Fact]
    public void Without_a_location_or_a_title_there_is_no_location_line_and_the_title_says_so()
    {
        using var culture = new InvariantCultureScope();

        CalendarReminderNotification notification = Assert.Single(Decide([Timed(summary: "  ", location: " ")]));

        Assert.Equal(CalendarReminderStrings.Get("Untitled"), notification.Title);
        Assert.Equal(["10:00 – 11:00"], notification.Body);
    }

    [Fact]
    public void A_reminder_for_another_day_names_the_day_and_an_end_on_another_day_names_that_day_too()
    {
        using var culture = new InvariantCultureScope();

        IReadOnlyList<CalendarReminderNotification> notifications = Decide(
        [
            Timed(start: "2026-12-11T10:00:00Z", end: "2026-12-11T11:00:00Z"),
            Timed(start: "2026-12-10T22:00:00Z", end: "2026-12-11T01:00:00Z"),
        ]);

        Assert.Equal("December 11 10:00 – 11:00", notifications[0].Body[0]);
        Assert.Equal("22:00 – December 11 01:00", notifications[1].Body[0]);
    }

    [Fact]
    public void Two_or_more_missed_reminders_become_one_notification_listing_the_first_three()
    {
        using var culture = new InvariantCultureScope();
        CalendarReminder[] missed =
        [
            Timed("One", uid: "1"),
            Timed("Two", uid: "2"),
            Timed("Three", uid: "3"),
            Timed("Four", uid: "4"),
        ];

        CalendarReminderNotification notification = Assert.Single(Decide([], missed: missed));

        Assert.True(notification.IsMerged);
        Assert.Equal(missed, notification.Reminders);
        Assert.Equal(CalendarReminderStrings.Format("Missed.Title", 4), notification.Title);
        Assert.Equal(
            new[] { "One", "Two", "Three" }.Select(title => CalendarReminderStrings.Format("Missed.Line", title, "10:00 – 11:00")),
            notification.Body);
        Assert.Empty(notification.Actions);
        Assert.Null(XElement.Parse(CalendarReminderToastXml.Build(notification)).Element("actions"));
    }

    [Fact]
    public void Merged_missed_reminders_keep_only_the_count_when_the_privacy_choice_is_private()
    {
        CalendarReminderNotification notification = Assert.Single(Decide(
            [],
            NotificationPreferences.Default with { Privacy = NotificationPrivacy.AccountOnly },
            missed: [Timed("One", uid: "1"), Timed("Two", uid: "2")]));

        Assert.Equal(CalendarReminderStrings.Get("Private"), notification.Title);
        Assert.Equal([CalendarReminderStrings.Format("Missed.Title", 2)], notification.Body);
    }

    [Fact]
    public void A_single_missed_reminder_is_shown_like_an_on_time_one_after_the_on_time_ones()
    {
        IReadOnlyList<CalendarReminderNotification> notifications = Decide([Timed("Now", uid: "now")], missed: [Timed("Missed", uid: "missed")]);

        Assert.Equal(["Now", "Missed"], notifications.Select(notification => notification.Title));
        Assert.All(notifications, notification => Assert.False(notification.IsMerged));
        Assert.Equal(2, notifications.Select(notification => notification.Tag).Distinct().Count());
    }

    [Fact]
    public void Every_piece_of_text_is_escaped_and_the_notification_is_an_ordinary_one_with_a_snooze_button()
    {
        CalendarReminderNotification notification = Assert.Single(Decide([Timed(summary: "<script>&", location: "\"Hall\"")]));

        XElement toast = XElement.Parse(CalendarReminderToastXml.Build(notification));

        Assert.Equal("<script>&", toast.Element("visual")!.Element("binding")!.Elements("text").First().Value);
        Assert.Equal("\"Hall\"", toast.Element("visual")!.Element("binding")!.Elements("text").Last().Value);
        Assert.Null(toast.Attribute("scenario"));
        Assert.Equal(CalendarReminderActions.Open, (string?)toast.Attribute("launch"));
        Assert.Equal(
            [(CalendarReminderActions.Snooze, "foreground")],
            toast.Element("actions")!.Elements("action").Select(action => ((string)action.Attribute("arguments")!, (string)action.Attribute("activationType")!)));
        Assert.Empty(toast.Descendants("image"));
        Assert.Empty(toast.Elements("audio"));
    }

    [Fact]
    public void Snooze_offers_five_ten_and_fifteen_minutes_and_the_start_while_the_event_has_not_started()
    {
        CalendarReminderNotification upcoming = Assert.Single(Decide([Timed()]));
        CalendarReminderNotification started = Assert.Single(Decide([Timed(start: "2026-12-10T09:30:00Z")]));

        Assert.Equal(["5", "10", "15", CalendarReminderActions.SnoozeUntilStart], upcoming.SnoozeChoices.Select(choice => choice.Id));
        Assert.Equal(
            [CalendarReminderStrings.Format("Snooze.Minutes", 5), CalendarReminderStrings.Format("Snooze.Minutes", 10), CalendarReminderStrings.Format("Snooze.Minutes", 15), CalendarReminderStrings.Get("Snooze.AtStart")],
            upcoming.SnoozeChoices.Select(choice => choice.Label));
        Assert.Equal(["5", "10", "15"], started.SnoozeChoices.Select(choice => choice.Id));

        XElement actions = XElement.Parse(CalendarReminderToastXml.Build(upcoming)).Element("actions")!;
        Assert.Equal(["input", "action"], actions.Elements().Select(element => element.Name.LocalName));
        XElement input = actions.Element("input")!;
        Assert.Equal(CalendarReminderActions.SnoozeInput, (string?)input.Attribute("id"));
        Assert.Equal("selection", (string?)input.Attribute("type"));
        Assert.Equal("5", (string?)input.Attribute("defaultInput"));
        Assert.Equal(["5", "10", "15", CalendarReminderActions.SnoozeUntilStart], input.Elements("selection").Select(selection => (string)selection.Attribute("id")!));
    }

    [Fact]
    public void A_merged_notification_has_no_snooze_choices()
    {
        IReadOnlyList<CalendarReminderNotification> notifications = Decide([], missed: [Timed("One", uid: "1"), Timed("Two", uid: "2")]);

        CalendarReminderNotification merged = Assert.Single(notifications);
        Assert.Empty(merged.SnoozeChoices);
        Assert.Null(XElement.Parse(CalendarReminderToastXml.Build(merged)).Element("actions"));
    }

    [Fact]
    public void A_silent_notification_says_so_in_its_xml()
    {
        CalendarReminderNotification notification = Assert.Single(Decide([Timed()], NotificationPreferences.Default with { Sound = false }));

        XElement toast = XElement.Parse(CalendarReminderToastXml.Build(notification));

        Assert.Equal("true", (string?)toast.Element("audio")!.Attribute("silent"));
    }

    private IReadOnlyList<CalendarReminderNotification> Decide(
        IReadOnlyList<CalendarReminder> reminders,
        NotificationPreferences? preferences = null,
        IReadOnlyList<CalendarReminder>? missed = null) =>
        CalendarReminderNotificationPolicy.Decide(
            new CalendarRemindersDueEventArgs(reminders, missed ?? []),
            preferences ?? NotificationPreferences.Default,
            Now,
            TimeZoneInfo.Utc,
            () => "tag-" + (++_tags).ToString(System.Globalization.CultureInfo.InvariantCulture));
}
