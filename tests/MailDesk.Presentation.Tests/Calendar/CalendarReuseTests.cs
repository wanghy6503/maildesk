using System.ComponentModel;
using System.Globalization;
using MailDesk.Core.Calendar;
using MailDesk.Presentation.Calendar;

namespace MailDesk.Presentation.Tests.Calendar;

/// <summary>
/// 重新查詢與切換之後，同一次發生沿用同一個檢視模型，只通知真正改變的屬性；選取跟著它；畫面上的元素因此可以沿用。
/// </summary>
public sealed class CalendarReuseTests : IDisposable
{
    private readonly CalendarHarness _harness = new();

    private CalendarViewModel Calendar => _harness.Calendar;

    public void Dispose() => _harness.Dispose();

    [Fact]
    public async Task Querying_the_same_data_again_keeps_every_event_object_and_raises_no_property_change()
    {
        AddWeek();
        await _harness.OpenAsync();
        List<CalendarEventItemViewModel> before = [.. Calendar.Items];
        List<string> changes = Watch(before);

        _harness.Occurrences.RaiseChanged();
        await _harness.SettleAsync();

        Assert.Equal(before.Count, Calendar.Items.Count);
        Assert.All(Calendar.Items.Zip(before), pair => Assert.Same(pair.Second, pair.First));
        Assert.Same(before.Single(item => item.Title == "設計審查"), Calendar.Segments.Single(segment => segment.Item?.Title == "設計審查").Item);
        Assert.Empty(changes);
    }

    [Fact]
    public async Task A_changed_title_updates_the_same_object_and_notifies_only_the_properties_that_changed()
    {
        CalendarOccurrence review = CalendarData.Timed(CalendarData.Work, "設計審查", new DateTime(2026, 12, 22, 10, 0, 0), new DateTime(2026, 12, 22, 11, 0, 0));
        _harness.Occurrences.Data.Add(review);
        await _harness.OpenAsync();
        CalendarEventItemViewModel item = _harness.Item("設計審查");
        List<string> changes = Watch([item]);

        _harness.Occurrences.Data[0] = review with { Summary = "設計審查（改期）" };
        _harness.Occurrences.RaiseChanged();
        await _harness.SettleAsync();

        Assert.Same(item, Assert.Single(Calendar.Items));
        Assert.Equal("設計審查（改期）", item.Title);
        Assert.Equal(["Occurrence", "Title", "AutomationName", "LineText"], changes);
    }

    [Fact]
    public async Task Switching_from_week_to_day_to_month_and_back_keeps_the_same_event_objects()
    {
        AddWeek();
        await _harness.OpenAsync();
        Dictionary<string, CalendarEventItemViewModel> week = Calendar.Items.ToDictionary(item => item.Title);

        // 日檢視只有今天的事件；之前的事件在之後的畫面中仍然沿用
        foreach (CalendarViewMode mode in new[] { CalendarViewMode.Day, CalendarViewMode.Month, CalendarViewMode.Agenda, CalendarViewMode.Week })
        {
            Calendar.Mode = mode;
            await _harness.SettleAsync();
        }

        Assert.Equal(week.Count, Calendar.Items.Count);
        Assert.All(Calendar.Items, item => Assert.Same(week[item.Title], item));
    }

    [Fact]
    public async Task The_selection_stays_on_the_same_object_after_a_query_and_is_cleared_when_the_event_leaves_the_view()
    {
        AddWeek();
        await _harness.OpenAsync();
        CalendarEventItemViewModel selected = _harness.Item("設計審查");
        Calendar.Select(selected);

        _harness.Occurrences.RaiseChanged();
        await _harness.SettleAsync();

        Assert.Same(selected, Calendar.SelectedItem);
        Assert.True(selected.IsSelected);

        // 下一週沒有這個事件：選取清除，回到這一週時它不再顯示為選取
        Calendar.GoNext();
        await _harness.SettleAsync();
        Calendar.GoPrevious();
        await _harness.SettleAsync();

        Assert.Null(Calendar.SelectedItem);
        Assert.Same(selected, _harness.Item("設計審查"));
        Assert.False(selected.IsSelected);
    }

    [Fact]
    public async Task Month_lines_of_timed_events_start_with_the_start_time_and_all_day_lines_show_only_the_title()
    {
        AddWeek();
        await _harness.OpenAsync();

        Calendar.Mode = CalendarViewMode.Month;
        await _harness.SettleAsync();

        string start = new DateTime(2026, 12, 22, 9, 0, 0).ToString("t", CultureInfo.CurrentCulture);
        Assert.Contains("9:00", start, StringComparison.Ordinal);
        Assert.Equal(start + " 設計審查", _harness.Item("設計審查").LineText);
        Assert.Equal(start, _harness.Item("設計審查").StartText);
        Assert.Equal("年終假期", _harness.Item("年終假期").LineText);
        Assert.Null(_harness.Item("年終假期").StartText);
        Assert.Equal("夜車", _harness.Item("夜車").LineText);
    }

    private void AddWeek() => _harness.Occurrences.Data.AddRange(
    [
        CalendarData.Timed(CalendarData.Work, "設計審查", new DateTime(2026, 12, 22, 9, 0, 0), new DateTime(2026, 12, 22, 10, 30, 0)),
        CalendarData.Timed(CalendarData.Team, "預算規劃", new DateTime(2026, 12, 22, 10, 0, 0), new DateTime(2026, 12, 22, 11, 0, 0)),
        CalendarData.Timed(CalendarData.Work, "客戶電話", new DateTime(2026, 12, 24, 14, 0, 0), new DateTime(2026, 12, 24, 15, 0, 0)),
        CalendarData.AllDay(CalendarData.Family, "年終假期", new DateOnly(2026, 12, 24), 2),
        CalendarData.Timed(CalendarData.Family, "夜車", new DateTime(2026, 12, 25, 22, 0, 0), new DateTime(2026, 12, 26, 3, 0, 0)),
    ]);

    /// <summary>記錄這些事件引發的屬性改變（名稱依發生的順序，不重複）。</summary>
    private static List<string> Watch(IEnumerable<CalendarEventItemViewModel> items)
    {
        List<string> changes = [];
        foreach (CalendarEventItemViewModel item in items)
        {
            ((INotifyPropertyChanged)item).PropertyChanged += (_, e) =>
            {
                if (!changes.Contains(e.PropertyName!))
                {
                    changes.Add(e.PropertyName!);
                }
            };
        }

        return changes;
    }
}
