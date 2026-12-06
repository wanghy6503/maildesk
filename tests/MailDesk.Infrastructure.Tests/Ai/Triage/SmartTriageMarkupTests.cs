using MailDesk.Core.Ai.Triage;
using MailDesk.Core.Reading;
using MailDesk.Infrastructure.Ai.Triage;

namespace MailDesk.Infrastructure.Tests.Ai.Triage;

/// <summary>結構化標記：JSON-LD（含 <c>@graph</c> 與陣列）與 microdata 的包裹、收據與訂位，以及同義詞與時區。</summary>
public sealed class SmartTriageMarkupTests
{
    private static readonly TimeZoneInfo Taipei = TimeZoneInfo.CreateCustomTimeZone("Test/Plus8", TimeSpan.FromHours(8), "UTC+8", "UTC+8");

    [Fact]
    public void A_parcel_in_json_ld_uses_the_provider_as_the_carrier_when_there_is_no_carrier()
    {
        SmartTriageCard? card = Extract(Script("""
            {"@context":"http://schema.org","@type":"ParcelDelivery","provider":{"@type":"Organization","name":"Example Post"},
             "trackingNumber":"RR123456789TW","expectedArrivalUntil":"2026-12-20T18:00:00+08:00"}
            """));

        Assert.Equal(new SmartTriageCard(SmartTriageCardKind.Parcel) { Carrier = "Example Post", TrackingNumber = "RR123456789TW", ExpectedDelivery = new DateOnly(2026, 12, 20) }, card);
    }

    [Fact]
    public void An_order_in_a_json_ld_graph_becomes_a_receipt_with_the_currency_and_the_order_date()
    {
        SmartTriageCard? card = Extract(Script("""
            {"@context":"https://schema.org","@graph":[
              {"@type":"WebPage","name":"Order"},
              {"@type":"Order","seller":{"@type":"Organization","name":"Example Mart"},"price":"1280","priceCurrency":"TWD","orderDate":"2026-12-14T09:30:00+08:00"}]}
            """));

        Assert.Equal(new SmartTriageCard(SmartTriageCardKind.Receipt) { Merchant = "Example Mart", Amount = "TWD 1280", Date = new DateOnly(2026, 12, 14) }, card);
    }

    [Fact]
    public void A_restaurant_reservation_converts_its_time_to_the_user_time_zone()
    {
        SmartTriageCard? card = Extract(Script("""
            [{"@context":"https://schema.org","@type":"FoodEstablishmentReservation","startTime":"2026-12-10T11:30:00Z",
              "reservationFor":{"@type":"FoodEstablishment","name":"Example Bistro","address":{"@type":"PostalAddress","streetAddress":"1 Example Road","addressLocality":"Taipei"}}}]
            """));

        Assert.Equal(
            new SmartTriageCard(SmartTriageCardKind.Reservation)
            {
                ReservationType = "FoodEstablishmentReservation",
                Date = new DateOnly(2026, 12, 10),
                Time = "19:30",
                Location = "Example Bistro, 1 Example Road, Taipei",
            },
            card);
    }

    [Fact]
    public void A_parcel_in_microdata_reads_nested_items_and_meta_content()
    {
        SmartTriageCard? card = Extract("""
            <div itemscope itemtype="http://schema.org/ParcelDelivery">
              <div itemprop="carrier" itemscope itemtype="http://schema.org/Organization"><span itemprop="name">Example Express</span></div>
              <span itemprop="trackingNumber">EX987654321</span>
              <meta itemprop="expectedArrivalUntil" content="2026-12-18">
            </div>
            """);

        Assert.Equal(new SmartTriageCard(SmartTriageCardKind.Parcel) { Carrier = "Example Express", TrackingNumber = "EX987654321", ExpectedDelivery = new DateOnly(2026, 12, 18) }, card);
    }

    [Theory]
    [InlineData("<p>No markup here.</p>")]
    [InlineData("""<script type="application/ld+json">{ not json </script>""")]
    [InlineData("""<script type="application/ld+json">{"@type":"Organization","name":"Example"}</script>""")]
    [InlineData("""<script type="application/ld+json">{"@type":"ParcelDelivery"}</script>""")]
    public void Html_without_a_recognised_item_with_values_has_no_card(string html) => Assert.Null(Extract(html));

    [Fact]
    public void Plain_text_bodies_are_not_read() =>
        Assert.Null(SmartTriageMarkup.Extract([new BodyText("1", BodyTextFormat.PlainText, Script("""{"@type":"ParcelDelivery","trackingNumber":"X1"}"""))], Taipei));

    private static SmartTriageCard? Extract(string html) =>
        SmartTriageMarkup.Extract([new BodyText("1", BodyTextFormat.Html, "<html><body>" + html + "</body></html>")], Taipei);

    private static string Script(string json) => """<script type="application/ld+json">""" + json + "</script>";
}
