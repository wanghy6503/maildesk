using System.Diagnostics.CodeAnalysis;
using System.Text;

namespace MailDesk.Infrastructure.Contacts.VCard;

/// <summary>vCard 的版本。</summary>
public enum VCardVersion
{
    /// <summary>2.1：只讀取與原樣輸出（匯入的檔案），不支援保留式寫回。</summary>
    Version21,

    /// <summary>3.0。</summary>
    Version30,

    /// <summary>4.0。</summary>
    Version40,
}

/// <summary>vCard 無法解讀的原因。</summary>
public enum VCardParseError
{
    /// <summary>超過 <see cref="VCardDocument.MaxBytes"/>。</summary>
    TooLarge,

    /// <summary>沒有任何 <c>BEGIN:VCARD</c>。</summary>
    NoCard,

    /// <summary>預期一張卡片，卻有不只一張。</summary>
    MultipleCards,

    /// <summary>
    /// 結構錯誤：沒有 <c>END:VCARD</c>、卡片中有另一張卡片、卡片中的行不是屬性的形式（沒有冒號或沒有名稱）、
    /// <c>VERSION</c> 重複或不是 2.1、3.0、4.0。
    /// </summary>
    Malformed,
}

/// <summary>解析一張 vCard 的結果：成功時有 <see cref="Document"/>，失敗時有 <see cref="Error"/>。解析不會擲出例外。</summary>
public sealed class VCardParseResult
{
    private VCardParseResult(VCardDocument? document, VCardParseError? error)
    {
        Document = document;
        Error = error;
    }

    /// <summary>解析出的卡片；失敗時為 <see langword="null"/>。</summary>
    public VCardDocument? Document { get; }

    /// <summary>失敗的原因；成功時為 <see langword="null"/>。</summary>
    public VCardParseError? Error { get; }

    /// <summary>解析成功。</summary>
    [MemberNotNullWhen(true, nameof(Document))]
    public bool Succeeded => Document is not null;

    internal static VCardParseResult Success(VCardDocument document) => new(document, null);

    internal static VCardParseResult Failure(VCardParseError error) => new(null, error);
}

/// <summary>
/// 一張 vCard 的逐行模型：版本與屬性的序列，每個屬性保留群組前綴、名稱、參數與值的原文。不可變；
/// 修改（<see cref="VCardContacts"/>、<see cref="VCardGroups"/>）傳回新的卡片，沒有修改的屬性逐字保留。
/// </summary>
/// <remarks>
/// <para>
/// 讀取接受 CRLF 或 LF 分行、以空白或 Tab 開頭的折行、2.1 的 Quoted-Printable 軟換行與字元集；檔案的編碼依 BOM，
/// 沒有 BOM 時是合法的 UTF-8 就是 UTF-8，否則是呼叫端指定的備用編碼。無法解碼的位元組成為 U+FFFD。
/// 沒有 <c>VERSION</c> 的卡片視為 3.0（輸出時補上）。
/// </para>
/// <para>
/// 輸出一律是 UTF-8（不含 BOM）、CRLF、<c>BEGIN:VCARD</c> 之後緊接 <c>VERSION</c>（維持原文的版本），每行最多 75 個位元組、
/// 不切開字元。沒有修改的屬性輸出讀到的那一行（只有折行的位置可能不同）；值以非 UTF-8 的 <c>CHARSET</c> 宣告、又不是
/// Quoted-Printable 的屬性，讀取時就改為不帶 <c>CHARSET</c> 的 UTF-8 文字，因為輸出不再是那個字元集。
/// </para>
/// </remarks>
public sealed class VCardDocument
{
    /// <summary>一張卡片的上限（位元組）。</summary>
    public const int MaxBytes = 1024 * 1024;

    private static readonly UTF8Encoding Utf8 = new(encoderShouldEmitUTF8Identifier: false);

    internal VCardDocument(VCardVersion version, IReadOnlyList<VCardProperty> properties)
    {
        Version = version;
        Properties = properties;
    }

    /// <summary>版本。</summary>
    public VCardVersion Version { get; }

    /// <summary>屬性，依原文的順序；不含 <c>BEGIN</c>、<c>END</c> 與 <c>VERSION</c>。</summary>
    public IReadOnlyList<VCardProperty> Properties { get; }

    /// <summary>可以保留式寫回（3.0 與 4.0）；2.1 的卡片只能讀取與原樣輸出。</summary>
    public bool SupportsWriteBack => Version is VCardVersion.Version30 or VCardVersion.Version40;

    /// <summary>解析恰好一張卡片的文字（例如 CardDAV 回應中的 <c>address-data</c>）。</summary>
    public static VCardParseResult Parse(string text)
    {
        ArgumentNullException.ThrowIfNull(text);
        return Utf8.GetByteCount(text) > MaxBytes ? VCardParseResult.Failure(VCardParseError.TooLarge) : Parse(Utf8.GetBytes(text), Encoding.UTF8);
    }

    /// <summary>解析恰好一張卡片的位元組（例如一個 CardDAV 資源的內容）。</summary>
    /// <param name="content">內容。</param>
    /// <param name="fallback">沒有 BOM、又不是合法的 UTF-8 時使用的編碼。</param>
    public static VCardParseResult Parse(ReadOnlySpan<byte> content, Encoding fallback)
    {
        ArgumentNullException.ThrowIfNull(fallback);
        if (content.Length > MaxBytes)
        {
            return VCardParseResult.Failure(VCardParseError.TooLarge);
        }

        IReadOnlyList<VCardParseResult> cards = ParseAll(content, fallback);
        return cards.Count switch
        {
            0 => VCardParseResult.Failure(VCardParseError.NoCard),
            1 => cards[0],
            _ => VCardParseResult.Failure(VCardParseError.MultipleCards),
        };
    }

