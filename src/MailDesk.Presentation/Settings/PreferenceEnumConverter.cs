using System.Text.Json;
using System.Text.Json.Serialization;

namespace MailDesk.Presentation.Settings;

/// <summary>
/// 偏好列舉的序列化：以成員名稱保存，讓設定檔可讀且不受成員順序影響。
/// 讀到不認得的名稱、數字或其他型別時退回預設成員，一個偏好的錯誤不會讓整組偏好失效。
/// </summary>
public sealed class PreferenceEnumConverter<TEnum> : JsonConverter<TEnum>
    where TEnum : struct, Enum
{
    public override TEnum Read(ref Utf8JsonReader reader, Type typeToConvert, JsonSerializerOptions options)
    {
        if (reader.TokenType == JsonTokenType.String)
        {
            string? value = reader.GetString();
            string? name = Enum.GetNames<TEnum>().FirstOrDefault(candidate => string.Equals(candidate, value, StringComparison.OrdinalIgnoreCase));
            if (name is not null)
            {
                return Enum.Parse<TEnum>(name);
            }
        }

        reader.Skip();
        return default;
    }

    public override void Write(Utf8JsonWriter writer, TEnum value, JsonSerializerOptions options)
    {
        ArgumentNullException.ThrowIfNull(writer);
        writer.WriteStringValue(value.ToString());
    }
}
