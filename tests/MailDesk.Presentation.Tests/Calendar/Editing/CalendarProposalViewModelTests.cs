using MailDesk.Core.Calendar;
using MailDesk.Presentation.Calendar.Editing;
using MailDesk.Presentation.Tests.Mailbox;

namespace MailDesk.Presentation.Tests.Calendar.Editing;

/// <summary>
/// 提議新時間的對話框：預設是事件目前的時間（計時以本機時區、全天只有日期），送出時檢查時間並傳回提議，
/// 有問題時說明而不關閉；取消與關閉視窗傳回沒有提議。
/// </summary>
public sealed class CalendarProposalViewModelTests : IDisposable
{
    private static readonly TimeZoneInfo Taipei = TimeZoneInfo.CreateCustomTimeZone("Taipei", TimeSpan.FromHours(8), "Taipei", "Taipei");

    private readonly CultureScope _culture = CultureScope.Chinese();

    public void Dispose() => _culture.Dispose();

    [Fact]
    public async Task A_timed_event_starts_from_its_local_time_and_sends_the_changed_time_and_note()
    {
        var proposal = new CalendarProposalViewModel(
            new CalendarProposalRequest("週會", CalendarTime.At(new DateTimeOffset(2026, 12, 10, 1, 0, 0, TimeSpan.Zero)), CalendarTime.At(new DateTimeOffset(2026, 12, 10, 2, 0, 0, TimeSpan.Zero))),
            Taipei);
        int closed = 0;
        proposal.CloseRequested += (_, _) => closed++;

        Assert.Equal(("為「週會」提議新的時間", true, new DateTime(2026, 12, 10), "09:00", "10:00"), (proposal.Heading, proposal.IsTimed, proposal.StartDate, proposal.StartTime, proposal.EndTime));
        proposal.StartTime = "14:30";
        proposal.EndTime = "15:30";
        proposal.Comment = "  早上有課  ";
        proposal.SendCommand.Execute(null);

        CalendarProposal? sent = await proposal.Completion;
        Assert.Equal(
            new CalendarProposal(CalendarTime.At(new DateTimeOffset(2026, 12, 10, 14, 30, 0, TimeSpan.FromHours(8))), CalendarTime.At(new DateTimeOffset(2026, 12, 10, 15, 30, 0, TimeSpan.FromHours(8))), "早上有課"),
            sent);
        Assert.Equal(1, closed);
    }

    [Fact]
    public async Task An_all_day_event_proposes_whole_days_with_an_exclusive_end()
    {
        var proposal = new CalendarProposalViewModel(
            new CalendarProposalRequest("旅行", CalendarTime.OnDate(new DateOnly(2026, 12, 24)), CalendarTime.OnDate(new DateOnly(2026, 12, 26))),
            Taipei);

        Assert.Equal((true, new DateTime(2026, 12, 24), new DateTime(2026, 12, 25)), (proposal.IsAllDay, proposal.StartDate, proposal.EndDate));
        proposal.EndDate = new DateTime(2026, 12, 27);
        proposal.SendCommand.Execute(null);

        Assert.Equal(
            new CalendarProposal(CalendarTime.OnDate(new DateOnly(2026, 12, 24)), CalendarTime.OnDate(new DateOnly(2026, 12, 28)), string.Empty),
            await proposal.Completion);
    }

    [Theory]
    [InlineData("25:00", "10:00", "請以「時:分」輸入時間，例如 14:30。")]
    [InlineData("11:00", "10:00", null)]
    public void Invalid_times_are_explained_and_the_dialog_stays_open(string start, string end, string? expected)
    {
        var proposal = new CalendarProposalViewModel(
            new CalendarProposalRequest(string.Empty, CalendarTime.At(new DateTimeOffset(2026, 12, 10, 1, 0, 0, TimeSpan.Zero)), CalendarTime.At(new DateTimeOffset(2026, 12, 10, 2, 0, 0, TimeSpan.Zero))),
            Taipei);
        proposal.StartTime = start;
        proposal.EndTime = end;

        proposal.SendCommand.Execute(null);

        Assert.True(proposal.HasError);
        Assert.Equal(expected ?? CalendarEditingStrings.Get("Time.Error.EndBeforeStart"), proposal.Error);
        Assert.False(proposal.Completion.IsCompleted);
        Assert.Equal("為「（沒有標題）」提議新的時間", proposal.Heading);
    }

    [Fact]
    public async Task Cancelling_or_closing_the_window_proposes_nothing()
    {
        var request = new CalendarProposalRequest("週會", CalendarTime.At(new DateTimeOffset(2026, 12, 10, 1, 0, 0, TimeSpan.Zero)), CalendarTime.At(new DateTimeOffset(2026, 12, 10, 2, 0, 0, TimeSpan.Zero)));
        var cancelled = new CalendarProposalViewModel(request, Taipei);
        var closed = new CalendarProposalViewModel(request, Taipei);

        cancelled.CancelCommand.Execute(null);
        closed.Closed();

        Assert.Null(await cancelled.Completion);
        Assert.Null(await closed.Completion);
    }
}