    /// <summary>
    /// 解析檔案中的每張卡片，依檔案中的順序，每張各自成功或失敗（例如匯入的檔案）；沒有任何 <c>BEGIN:VCARD</c> 時是空的。
    /// 卡片之外的行略過。<see cref="MaxBytes"/> 是每張卡片的上限，不是整個檔案的。
    /// </summary>
    /// <param name="content">內容。</param>
    /// <param name="fallback">沒有 BOM、又不是合法的 UTF-8 時使用的編碼。</param>
    public static IReadOnlyList<VCardParseResult> ParseAll(ReadOnlySpan<byte> content, Encoding fallback)
    {
        ArgumentNullException.ThrowIfNull(fallback);
        (byte[] bytes, Encoding fileEncoding) = VCardSyntax.Prepare(content, fallback);
        List<byte[]> lines = VCardSyntax.LogicalLines(bytes);

        // 折行可能切開一個 UTF-8 字元的位元組，這時檔案在接回之前不是合法的 UTF-8；以接回後的每一行判斷
        if (!ReferenceEquals(fileEncoding, Encoding.UTF8) && lines.TrueForAll(line => System.Text.Unicode.Utf8.IsValid(line)))
        {
            fileEncoding = Encoding.UTF8;
        }

        var results = new List<VCardParseResult>();
        List<byte[]>? card = null;
        int size = 0;
        int nested = 0;
        bool malformed = false;
        foreach (byte[] line in lines)
        {
            if (card is null)
            {
                if (IsBoundary(line, "BEGIN"))
                {
                    card = [];
                    size = line.Length + 2;
                    nested = 0;
                    malformed = false;
                }

                continue;
            }

            size += line.Length + 2;
            if (IsBoundary(line, "BEGIN"))
            {
                nested++;
                malformed = true;
            }
            else if (IsBoundary(line, "END"))
            {
                if (nested > 0)
                {
                    nested--;
                }
                else
                {
                    results.Add(size > MaxBytes ? VCardParseResult.Failure(VCardParseError.TooLarge)
                        : malformed ? VCardParseResult.Failure(VCardParseError.Malformed)
                        : Build(card, fileEncoding));
                    card = null;
                }
            }
            else if (size <= MaxBytes)
            {
                card.Add(line);
            }
        }

        if (card is not null)
        {
            results.Add(VCardParseResult.Failure(size > MaxBytes ? VCardParseError.TooLarge : VCardParseError.Malformed));
        }

        return results;
    }

    /// <summary>輸出的文字（見類別的說明）。</summary>
    public string ToText()
    {
        var builder = new StringBuilder();
        VCardSyntax.AppendFolded(builder, "BEGIN:VCARD");
        VCardSyntax.AppendFolded(builder, "VERSION:" + VersionText(Version));
        foreach (VCardProperty property in Properties)
        {
            if (property.IsQuotedPrintable)
            {
                VCardSyntax.AppendQuotedPrintableFolded(builder, property.Line, property.ValueStart);
            }
            else
            {
                VCardSyntax.AppendFolded(builder, property.Line);
            }
        }

        VCardSyntax.AppendFolded(builder, "END:VCARD");
        return builder.ToString();
    }

    /// <summary>輸出的位元組：<see cref="ToText"/> 的 UTF-8（不含 BOM）。</summary>
    public byte[] ToBytes() => Utf8.GetBytes(ToText());

    public override string ToString() => ToText();

    internal static string VersionText(VCardVersion version) => version switch
    {
        VCardVersion.Version21 => "2.1",
        VCardVersion.Version40 => "4.0",
        _ => "3.0",
    };

    private static VCardParseResult Build(List<byte[]> lines, Encoding fileEncoding)
    {
        var properties = new List<VCardProperty>(lines.Count);
        VCardVersion? version = null;
        foreach (byte[] line in lines)
        {
            if (VCardProperty.Parse(line, fileEncoding) is not { } property)
            {
                return VCardParseResult.Failure(VCardParseError.Malformed);
            }

            if (!property.Is("VERSION"))
            {
                properties.Add(property);
                continue;
            }

            if (version is not null)
            {
                return VCardParseResult.Failure(VCardParseError.Malformed);
            }

            version = property.Value.Trim() switch
            {
                "2.1" => VCardVersion.Version21,
                "3.0" => VCardVersion.Version30,
                "4.0" => VCardVersion.Version40,
                _ => null,
            };
            if (version is null)
            {
                return VCardParseResult.Failure(VCardParseError.Malformed);
            }
        }

        return VCardParseResult.Success(new VCardDocument(version ?? VCardVersion.Version30, properties));
    }

    /// <summary>這一行是 <c>BEGIN:VCARD</c> 或 <c>END:VCARD</c>（名稱與值不分大小寫，值前後可以有空白）。</summary>
    private static bool IsBoundary(byte[] line, string name)
    {
        int colon = VCardSyntax.HeaderEnd(line);
        return colon > 0
            && Encoding.Latin1.GetString(line, 0, colon).Trim().Equals(name, StringComparison.OrdinalIgnoreCase)
            && Encoding.Latin1.GetString(line, colon + 1, line.Length - colon - 1).Trim().Equals("VCARD", StringComparison.OrdinalIgnoreCase);
    }
}
