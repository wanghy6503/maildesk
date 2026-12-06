using System.Text.Json;
using System.Text.Json.Nodes;
using MailDesk.Core.Compose;
using MailDesk.Core.Mailbox;

namespace MailDesk.Presentation.Ai.Proposals;

/// <summary>
/// 把提案的純文字內文與收件者放進草稿：新的草稿沿用 <c>mailto:</c> 的做法（收件者、主旨與每行一個段落的內文），
/// 回覆草稿把開頭的空段落換成內文的段落。只依輸入計算。
/// </summary>
public static class AiProposalDrafts
{
    /// <summary>內文的每一行（換行統一後切開）；空的內文沒有任何一行。</summary>
    public static IReadOnlyList<string> Lines(string body)
    {
        ArgumentNullException.ThrowIfNull(body);
        string normalized = body.Replace("\r\n", "\n", StringComparison.Ordinal).Replace('\r', '\n').TrimEnd('\n');
        return normalized.Length == 0 ? [] : normalized.Split('\n');
    }

    /// <summary>新草稿的內容：收件者、主旨與內文，與 <c>mailto:</c> 網址解析的結果相同的形式。</summary>
    /// <exception cref="ArgumentException">收件者中有不是單一合法位址的項目。</exception>
    public static MailtoMessage ToMailto(IReadOnlyList<string> to, IReadOnlyList<string> cc, IReadOnlyList<string> bcc, string subject, string body)
    {
        ArgumentNullException.ThrowIfNull(subject);
        return new MailtoMessage(Addresses(to), Addresses(cc), Addresses(bcc), subject, Lines(body));
    }

    /// <summary>文字是一個合法的位址（可以帶名稱，例如 <c>Name &lt;name@example.com&gt;</c>）。</summary>
    public static bool IsAddress(string text) => AddressParser.Parse(text ?? string.Empty) is [{ IsValid: true }];

    /// <summary>
    /// 把收件者欄位的文字（逗號或分號分隔）拆成位址；有任何一項不是合法的位址時傳回 <see langword="false"/>。
    /// 結果只保留位址（不保留名稱），重複的位址只留第一個。
    /// </summary>
    public static bool TryParseRecipients(string text, out IReadOnlyList<string> addresses)
    {
        IReadOnlyList<AddressToken> tokens = AddressParser.Parse(text ?? string.Empty);
        if (tokens.Any(token => !token.IsValid))
        {
            addresses = [];
            return false;
        }

        addresses = [.. tokens.Select(token => token.Address).Distinct(StringComparer.OrdinalIgnoreCase)];
        return true;
    }

    /// <summary>收件者在欄位中的文字：以逗號與空白分隔。</summary>
    public static string RecipientText(IReadOnlyList<string> addresses) => string.Join(", ", addresses);

    /// <summary>
    /// 把編輯器文件開頭的那一個空段落換成內文的段落（每行一段，空行是沒有內容的段落），其餘（簽名、引文）不變。
    /// 新建立的回覆草稿的文件就是這個形式；文件不是這個形式（例如已有內容）時傳回 <see langword="null"/>，不改變任何東西。
    /// </summary>
    public static string? WithLeadLines(string documentJson, IReadOnlyList<string> lines)
    {
        ArgumentNullException.ThrowIfNull(documentJson);
        ArgumentNullException.ThrowIfNull(lines);
        JsonNode? root;
        try
        {
            root = JsonNode.Parse(documentJson);
        }
        catch (JsonException)
        {
            return null;
        }

        if (root?["content"] is not JsonArray content
            || content.Count == 0
            || content[0] is not JsonObject first
            || first["type"]?.GetValue<string>() != "paragraph"
            || first.ContainsKey("content"))
        {
            return null;
        }

        content.RemoveAt(0);
        for (int index = lines.Count - 1; index >= 0; index--)
        {
            content.Insert(0, Paragraph(lines[index]));
        }

        return root.ToJsonString();
    }

    private static List<EmailAddress> Addresses(IReadOnlyList<string> texts)
    {
        ArgumentNullException.ThrowIfNull(texts);
        var addresses = new List<EmailAddress>();
        foreach (string text in texts)
        {
            if (AddressParser.Parse(text) is not [{ IsValid: true } token])
            {
                throw new ArgumentException("Every recipient must be one valid address.", nameof(texts));
            }

            addresses.Add(token.ToEmailAddress());
        }

        return addresses;
    }

    private static JsonObject Paragraph(string text)
    {
        var paragraph = new JsonObject { ["type"] = "paragraph" };

        // 編輯器的文字節點不能是空字串，空行就是沒有內容的段落
        if (text.Length > 0)
        {
            paragraph["content"] = new JsonArray(new JsonObject { ["type"] = "text", ["text"] = text });
        }

        return paragraph;
    }
}
