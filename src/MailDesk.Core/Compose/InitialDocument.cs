using System.Globalization;
using System.Text;
using System.Text.Json;

namespace MailDesk.Core.Compose;

/// <summary>插入新草稿的簽名內容（簽名保存時已由編輯器序列化）。</summary>
/// <param name="Id">簽名的識別碼；臨時簽名為 <see langword="null"/>。</param>
/// <param name="Html">序列化的 HTML。</param>
/// <param name="Text">純文字。</param>
public sealed record SignatureContent(SignatureId? Id, string Html, string Text);

/// <summary>
/// 由草稿種子產生編輯器的初始文件（編輯器文件模型的 JSON 字串，主機以 <c>setDocument</c> 交給編輯器）。
/// </summary>
public static class InitialDocument
{
    /// <summary>純文字格式中簽名的分隔行。</summary>
    public const string SignatureSeparator = "-- ";

    /// <summary>
    /// 產生初始文件。HTML 格式依序是：開頭的段落（<c>mailto:</c> 的內文每行一段，沒有時是一個空段落讓游標停在那裡）、
    /// 簽名、轉寄標頭、引文；以附件轉寄只有開頭與簽名；再次寄送不插入簽名，只有一個空段落（來源內文以
    /// <see cref="DraftSeed.ImportHtml"/> 另外匯入）。純文字格式只有段落：簽名是分隔行加簽名的每一行；
    /// 回覆的引文是引言一行加上來源純文字每行加 <c>&gt; </c>（原本以 <c>&gt;</c> 開頭的行再加一層 <c>&gt;</c>）；
    /// 轉寄是轉寄標頭的每一列加上來源純文字。
    /// </summary>
    /// <param name="seed">草稿種子；格式取自 <see cref="DraftSeed.Format"/>。</param>
    /// <param name="signature">身分的預設簽名；沒有時為 <see langword="null"/>。</param>
    public static string Create(DraftSeed seed, SignatureContent? signature)
    {
        ArgumentNullException.ThrowIfNull(seed);
        SignatureContent? inserted = seed.Kind == DraftKind.Resend ? null : signature;
        using MemoryStream stream = new();
        using (Utf8JsonWriter writer = new(stream))
        {
            writer.WriteStartObject();
            writer.WriteString("type", "doc");
            writer.WriteStartArray("content");
            if (seed.Format == DraftFormat.Plain)
            {
                foreach (string line in PlainLines(seed, inserted))
                {
                    WriteParagraph(writer, line);
                }
            }
            else
            {
                WriteHtmlContent(writer, seed, inserted);
            }

            writer.WriteEndArray();
            writer.WriteEndObject();
        }

        return Encoding.UTF8.GetString(stream.ToArray());
    }

    private static void WriteHtmlContent(Utf8JsonWriter writer, DraftSeed seed, SignatureContent? signature)
    {
        foreach (string line in LeadLines(seed))
        {
            WriteParagraph(writer, line);
        }

        if (signature is not null)
        {
            writer.WriteStartObject();
            writer.WriteString("type", "signature");
            writer.WriteStartObject("attrs");
            writer.WriteString("id", signature.Id is { } id ? id.Value.ToString(CultureInfo.InvariantCulture) : string.Empty);
            writer.WriteString("html", signature.Html);
            writer.WriteString("text", signature.Text);
            writer.WriteEndObject();
            writer.WriteEndObject();
        }

        if (seed.ForwardHeader is { } header && seed.Quote is not null)
        {
            writer.WriteStartObject();
            writer.WriteString("type", "forwardHeader");
            writer.WriteStartObject("attrs");
            writer.WriteString("title", header.Title);
            writer.WriteStartArray("rows");
            foreach (ForwardHeaderRow row in header.Rows)
            {
                writer.WriteStartObject();
                writer.WriteString("label", row.Label);
                writer.WriteString("value", row.Value);
                writer.WriteEndObject();
            }

            writer.WriteEndArray();
            writer.WriteEndObject();
            writer.WriteEndObject();
        }

        if (seed.Quote is { } quote)
        {
            writer.WriteStartObject();
            writer.WriteString("type", "quote");
            writer.WriteStartObject("attrs");
            writer.WriteString("sourceMessageId", quote.SourceMessageId);
            writer.WriteString("kind", quote.Kind == QuoteKind.Forward ? "forward" : "reply");
            writer.WriteString("attribution", quote.Attribution);
            writer.WriteString("html", quote.Html);
            writer.WriteString("text", quote.Text);
            writer.WriteBoolean("collapsed", quote.Collapsed);
            writer.WriteEndObject();
            writer.WriteEndObject();
        }
    }

    private static List<string> PlainLines(DraftSeed seed, SignatureContent? signature)
    {
        List<string> lines = [.. LeadLines(seed)];
        if (signature is not null)
        {
            lines.Add(SignatureSeparator);
            lines.AddRange(SplitLines(signature.Text));
        }

        if (seed.Quote is not { } quote)
        {
            return lines;
        }

        // 空一行把引文與上面的內容分開
        lines.Add(string.Empty);
        if (quote.Kind == QuoteKind.Forward)
        {
            if (seed.ForwardHeader is { } header)
            {
                lines.Add(header.Title);
                lines.AddRange(header.Rows.Select(row => $"{row.Label}: {row.Value}"));
                lines.Add(string.Empty);
            }

            lines.AddRange(SplitLines(quote.Text));
            return lines;
        }

        if (quote.Attribution.Length > 0)
        {
            lines.Add(quote.Attribution);
        }

        lines.AddRange(SplitLines(quote.Text).Select(QuoteLine));
        return lines;
    }

    private static IReadOnlyList<string> LeadLines(DraftSeed seed) => seed.BodyLines.Count > 0 ? seed.BodyLines : [string.Empty];

    private static string QuoteLine(string line) =>
        line.Length == 0 ? ">" : line[0] == '>' ? ">" + line : "> " + line;

    private static string[] SplitLines(string text)
    {
        string normalized = text.Replace("\r\n", "\n", StringComparison.Ordinal).Replace('\r', '\n').TrimEnd('\n');
        return normalized.Length == 0 ? [] : normalized.Split('\n');
    }

    private static void WriteParagraph(Utf8JsonWriter writer, string text)
    {
        writer.WriteStartObject();
        writer.WriteString("type", "paragraph");
        if (text.Length > 0)
        {
            // 編輯器的文字節點不能是空字串，空行就是沒有內容的段落
            writer.WriteStartArray("content");
            writer.WriteStartObject();
            writer.WriteString("type", "text");
            writer.WriteString("text", text);
            writer.WriteEndObject();
            writer.WriteEndArray();
        }

        writer.WriteEndObject();
    }
}
