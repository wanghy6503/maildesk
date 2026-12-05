using System.Text;
using System.Text.Json;
using MailDesk.Core.Mailbox;

namespace MailDesk.Presentation.Compose.Recipients;

/// <summary>位址標記與文字之間的轉換：編輯與複製時的文字、應用程式內的剪貼簿資料，以及輸入中的分隔字元。</summary>
public static class RecipientText
{
    /// <summary>
    /// 應用程式內複製標記時放進剪貼簿的自訂格式。內容是 <see cref="Serialize"/> 的 UTF-8 文字；
    /// 同時放入 <see cref="FormatList"/> 的純文字，貼到其他程式時仍然可用。
    /// </summary>
    public const string ClipboardFormat = "MailDesk.Recipients";

    private const string NameProperty = "name";
    private const string AddressProperty = "address";

    /// <summary>
    /// 一個位址的文字形式：有名稱時為 <c>名稱 &lt;位址&gt;</c>，名稱含有分隔字元、引號、角括號或括號時加上引號；
    /// 沒有名稱時只有位址。這個文字交給位址解析會得到同樣的名稱與位址。
    /// </summary>
    public static string Format(EmailAddress address)
    {
        ArgumentNullException.ThrowIfNull(address);
        string name = address.DisplayName?.Trim() ?? string.Empty;
        if (name.Length == 0)
        {
            return address.Address;
        }

        if (name.IndexOfAny([',', ';', '"', '<', '>', '(', ')', '@', '\\']) >= 0)
        {
            name = "\"" + name.Replace("\\", "\\\\", StringComparison.Ordinal).Replace("\"", "\\\"", StringComparison.Ordinal) + "\"";
        }

        return $"{name} <{address.Address}>";
    }

    /// <summary>多個位址以 <c>, </c> 連接的文字形式，供複製到剪貼簿。</summary>
    public static string FormatList(IEnumerable<EmailAddress> addresses)
    {
        ArgumentNullException.ThrowIfNull(addresses);
        return string.Join(", ", addresses.Select(Format));
    }

    /// <summary>把位址轉成剪貼簿自訂格式的內容（JSON 陣列，每個元素有名稱與位址）。</summary>
    public static string Serialize(IEnumerable<EmailAddress> addresses)
    {
        ArgumentNullException.ThrowIfNull(addresses);
        using var buffer = new MemoryStream();
        using (var writer = new Utf8JsonWriter(buffer))
        {
            writer.WriteStartArray();
            foreach (EmailAddress address in addresses)
            {
                writer.WriteStartObject();
                writer.WriteString(NameProperty, address.DisplayName);
                writer.WriteString(AddressProperty, address.Address);
                writer.WriteEndObject();
            }

            writer.WriteEndArray();
        }

        return Encoding.UTF8.GetString(buffer.ToArray());
    }

    /// <summary>讀回 <see cref="Serialize"/> 的內容；格式不符（例如其他程式放入的同名格式）時傳回 <see langword="null"/>。</summary>
    public static IReadOnlyList<EmailAddress>? Deserialize(string payload)
    {
        ArgumentNullException.ThrowIfNull(payload);
        try
        {
            using JsonDocument document = JsonDocument.Parse(payload);
            if (document.RootElement.ValueKind != JsonValueKind.Array)
            {
                return null;
            }

            List<EmailAddress> addresses = [];
            foreach (JsonElement element in document.RootElement.EnumerateArray())
            {
                if (element.ValueKind != JsonValueKind.Object
                    || !element.TryGetProperty(AddressProperty, out JsonElement address)
                    || address.ValueKind != JsonValueKind.String
                    || string.IsNullOrWhiteSpace(address.GetString()))
                {
                    return null;
                }

                string? name = element.TryGetProperty(NameProperty, out JsonElement nameElement) && nameElement.ValueKind == JsonValueKind.String
                    ? nameElement.GetString()
                    : null;
                addresses.Add(new EmailAddress(name, address.GetString()!));
            }

            return addresses;
        }
        catch (JsonException)
        {
            return null;
        }
    }

    /// <summary>
    /// 文字中最後一個分隔字元（<c>,</c>、<c>;</c> 或換行）的位置；引號、角括號與括號內的 <c>,</c> 與 <c>;</c> 不算，
    /// 換行一律算。沒有時傳回 -1。
    /// </summary>
    internal static int LastSeparator(string text)
    {
        int last = -1;
        bool quoted = false;
        int angle = 0;
        int paren = 0;
        for (int index = 0; index < text.Length; index++)
        {
            char c = text[index];
            if (c is '\r' or '\n')
            {
                quoted = false;
                angle = 0;
                paren = 0;
                last = index;
                continue;
            }

            if (quoted)
            {
                if (c == '\\')
                {
                    index++;
                }
                else if (c == '"')
                {
                    quoted = false;
                }

                continue;
            }

            switch (c)
            {
                case '"':
                    quoted = true;
                    break;
                case '<':
                    angle++;
                    break;
                case '>' when angle > 0:
                    angle--;
                    break;
                case '(':
                    paren++;
                    break;
                case ')' when paren > 0:
                    paren--;
                    break;
                case ',' or ';' when angle == 0 && paren == 0:
                    last = index;
                    break;
            }
        }

        return last;
    }
}
