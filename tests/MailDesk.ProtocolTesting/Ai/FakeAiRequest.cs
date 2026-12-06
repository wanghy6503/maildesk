using System.Text;
using System.Text.Json.Nodes;

namespace MailDesk.ProtocolTesting.Ai;

/// <summary>假伺服器收到的一個請求：請求列、依收到順序的標頭（名稱保留原本的大小寫）與完整的本文。</summary>
/// <param name="Method">HTTP 方法。</param>
/// <param name="Path">請求的路徑（含查詢字串）。</param>
/// <param name="Headers">標頭，依收到的順序。</param>
/// <param name="Body">本文（已去掉 chunked 的分界）。</param>
public sealed record FakeAiRequest(string Method, string Path, IReadOnlyList<(string Name, string Value)> Headers, byte[] Body)
{
    /// <summary>本文以 UTF-8 解碼的文字。</summary>
    public string BodyText => Encoding.UTF8.GetString(Body);

    /// <summary>本文解析成的 JSON 物件（本文不是 JSON 物件時擲出例外）。</summary>
    public JsonObject Json => JsonNode.Parse(Body)!.AsObject();

    /// <summary>指定名稱（不分大小寫）的第一個標頭的值；沒有時是 <see langword="null"/>。</summary>
    public string? Header(string name) =>
        Headers.Where(header => string.Equals(header.Name, name, StringComparison.OrdinalIgnoreCase)).Select(header => header.Value).FirstOrDefault();
}
