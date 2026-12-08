using System.Text.Json;
using System.Text.Json.Serialization;

namespace MailDesk.Infrastructure.Calendar.Storage;

/// <summary>
/// 一個行事曆的能力描述：依供應者與伺服器回報的屬性決定，存在行事曆的 <c>capabilities</c> 欄位（JSON）。
/// </summary>
/// <param name="CanWrite">可以寫入（伺服器回報的權限）。</param>
/// <param name="ServerSendsInvitations">伺服器代寄邀請（有排程寄件匣，或供應者已知）。</param>
/// <param name="AppliesExternalUpdates">伺服器會把外部主辦人寄來的更新套用到副本。</param>
/// <param name="CopiesHaveSequence">副本保留主辦人的序號。</param>
/// <param name="MaxAlarms">一個事件的提醒數量上限；不明時為 <see langword="null"/>。</param>
/// <param name="NotifiesOrganizerOnAnswer">
/// 寫入回覆狀態時伺服器會通知主辦人。未經真實帳號驗證之前不據以省略回覆的郵件。
/// </param>
public sealed record CalendarCapabilities(
    bool CanWrite,
    bool ServerSendsInvitations,
    bool AppliesExternalUpdates,
    bool CopiesHaveSequence,
    int? MaxAlarms,
    bool NotifiesOrganizerOnAnswer)
{
    private static readonly JsonSerializerOptions Options = new()
    {
        PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
        DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingNull,
    };

    /// <summary>不明的伺服器：只有伺服器回報的寫入權限，其他都取保守的值。</summary>
    public static CalendarCapabilities Unknown(bool canWrite) => new(canWrite, false, false, true, null, false);

    public string Serialize() => JsonSerializer.Serialize(this, Options);

    /// <summary>讀出能力描述；無法解讀時當作唯讀、其他取保守的值。</summary>
    public static CalendarCapabilities Parse(string? json)
    {
        try
        {
            return (json is null ? null : JsonSerializer.Deserialize<CalendarCapabilities>(json, Options)) ?? Unknown(false);
        }
        catch (JsonException)
        {
            return Unknown(false);
        }
    }
}
