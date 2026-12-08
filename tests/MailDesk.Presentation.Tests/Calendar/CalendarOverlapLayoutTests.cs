using MailDesk.Presentation.Calendar;

namespace MailDesk.Presentation.Tests.Calendar;

public sealed class CalendarOverlapLayoutTests
{
    /// <summary>每個案例：事件的開始與結束（當天的小時），以及期望的「欄/欄數」。</summary>
    public static TheoryData<string, string, string> Cases => new()
    {
        { "one event fills the day", "9-10", "0/1" },
        { "two overlapping events share the width", "9-11 10-12", "0/2 1/2" },
        { "three staggered events reuse the first column", "9-11 10-12 11-13", "0/2 1/2 0/2" },
        { "three events that all overlap get three columns", "9-12 9:30-11 10-13", "0/3 1/3 2/3" },
        { "back to back events do not overlap", "9-10 10-11 11-12", "0/1 0/1 0/1" },
        { "a separate group keeps its own width", "9-11 10-11 13-14", "0/2 1/2 0/1" },
        { "a long event holds its column for the whole group", "8-17 9-10 10-11 11-12", "0/2 1/2 1/2 1/2" },
        { "input order does not matter", "10-12 9-11", "1/2 0/2" },
        { "a contained event goes beside its container", "9-13 10-11 11-12 10:30-11:30", "0/3 1/3 1/3 2/3" },
    };

    [Theory]
    [MemberData(nameof(Cases))]
    public void Overlapping_events_are_laid_out_in_columns(string description, string events, string expected)
    {
        Assert.NotEmpty(description);
        (double, double)[] items = [.. events.Split(' ').Select(Parse)];

        IReadOnlyList<OverlapSlot> slots = CalendarOverlapLayout.Arrange(items);

        Assert.Equal(expected, string.Join(' ', slots.Select(slot => $"{slot.Column}/{slot.Columns}")));
    }

    [Fact]
    public void No_events_have_no_slots()
    {
        Assert.Empty(CalendarOverlapLayout.Arrange([]));
    }

    private static (double Start, double End) Parse(string range)
    {
        string[] parts = range.Split('-');
        return (Minutes(parts[0]), Minutes(parts[1]));

        static double Minutes(string time)
        {
            string[] clock = time.Split(':');
            return (double.Parse(clock[0], System.Globalization.CultureInfo.InvariantCulture) * 60)
                + (clock.Length > 1 ? double.Parse(clock[1], System.Globalization.CultureInfo.InvariantCulture) : 0);
        }
    }
}
