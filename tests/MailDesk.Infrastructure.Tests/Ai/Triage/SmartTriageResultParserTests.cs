using MailDesk.Core.Ai.Reading;
using MailDesk.Core.Ai.Triage;
using MailDesk.Core.Mailbox;
using MailDesk.Infrastructure.Ai.Triage;

namespace MailDesk.Infrastructure.Tests.Ai.Triage;

/// <summary>智慧整理的確定性後處理：重點的長度、卡片的值必須在原文中、金額的格式、日期確定到日、不屬於種類的欄位丟棄。</summary>
public sealed class SmartTriageResultParserTests
{
    private static readonly AiReadingSource Source = new(
        "m1",
        new MessageId(5),
        new EmailAddress("Shop", "shop@example.com"),
        new DateTimeOffset(2026, 12, 15, 10, 0, 0, TimeSpan.FromHours(8)),
        "From: Shop <shop@example.com>\nSubject: Your table\n\nYour table at Example Bistro is booked for next Friday at 7:30 pm. Deposit US$25/hr. Total 1,280.00.");

    [Fact]
    public void A_long_gist_is_cut_to_sixty_characters_on_one_line()
    {
        string gist = SmartTriageResultParser.Gist("Line one\n" + new string('x', 80));

        Assert.Equal(SmartTriageLimits.MaxGistLength, gist.Length);
        Assert.StartsWith("Line one x", gist, StringComparison.Ordinal);
        Assert.EndsWith("…", gist, StringComparison.Ordinal);
    }

    [Fact]
    public void A_gist_does_not_split_a_character_made_of_two_code_units()
    {
        string gist = SmartTriageResultParser.Gist(new string('a', 58) + "\U0001F4E6\U0001F4E6");

        Assert.True(gist.Length <= SmartTriageLimits.MaxGistLength);
        Assert.False(char.IsHighSurrogate(gist[^2]) && gist[^1] == '…');
    }

    [Fact]
    public void Reservation_values_are_kept_only_when_they_appear_in_the_message_and_the_date_resolves_to_a_day()
    {
        SmartTriageOutput? output = SmartTriageResultParser.Parse(
            """{"gist":"Table booked","needsAction":"no","card":{"kind":"reservation","carrier":"Example Express","trackingNumber":null,"expectedDelivery":null,"merchant":"Example Bistro","amount":"1,280.00","date":"next Friday","reservationType":"table","time":"7:30 pm","location":"Example Bistro"}}""",
            Source);

        Assert.NotNull(output);
        Assert.Equal(
            new SmartTriageCard(SmartTriageCardKind.Reservation) { ReservationType = "table", Date = new DateOnly(2026, 12, 25), Time = "7:30 pm", Location = "Example Bistro" },
            output.Card);
    }

    [Theory]
    [InlineData("US$25/hr", null)]
    [InlineData("1,280.00", "1,280.00")]
    [InlineData("4417", null)]
    [InlineData("NT$999", null)]
    public void A_receipt_amount_must_look_like_an_amount_and_appear_in_the_message(string amount, string? expected)
    {
        SmartTriageOutput? output = SmartTriageResultParser.Parse(
            $$$"""{"gist":"Receipt","needsAction":"no","card":{"kind":"receipt","carrier":null,"trackingNumber":null,"expectedDelivery":null,"merchant":"Example Bistro","amount":"{{{amount}}}","date":"sometime","reservationType":null,"time":null,"location":null}}""",
            Source);

        Assert.NotNull(output?.Card);
        Assert.Equal(expected, output.Card.Amount);
        Assert.Null(output.Card.Date);
    }

    [Fact]
    public void A_card_whose_values_are_all_filtered_out_is_dropped()
    {
        SmartTriageOutput? output = SmartTriageResultParser.Parse(
            """{"gist":"Parcel","needsAction":"no","card":{"kind":"parcel","carrier":"Ghost","trackingNumber":"ZZ000","expectedDelivery":"tomorrow","merchant":null,"amount":null,"date":null,"reservationType":null,"time":null,"location":null}}""",
            Source);

        Assert.NotNull(output);
        Assert.Null(output.Card);
        Assert.Equal(AiNeedsAction.No, output.NeedsAction);
    }

    [Fact]
    public void Output_that_does_not_match_the_schema_is_not_a_result() =>
        Assert.Null(SmartTriageResultParser.Parse("""{"gist":"","needsAction":"maybe","card":null}""", Source));
}
