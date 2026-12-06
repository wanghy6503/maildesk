using System.Globalization;
using MailDesk.Core.Ai;

namespace MailDesk.Presentation.Ai;

/// <summary>
/// AI 的列舉、失敗與用量轉成介面文字。數字以目前的文化格式化；費用以美元表示，未知時一律是「未知」而不是零。
/// 閱讀與撰寫助手等其他 AI 介面可以共用這裡的文字，讓同一個原因在每個地方的說法相同。
/// </summary>
public static class AiText
{
    private static readonly AiOutboundContent[] ContentKinds =
    [
        AiOutboundContent.MessageText,
        AiOutboundContent.Selection,
        AiOutboundContent.Draft,
        AiOutboundContent.UserText,
        AiOutboundContent.MailboxData,
        AiOutboundContent.Highlights,
    ];

    private static readonly AiModelCapabilities[] CapabilityKinds =
    [
        AiModelCapabilities.Streaming,
        AiModelCapabilities.StructuredOutput,
        AiModelCapabilities.ToolUse,
        AiModelCapabilities.UsageReporting,
    ];

    /// <summary>動作的名稱，例如「摘要」。</summary>
    public static string Action(AiAction action) => AiStrings.Get("Action." + action);

    /// <summary>推理強度的名稱。</summary>
    public static string Effort(AiEffort effort) => AiStrings.Get("Effort." + effort);

    /// <summary>供應者種類的名稱。</summary>
    public static string Kind(AiProviderKind kind) => AiStrings.Get("Kind." + kind);

    /// <summary>位置：本機或遠端。</summary>
    public static string Location(bool isLocal) => AiStrings.Get(isLocal ? "Location.Local" : "Location.Remote");

    /// <summary>金鑰的狀態。</summary>
    public static string KeyState(AiKeyState state) => AiStrings.Get("KeyState." + state);

    /// <summary>基底網址不被接受的原因與怎麼修正。</summary>
    public static string AddressError(AiEndpointAddressError error) => AiStrings.Get("AddressError." + error);

    /// <summary>能力的名稱。</summary>
    public static string Capability(AiModelCapabilities capability) => AiStrings.Get("Capability." + capability);

    /// <summary>多個能力以頓號連接；沒有任何能力時是「無」。</summary>
    public static string Capabilities(AiModelCapabilities capabilities)
    {
        string[] names = [.. CapabilityKinds.Where(kind => capabilities.HasFlag(kind)).Select(Capability)];
        return names.Length == 0 ? AiStrings.Get("Capability.None") : string.Join(AiStrings.Get("ListSeparator"), names);
    }

    /// <summary>送出的內容種類，以頓號連接，例如「郵件的標頭與內文、你輸入的指示」。</summary>
    public static string Content(AiOutboundContent content)
    {
        string[] names = [.. ContentKinds.Where(kind => content.HasFlag(kind)).Select(kind => AiStrings.Get("Content." + kind))];
        return names.Length == 0 ? AiStrings.Get("Content.None") : string.Join(AiStrings.Get("ListSeparator"), names);
    }

    /// <summary>美元的金額，例如 <c>US$0.42</c>；小額保留到四位小數。</summary>
    public static string Cost(decimal usd) => AiStrings.Format("Cost", usd.ToString("#,0.00##", CultureInfo.CurrentCulture));

    /// <summary>token 數，以千分位格式化。</summary>
    public static string Tokens(long tokens) => tokens.ToString("N0", CultureInfo.CurrentCulture);

    /// <summary>延遲：一秒以內以毫秒表示，其餘以秒表示。</summary>
    public static string Latency(TimeSpan latency) => latency < TimeSpan.FromSeconds(1)
        ? AiStrings.Format("Latency.Milliseconds", ((int)Math.Round(latency.TotalMilliseconds)).ToString(CultureInfo.CurrentCulture))
        : AiStrings.Format("Latency.Seconds", latency.TotalSeconds.ToString("0.0", CultureInfo.CurrentCulture));

    /// <summary>
    /// 一段期間的費用：沒有呼叫時是零；全部呼叫的費用都未知時是「未知」；部分未知時是「至少」已知的部分並說明未知的呼叫數。
    /// </summary>
    public static string PeriodCost(AiUsagePeriod period)
    {
        ArgumentNullException.ThrowIfNull(period);
        if (period.CallsWithUnknownCost == 0)
        {
            return Cost(period.CostUsd);
        }

        return period.CallsWithUnknownCost >= period.Calls
            ? AiStrings.Get("CostUnknown")
            : AiStrings.Format("CostAtLeast", Cost(period.CostUsd), period.CallsWithUnknownCost);
    }

    /// <summary>
    /// 失敗的原因與可以怎麼做。只使用失敗的種類與它的細節（伺服器的錯誤類型、狀態碼、可以再試的時間、轉址目標的來源），
    /// 不含任何提示詞、郵件或回應的內容。
    /// </summary>
    /// <param name="failure">失敗。</param>
    /// <param name="time">把可以再試的時間轉成當地時間。</param>
    public static string Failure(AiFailure failure, TimeProvider time)
    {
        ArgumentNullException.ThrowIfNull(failure);
        ArgumentNullException.ThrowIfNull(time);
        string text = failure.Reason switch
        {
            AiFailureReason.InvalidRequest when failure.ServerErrorType is { Length: > 0 } type => AiStrings.Format("Failure.InvalidRequest.Typed", type),
            AiFailureReason.ServerError when failure.StatusCode is { } status => AiStrings.Format("Failure.ServerError.Status", status),
            AiFailureReason.Redirected when failure.RedirectOrigin is { Length: > 0 } origin => AiStrings.Format("Failure.Redirected.Target", origin),
            AiFailureReason.Refusal when failure.RefusalCategory is { Length: > 0 } category => AiStrings.Format("Failure.Refusal.Category", category),
            AiFailureReason.CapabilityMissing => AiStrings.Format("Failure.CapabilityMissing", Capabilities(failure.MissingCapabilities)),
            _ => AiStrings.Get("Failure." + failure.Reason),
        };

        if (failure.RetryAt is { } retryAt && failure.Reason is AiFailureReason.RateLimited or AiFailureReason.Overloaded)
        {
            DateTimeOffset local = TimeZoneInfo.ConvertTime(retryAt, time.LocalTimeZone);
            text = AiStrings.Format("Failure.RetryAt", text, local.ToString("t", CultureInfo.CurrentCulture));
        }

        return text;
    }

    /// <summary>以當地時間顯示的日期與時間。</summary>
    public static string LocalTime(DateTimeOffset value, TimeProvider time)
    {
        ArgumentNullException.ThrowIfNull(time);
        return TimeZoneInfo.ConvertTime(value, time.LocalTimeZone).ToString("g", CultureInfo.CurrentCulture);
    }
}
