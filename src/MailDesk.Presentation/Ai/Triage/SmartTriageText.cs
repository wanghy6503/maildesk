using System.Globalization;
using MailDesk.Core.Ai.Reading;
using MailDesk.Core.Ai.Triage;

namespace MailDesk.Presentation.Ai.Triage;

/// <summary>卡片的一個欄位：名稱與值（值是郵件中的文字或標記的值，以純文字呈現）。</summary>
/// <param name="Label">欄位的名稱。</param>
/// <param name="Value">值。</param>
public sealed record SmartTriageField(string Label, string Value);

/// <summary>智慧整理的結果轉成介面文字：卡片的種類、欄位與一行的說明、清單列的重點與提示。日期以目前的文化格式化。</summary>
public static class SmartTriageText
{
    // schema.org 的訂位型別與它的資源鍵；不認得的型別與模型擷取的類型原樣顯示
    private static readonly HashSet<string> KnownReservations = new(StringComparer.Ordinal)
    {
        "FoodEstablishmentReservation",
        "FlightReservation",
        "LodgingReservation",
        "TrainReservation",
        "BusReservation",
        "RentalCarReservation",
        "EventReservation",
        "TaxiReservation",
        "BoatReservation",
        "Reservation",
    };

    /// <summary>卡片種類的名稱，例如「包裹」。</summary>
    public static string Kind(SmartTriageCardKind kind) => SmartTriageStrings.Get("Card.Kind." + kind);

    /// <summary>卡片的欄位，依固定的順序，只列有值的欄位。</summary>
    public static IReadOnlyList<SmartTriageField> Fields(SmartTriageCard card)
    {
        ArgumentNullException.ThrowIfNull(card);
        var fields = new List<SmartTriageField>();
        void Add(string key, string? value)
        {
            if (!string.IsNullOrWhiteSpace(value))
            {
                fields.Add(new SmartTriageField(SmartTriageStrings.Get("Card.Field." + key), value));
            }
        }

        switch (card.Kind)
        {
            case SmartTriageCardKind.Parcel:
                Add("Carrier", card.Carrier);
                Add("TrackingNumber", card.TrackingNumber);
                Add("ExpectedDelivery", Date(card.ExpectedDelivery));
                break;
            case SmartTriageCardKind.Receipt:
                Add("Merchant", card.Merchant);
                Add("Amount", card.Amount);
                Add("Date", Date(card.Date));
                break;
            default:
                Add("ReservationType", ReservationType(card.ReservationType));
                Add("Date", Date(card.Date));
                Add("Time", card.Time);
                Add("Location", card.Location);
                break;
        }

        return fields;
    }

    /// <summary>卡片的一行說明，例如「包裹：Example Express · EX123 · 12/18」；清單列在沒有重點時顯示它。</summary>
    public static string Line(SmartTriageCard card)
    {
        ArgumentNullException.ThrowIfNull(card);
        string values = string.Join(SmartTriageStrings.Get("Card.Separator"), Fields(card).Select(field => field.Value));
        return SmartTriageStrings.Format("Card.Line", Kind(card.Kind), values);
    }

    /// <summary>清單列顯示的文字：重點；沒有重點時是卡片的一行說明；都沒有時為 <see langword="null"/>。</summary>
    public static string? RowText(SmartTriageResult result)
    {
        ArgumentNullException.ThrowIfNull(result);
        return result.Gist is { Length: > 0 } gist ? gist : result.Card is { } card ? Line(card) : null;
    }

    /// <summary>清單列的提示：可能需要處理時是「可能需要處理」，其他時候為 <see langword="null"/>。</summary>
    public static string? Hint(SmartTriageResult result)
    {
        ArgumentNullException.ThrowIfNull(result);
        return result.NeedsAction == AiNeedsAction.Yes ? SmartTriageStrings.Get("Row.NeedsAction") : null;
    }

    /// <summary>訂位的類型：schema.org 的型別換成在地化的名稱，其他原樣顯示。</summary>
    public static string? ReservationType(string? type) =>
        type is not null && KnownReservations.Contains(type) ? SmartTriageStrings.Get("Card.Reservation." + type) : type;

    private static string? Date(DateOnly? date) => date?.ToString("d", CultureInfo.CurrentCulture);
}
