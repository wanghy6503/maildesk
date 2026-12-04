using System.Text.Encodings.Web;
using System.Text.Json;
using System.Text.Unicode;
using MailDesk.Core.Mailbox;

namespace MailDesk.Infrastructure.Storage.Mail;

/// <summary>
/// 位址與 References 的 JSON 格式。位址是 <c>{"name": 顯示名稱或 null, "address": 位址}</c>；
/// 郵件的位址是 <c>{"from": [...], "to": [...], "cc": [...], "bcc": [...], "replyTo": [...]}</c>。
/// </summary>
internal static class MailJson
{
    // 中日韓文字不轉成 \u 跳脫，資料庫中的文字可以直接閱讀；HTML 的特殊字元仍會跳脫
    private static readonly JsonWriterOptions WriterOptions = new() { Encoder = JavaScriptEncoder.Create(UnicodeRanges.All) };

    public static string Addresses(MessageAddresses addresses)
    {
        using var buffer = new MemoryStream();
        using (var writer = new Utf8JsonWriter(buffer, WriterOptions))
        {
            writer.WriteStartObject();
            WriteList(writer, "from", addresses.From);
            WriteList(writer, "to", addresses.To);
            WriteList(writer, "cc", addresses.Cc);
            WriteList(writer, "bcc", addresses.Bcc);
            WriteList(writer, "replyTo", addresses.ReplyTo);
            writer.WriteEndObject();
        }

        return System.Text.Encoding.UTF8.GetString(buffer.ToArray());
    }

    public static string List(IEnumerable<EmailAddress> addresses)
    {
        using var buffer = new MemoryStream();
        using (var writer = new Utf8JsonWriter(buffer, WriterOptions))
        {
            WriteArray(writer, addresses);
        }

        return System.Text.Encoding.UTF8.GetString(buffer.ToArray());
    }

    public static string Strings(IEnumerable<string> values)
    {
        using var buffer = new MemoryStream();
        using (var writer = new Utf8JsonWriter(buffer, WriterOptions))
        {
            writer.WriteStartArray();
            foreach (string value in values)
            {
                writer.WriteStringValue(value);
            }

            writer.WriteEndArray();
        }

        return System.Text.Encoding.UTF8.GetString(buffer.ToArray());
    }

    /// <summary>讀出郵件位址中計算討論串參與者需要的 From、To 與 Cc；缺少的項目視為空的。</summary>
    public static (List<EmailAddress> From, List<EmailAddress> To, List<EmailAddress> Cc) Participants(string json)
    {
        MessageAddresses addresses = All(json);
        return ((List<EmailAddress>)addresses.From, (List<EmailAddress>)addresses.To, (List<EmailAddress>)addresses.Cc);
    }

    /// <summary>讀出郵件的全部位址；缺少的項目視為空的。</summary>
    public static MessageAddresses All(string json)
    {
        using var document = JsonDocument.Parse(json);
        JsonElement root = document.RootElement;
        return new MessageAddresses
        {
            From = ReadList(root, "from"),
            To = ReadList(root, "to"),
            Cc = ReadList(root, "cc"),
            Bcc = ReadList(root, "bcc"),
            ReplyTo = ReadList(root, "replyTo"),
        };
    }

    private static void WriteList(Utf8JsonWriter writer, string name, IEnumerable<EmailAddress> addresses)
    {
        writer.WritePropertyName(name);
        WriteArray(writer, addresses);
    }

    private static void WriteArray(Utf8JsonWriter writer, IEnumerable<EmailAddress> addresses)
    {
        writer.WriteStartArray();
        foreach (EmailAddress address in addresses)
        {
            writer.WriteStartObject();
            writer.WriteString("name", address.DisplayName);
            writer.WriteString("address", address.Address);
            writer.WriteEndObject();
        }

        writer.WriteEndArray();
    }

    private static List<EmailAddress> ReadList(JsonElement root, string name)
    {
        var list = new List<EmailAddress>();
        if (root.ValueKind != JsonValueKind.Object || !root.TryGetProperty(name, out JsonElement array) || array.ValueKind != JsonValueKind.Array)
        {
            return list;
        }

        foreach (JsonElement item in array.EnumerateArray())
        {
            string? displayName = item.TryGetProperty("name", out JsonElement n) && n.ValueKind == JsonValueKind.String ? n.GetString() : null;
            string address = item.TryGetProperty("address", out JsonElement a) && a.ValueKind == JsonValueKind.String ? a.GetString()! : string.Empty;
            list.Add(new EmailAddress(displayName, address));
        }

        return list;
    }
}
