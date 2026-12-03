using System.Text;
using System.Text.Unicode;
using MailDesk.Core.Mailbox;
using Microsoft.Extensions.Logging;

namespace MailDesk.Infrastructure.Mime;

/// <summary>內文位元組以哪一種方式解碼。</summary>
public enum CharsetDecision
{
    /// <summary>依宣告的字元集；沒有宣告時依 MIME 的預設 US-ASCII（以 windows-1252 解碼）。</summary>
    Declared,

    /// <summary>內容開頭有位元組順序記號，依記號，不論宣告。</summary>
    ByteOrderMark,

    /// <summary>宣告的是 Unicode 以外的字元集，但內容含有非 ASCII 的位元組而且整段都是有效的 UTF-8，以 UTF-8 解碼。</summary>
    Utf8DespiteDeclaration,

    /// <summary>不認得宣告的名稱；內容是有效的 UTF-8，以 UTF-8 解碼。</summary>
    UnrecognizedAsUtf8,

    /// <summary>不認得宣告的名稱；內容不是有效的 UTF-8，以 Latin-1（windows-1252）解碼。</summary>
    UnrecognizedAsLatin1,
}

/// <summary>解碼後的內文文字。</summary>
/// <param name="Text">文字；無效的位元組成為 U+FFFD。</param>
/// <param name="Charset">實際使用的編碼的標準名稱，例如 <c>big5</c>、<c>utf-8</c>。</param>
/// <param name="Decision">為什麼使用這個編碼。</param>
public sealed record DecodedText(string Text, string Charset, CharsetDecision Decision);

/// <summary>
/// 把內文部分解除傳輸編碼後的位元組依宣告的字元集解碼成文字。執行緒安全，可以共用一個執行個體。
/// </summary>
/// <remarks>
/// 規則依序是：
/// <list type="number">
/// <item>開頭有 UTF-8 或 UTF-16 的位元組順序記號時依記號。</item>
/// <item>宣告的名稱先經過別名表正規化（例如 <c>x-gbk</c>、<c>gb2312</c> 成為 GB18030，<c>big5-hkscs</c> 成為 Big5，
/// <c>utf8</c> 成為 UTF-8，前後的引號與空白不影響）；沒有宣告時視為 MIME 預設的 US-ASCII。</item>
/// <item>認得的名稱：宣告的是 Unicode 以外的字元集、內容卻含有非 ASCII 位元組而且整段是有效的 UTF-8 時，以 UTF-8 解碼。
/// 中日韓的舊式編碼與 Latin-1 的一般文字幾乎不可能整段構成有效的 UTF-8，所以這只會修正「實際是 UTF-8 卻宣告成舊式編碼」的郵件。
/// 其他情形依宣告解碼。</item>
/// <item>不認得的名稱：以 UTF-8 嚴格解碼，失敗時以 Latin-1 解碼。Latin-1 使用 windows-1252，
/// 它與 ISO-8859-1 只在 0x80 到 0x9F 不同，郵件中這段實際上都是 windows-1252 的標點。</item>
/// </list>
/// 除了依宣告與依位元組順序記號以外的情形都記錄在日誌：郵件識別碼、部分編號、宣告的名稱與採用的編碼，不記錄內容。
/// 宣告錯誤但內容不是 UTF-8 的情形（例如宣告 ISO-8859-1、實際是 Big5）無法可靠地分辨，依宣告解碼；
/// 內容檔案保存未轉換字元集的位元組，所以之後仍可以用正確的編碼重新解碼。
/// </remarks>
public sealed partial class BodyTextDecoder(ILogger<BodyTextDecoder> logger)
{
    private static readonly Encoding LenientUtf8 = new UTF8Encoding(encoderShouldEmitUTF8Identifier: false, throwOnInvalidBytes: false);

    /// <summary>解碼一個內文部分。</summary>
    /// <param name="content">解除傳輸編碼後的位元組（內容檔案的內容）。</param>
    /// <param name="declaredCharset">部分宣告的字元集（MIME 部分記錄的值）；沒有時為 <see langword="null"/>。</param>
    /// <param name="message">郵件的識別碼，只用於日誌。</param>
    /// <param name="section">部分編號，只用於日誌。</param>
    /// <returns>解碼的結果；不會因為內容或名稱擲出例外。</returns>
    public DecodedText Decode(ReadOnlySpan<byte> content, string? declaredCharset, MessageId message, string section)
    {
        DecodedText result = DecodeBytes(content, declaredCharset);
        if (result.Decision is not (CharsetDecision.Declared or CharsetDecision.ByteOrderMark) && logger.IsEnabled(LogLevel.Information))
        {
            string safeSection = DiagnosticText.Of(section);
            string safeCharset = DiagnosticText.Of(declaredCharset);
            CharsetSubstituted(logger, message.Value, safeSection, safeCharset, result.Charset, result.Decision);
        }

        return result;
    }

    private static DecodedText DecodeBytes(ReadOnlySpan<byte> content, string? declaredCharset)
    {
        if (content.StartsWith((ReadOnlySpan<byte>)[0xEF, 0xBB, 0xBF]))
        {
            return new DecodedText(LenientUtf8.GetString(content[3..]), "utf-8", CharsetDecision.ByteOrderMark);
        }

        if (content.StartsWith((ReadOnlySpan<byte>)[0xFF, 0xFE]))
        {
            return new DecodedText(MailCharsets.Lenient(Encoding.Unicode).GetString(content[2..]), "utf-16", CharsetDecision.ByteOrderMark);
        }

        if (content.StartsWith((ReadOnlySpan<byte>)[0xFE, 0xFF]))
        {
            return new DecodedText(MailCharsets.Lenient(Encoding.BigEndianUnicode).GetString(content[2..]), "utf-16be", CharsetDecision.ByteOrderMark);
        }

        string declared = string.IsNullOrWhiteSpace(declaredCharset) ? "us-ascii" : declaredCharset;
        if (MailCharsets.TryResolve(declared, out Encoding? encoding))
        {
            if (!IsUnicode(encoding) && !Ascii.IsValid(content) && Utf8.IsValid(content))
            {
                return new DecodedText(LenientUtf8.GetString(content), "utf-8", CharsetDecision.Utf8DespiteDeclaration);
            }

            return new DecodedText(MailCharsets.Lenient(encoding).GetString(content), encoding.WebName.ToLowerInvariant(), CharsetDecision.Declared);
        }

        return Utf8.IsValid(content)
            ? new DecodedText(LenientUtf8.GetString(content), "utf-8", CharsetDecision.UnrecognizedAsUtf8)
            : new DecodedText(MailCharsets.Windows1252.GetString(content), "windows-1252", CharsetDecision.UnrecognizedAsLatin1);
    }

    private static bool IsUnicode(Encoding encoding) => encoding.CodePage is 65001 or 1200 or 1201 or 12000 or 12001;

    [LoggerMessage(Level = LogLevel.Information, Message = "Body part {Section} of message {MessageId} declares charset {DeclaredCharset}; decoded as {UsedCharset} ({Decision})")]
    private static partial void CharsetSubstituted(ILogger logger, long messageId, string section, string declaredCharset, string usedCharset, CharsetDecision decision);
}
