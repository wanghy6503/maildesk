using MailDesk.Core.Ai.Triage;
using MailDesk.Presentation.Ai.Triage;
using MailDesk.Presentation.Tests.Ai.Reading;
using MailDesk.Presentation.Tests.Mailbox;

namespace MailDesk.Presentation.Tests.Ai.Triage;

/// <summary>閱讀區的卡片：只讀本機已有的結果，跟著顯示的討論串與新的結果更新，標示來源。</summary>
public sealed class SmartTriageCardTests : IDisposable
{
    private readonly CultureScope _culture = CultureScope.Chinese();
    private readonly FakeTriageResults _results = new();
    private readonly FakeReadingSource _source = new();
    private readonly SmartTriageCardViewModel _card;

    public SmartTriageCardTests() => _card = new SmartTriageCardViewModel(_results, _source, new InlineSynchronizationContext());

    public void Dispose()
    {
        _card.Dispose();
        _culture.Dispose();
    }

    [Fact]
    public async Task The_card_of_the_shown_thread_lists_its_fields_and_where_they_came_from()
    {
        _results.Cards[ReadingData.First] = FakeTriageResults.Result(
            ReadingData.First.Value,
            "收據",
            card: new SmartTriageCard(SmartTriageCardKind.Receipt) { Merchant = "Example Mart", Amount = "NT$1,280", Date = new DateOnly(2026, 12, 14) });

        _source.Show(ReadingData.First);
        await _card.CurrentRefresh;

        Assert.True(_card.IsVisible);
        Assert.Equal("收據", _card.Title);
        Assert.Equal(
            [new SmartTriageField("商家", "Example Mart"), new SmartTriageField("金額", "NT$1,280"), new SmartTriageField("日期", "2026/12/14")],
            _card.Fields);
        Assert.Equal("AI 擷取，每個值都已確認出現在郵件中", _card.OriginText);
        Assert.Equal("智慧整理的卡片：收據：Example Mart · NT$1,280 · 2026/12/14", _card.AutomationName);
    }

    [Fact]
    public async Task A_thread_without_a_card_hides_it_and_a_new_result_shows_it()
    {
        _source.Show(ReadingData.First);
        await _card.CurrentRefresh;
        Assert.False(_card.IsVisible);

        _results.Cards[ReadingData.First] = FakeTriageResults.Result(
            ReadingData.First.Value,
            null,
            card: new SmartTriageCard(SmartTriageCardKind.Reservation) { ReservationType = "FoodEstablishmentReservation", Time = "19:30" },
            origin: SmartTriageOrigin.Markup);
        _results.Raise(ReadingData.Second);
        Assert.False(_card.IsVisible);
        _results.Raise(ReadingData.First);
        await _card.CurrentRefresh;

        Assert.True(_card.IsVisible);
        Assert.Equal([new SmartTriageField("類型", "餐廳"), new SmartTriageField("時間", "19:30")], _card.Fields);
        Assert.Equal("取自郵件中的結構化資料", _card.OriginText);
    }

    [Fact]
    public async Task Switching_threads_or_clearing_the_reading_area_hides_the_previous_card()
    {
        _results.Cards[ReadingData.First] = FakeTriageResults.Result(
            ReadingData.First.Value, null, card: new SmartTriageCard(SmartTriageCardKind.Parcel) { TrackingNumber = "EX1" });
        _source.Show(ReadingData.First);
        await _card.CurrentRefresh;
        Assert.True(_card.IsVisible);

        _source.Show(ReadingData.Second);
        await _card.CurrentRefresh;
        Assert.False(_card.IsVisible);

        _source.Show(null);
        await _card.CurrentRefresh;
        Assert.False(_card.IsVisible);
        Assert.Equal([ReadingData.First, ReadingData.Second], _results.CardQueries);
    }
}
