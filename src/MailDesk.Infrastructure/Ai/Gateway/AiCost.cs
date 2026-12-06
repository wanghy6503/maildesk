using MailDesk.Core.Ai;

namespace MailDesk.Infrastructure.Ai.Gateway;

/// <summary>一次模型呼叫的用量、費用與計入預算的值。</summary>
/// <param name="Usage">回報的用量；沒有回報時為 <see langword="null"/>。</param>
/// <param name="Cost">回報的費用；單價或用量未知時為 <see langword="null"/>（未知，不是零）。</param>
/// <param name="ChargedTokens">計入預算的 token：回報的值，沒有回報的欄位以估計補上。</param>
/// <param name="ChargedCost">計入預算的費用；單價未知時為 <see langword="null"/>（這個模型只計 token）。</param>
internal sealed record AiCallCharge(AiUsage? Usage, decimal? Cost, long ChargedTokens, decimal? ChargedCost)
{
    /// <summary>這次呼叫在任務或工作階段合計中的樣子。</summary>
    public AiUsageTotals Totals => new(
        Usage?.InputTokens is { } input ? input + (Usage.CacheReadInputTokens ?? 0) + (Usage.CacheWriteInputTokens ?? 0) : null,
        Usage?.OutputTokens,
        Cost);
}

/// <summary>
/// 費用的計算。快取讀寫的輸入 token 以輸入的單價計算（近似值：閘道不使用供應者的提示快取，這兩個欄位通常是零或空值）。
/// 資料庫以奈美元（10⁻⁹ 美元）的整數保存，換算時無條件進位，所以累計的預算不會因為捨入而少算。
/// </summary>
internal static class AiCost
{
    private const decimal NanoPerUsd = 1_000_000_000m;

    /// <summary>
    /// 計算一次呼叫的費用與計入預算的值。
    /// </summary>
    /// <param name="profile">凍結的模型設定檔（單價）。</param>
    /// <param name="usage">回報的用量；沒有回報時為 <see langword="null"/>。</param>
    /// <param name="estimatedInput">送出內容的估計 token。</param>
    /// <param name="estimatedOutput">收到內容的估計 token。</param>
    public static AiCallCharge Charge(AiModelProfile profile, AiUsage? usage, long estimatedInput, long estimatedOutput)
    {
        long cached = (usage?.CacheReadInputTokens ?? 0) + (usage?.CacheWriteInputTokens ?? 0);
        long chargedInput = (usage?.InputTokens ?? estimatedInput) + cached;
        long chargedOutput = usage?.OutputTokens ?? estimatedOutput;
        decimal? cost = usage is { InputTokens: { } input, OutputTokens: { } output } ? Price(profile, input + cached, output) : null;
        return new AiCallCharge(usage, cost, chargedInput + chargedOutput, Price(profile, chargedInput, chargedOutput));
    }

    /// <summary>以單價計算費用；單價未知時為 <see langword="null"/>。</summary>
    public static decimal? Price(AiModelProfile profile, long inputTokens, long outputTokens) =>
        profile is { InputPricePerMillion: { } input, OutputPricePerMillion: { } output }
            ? ((inputTokens * input) + (outputTokens * output)) / 1_000_000m
            : null;

    public static long? ToNano(decimal? usd) => usd is { } value ? (long)decimal.Ceiling(value * NanoPerUsd) : null;

    public static decimal? FromNano(long? nano) => nano is { } value ? value / NanoPerUsd : null;
}
