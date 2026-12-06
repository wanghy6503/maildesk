using System.Globalization;
using System.Text;
using MailDesk.Core.Ai.Reading;
using MailDesk.Core.Ai.Triage;
using MailDesk.Infrastructure.Ai.PostProcessing;

namespace MailDesk.Infrastructure.Ai.Triage;

/// <summary>智慧整理經過後處理的輸出。</summary>
/// <param name="Gist">一句話的重點（單行，最多 <see cref="SmartTriageLimits.MaxGistLength"/> 個字元）。</param>
/// <param name="NeedsAction">是否可能需要處理。</param>
/// <param name="Card">結構化卡片；模型沒有給、或每個值都被過濾掉時為 <see langword="null"/>。</param>
public sealed record SmartTriageOutput(string Gist, AiNeedsAction NeedsAction, SmartTriageCard? Card);

/// <summary>
/// 智慧整理的確定性後處理（與模型無關，是幻覺的過濾器）：卡片的每個值必須出現在郵件的原文中（正規化後比對）；
/// 金額必須像金額（<see cref="AiAmountFilter"/>）；日期以郵件的日期為基準解析，必須確定到日（<see cref="AiDateResolver"/>）。
/// 不合格的值是空值；不屬於卡片種類的欄位一律丟棄。
/// </summary>
public static class SmartTriageResultParser
{
    /// <summary>解析並過濾；沒有合格的 JSON 時為 <see langword="null"/>。</summary>
    /// <param name="text">模型的輸出（已通過閘道的驗證）。</param>
    /// <param name="source">送出的郵件：<see cref="AiReadingSource.Text"/> 是模型看到的原文，<see cref="AiReadingSource.Date"/> 是日期的基準。</param>
    public static SmartTriageOutput? Parse(string? text, AiReadingSource source)
    {
        ArgumentNullException.ThrowIfNull(source);
        if (SmartTriagePrompts.Triage.Parse(text) is not { } output)
        {
            return null;
        }

        AiNeedsAction needsAction = output.NeedsAction!.ToLowerInvariant() switch
        {
            "yes" => AiNeedsAction.Yes,
            "no" => AiNeedsAction.No,
            _ => AiNeedsAction.Unclear,
        };
        return new SmartTriageOutput(Gist(output.Gist!), needsAction, Card(output.Card, source));
    }

    /// <summary>單行的重點：連續的空白（含換行）合成一個空格；超過上限時在上限之前截斷並加上刪節號，不切開一個字元。</summary>
    public static string Gist(string gist)
    {
        ArgumentNullException.ThrowIfNull(gist);
        string line = string.Join(' ', gist.Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries));
        if (line.Length <= SmartTriageLimits.MaxGistLength)
        {
            return line;
        }

        var builder = new StringBuilder();
        TextElementEnumerator elements = StringInfo.GetTextElementEnumerator(line);
        while (elements.MoveNext())
        {
            string element = elements.GetTextElement();
            if (builder.Length + element.Length > SmartTriageLimits.MaxGistLength - 1)
            {
                break;
            }

            builder.Append(element);
        }

        return builder.ToString().TrimEnd() + "…";
    }

    private static SmartTriageCard? Card(TriageCardOutput? card, AiReadingSource source)
    {
        if (card?.Kind is null)
        {
            return null;
        }

        string text = source.Text;
        var baseDate = DateOnly.FromDateTime(source.Date.DateTime);
        SmartTriageCard result = card.Kind.ToLowerInvariant() switch
        {
            "parcel" => new SmartTriageCard(SmartTriageCardKind.Parcel)
            {
                Carrier = Copied(card.Carrier, text),
                TrackingNumber = Copied(card.TrackingNumber, text),
                ExpectedDelivery = Date(card.ExpectedDelivery, text, baseDate),
            },
            "receipt" => new SmartTriageCard(SmartTriageCardKind.Receipt)
            {
                Merchant = Copied(card.Merchant, text),
                Amount = AiAmountFilter.Accept(card.Amount, text),
                Date = Date(card.Date, text, baseDate),
            },
            _ => new SmartTriageCard(SmartTriageCardKind.Reservation)
            {
                ReservationType = Copied(card.ReservationType, text),
                Date = Date(card.Date, text, baseDate),
                Time = Copied(card.Time, text),
                Location = Copied(card.Location, text),
            },
        };
        return result.IsEmpty ? null : result;
    }

    /// <summary>出現在原文中的值（去掉前後的引號與括號）；沒有值或不在原文中時為 <see langword="null"/>。</summary>
    private static string? Copied(string? value, string source) =>
        AiTextMatch.IsNoValue(value) || !AiTextMatch.OccursIn(value, source) ? null : AiTextMatch.Unwrap(value);

    /// <summary>出現在原文中、以郵件的日期為基準可以確定到日的日期；否則為 <see langword="null"/>。</summary>
    private static DateOnly? Date(string? value, string source, DateOnly baseDate) =>
        Copied(value, source) is { } copied ? AiDateResolver.Resolve(copied, baseDate) : null;
}
