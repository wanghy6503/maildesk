using System.Buffers;
using System.Text;
using System.Text.Json;

namespace MailDesk.Presentation.Compose.Editor;

/// <summary>
/// 下發給編輯器的一個命令。只能以靜態成員建立；參數在建立時檢查，編輯器仍會再依文件模型檢查一次，
/// 目前無法執行的命令（例如沒有引文時展開引文、純文字格式中的格式命令）以 <see cref="ComposeEditorStatus.Rejected"/> 結束。
/// </summary>
public sealed class ComposeEditorCommand
{
    private static readonly string[] Colors = ["c1", "c2", "c3", "c4", "c5", "c6", "c7", "c8", "c9", "c10"];
    private static readonly string[] FontSizes = ["small", "large", "huge"];
    private static readonly string[] Alignments = ["left", "center", "right"];

    private ComposeEditorCommand(string name, string? argumentsJson = null)
    {
        Name = name;
        ArgumentsJson = argumentsJson;
    }

    /// <summary>協定中的命令名稱。</summary>
    public string Name { get; }

    /// <summary>命令的參數（JSON 物件的文字）；沒有參數時為 <see langword="null"/>。</summary>
    public string? ArgumentsJson { get; }

    public static ComposeEditorCommand ToggleBold { get; } = new("toggleBold");

    public static ComposeEditorCommand ToggleItalic { get; } = new("toggleItalic");

    public static ComposeEditorCommand ToggleUnderline { get; } = new("toggleUnderline");

    public static ComposeEditorCommand ToggleStrike { get; } = new("toggleStrike");

    public static ComposeEditorCommand ToggleCode { get; } = new("toggleCode");

    public static ComposeEditorCommand ToggleBulletList { get; } = new("toggleBulletList");

    public static ComposeEditorCommand ToggleOrderedList { get; } = new("toggleOrderedList");

    public static ComposeEditorCommand ToggleBlockquote { get; } = new("toggleBlockquote");

    public static ComposeEditorCommand Indent { get; } = new("indent");

    public static ComposeEditorCommand Outdent { get; } = new("outdent");

    public static ComposeEditorCommand UnsetLink { get; } = new("unsetLink");

    /// <summary>移除選取範圍內的行內標記，並把段落的對齊與縮排還原為預設。</summary>
    public static ComposeEditorCommand ClearFormatting { get; } = new("clearFormatting");

    public static ComposeEditorCommand InsertHorizontalRule { get; } = new("insertHorizontalRule");

    public static ComposeEditorCommand RemoveSignature { get; } = new("removeSignature");

    public static ComposeEditorCommand ExpandQuote { get; } = new("expandQuote");

    public static ComposeEditorCommand CollapseQuote { get; } = new("collapseQuote");

    /// <summary>移除引文，連同轉寄標頭。</summary>
    public static ComposeEditorCommand RemoveQuote { get; } = new("removeQuote");

    /// <summary>把引文轉為一般的可編輯區塊；送出前先經使用者確認（格式可能改變）。</summary>
    public static ComposeEditorCommand MakeQuoteEditable { get; } = new("makeQuoteEditable");

    public static ComposeEditorCommand NextVariable { get; } = new("nextVariable");

    public static ComposeEditorCommand PreviousVariable { get; } = new("previousVariable");

    public static ComposeEditorCommand Undo { get; } = new("undo");

    public static ComposeEditorCommand Redo { get; } = new("redo");

    /// <summary>改為純文字格式；送出前先經使用者確認（格式與圖片會遺失）。執行後 <see cref="IComposeEditor.Format"/> 變為純文字。</summary>
    public static ComposeEditorCommand ConvertToPlain { get; } = new("convertToPlain");

    /// <summary>改為 HTML 格式，每一行成為一個段落。執行後 <see cref="IComposeEditor.Format"/> 變為 HTML。</summary>
    public static ComposeEditorCommand ConvertToHtml { get; } = new("convertToHtml");

    /// <summary>設定或移除文字色彩。</summary>
    /// <param name="color">固定色盤的代號 <c>c1</c> ～ <c>c10</c>；<see langword="null"/> 表示移除。</param>
    /// <exception cref="ArgumentException">不是色盤的代號。</exception>
    public static ComposeEditorCommand SetColor(string? color)
    {
        if (color is not null && !Colors.Contains(color, StringComparer.Ordinal))
        {
            throw new ArgumentException("A color is one of the palette names c1 to c10, or null.", nameof(color));
        }

        return new("setColor", Arguments(writer => WriteNullableString(writer, "color", color)));
    }

    /// <summary>設定字級。</summary>
    /// <param name="size"><c>small</c>、<c>large</c>、<c>huge</c>；<see langword="null"/> 表示標準字級。</param>
    /// <exception cref="ArgumentException">不是允許的字級。</exception>
    public static ComposeEditorCommand SetFontSize(string? size)
    {
        if (size is not null && !FontSizes.Contains(size, StringComparer.Ordinal))
        {
            throw new ArgumentException("A font size is small, large, huge, or null for the standard size.", nameof(size));
        }

        return new("setFontSize", Arguments(writer => WriteNullableString(writer, "size", size)));
    }

    /// <summary>設定段落對齊。</summary>
    /// <param name="align"><c>left</c>、<c>center</c> 或 <c>right</c>。</param>
    /// <exception cref="ArgumentException">不是允許的對齊。</exception>
    public static ComposeEditorCommand SetAlign(string align)
    {
        if (align is null || !Alignments.Contains(align, StringComparer.Ordinal))
        {
            throw new ArgumentException("An alignment is left, center or right.", nameof(align));
        }

        return new("setAlign", Arguments(writer => writer.WriteString("align", align)));
    }

    /// <summary>把選取的文字設為連結；沒有選取時以網址為文字插入。</summary>
    /// <param name="href">只允許 <c>http:</c>、<c>https:</c> 與 <c>mailto:</c>。</param>
    /// <exception cref="ArgumentException">網址是空的、太長、含控制字元，或不是允許的協定。</exception>
    public static ComposeEditorCommand SetLink(string href)
    {
        if (string.IsNullOrWhiteSpace(href)
            || href.Length > 8000
            || href.Any(char.IsControl)
            || !(href.TrimStart().StartsWith("http://", StringComparison.OrdinalIgnoreCase)
                || href.TrimStart().StartsWith("https://", StringComparison.OrdinalIgnoreCase)
                || href.TrimStart().StartsWith("mailto:", StringComparison.OrdinalIgnoreCase)))
        {
            throw new ArgumentException("A link is an http:, https: or mailto: address without control characters.", nameof(href));
        }

        return new("setLink", Arguments(writer => writer.WriteString("href", href)));
    }

    /// <summary>在游標處插入內嵌圖片。顯示來源以 <see cref="IComposeEditor.SetImageSources"/> 提供。</summary>
    /// <param name="contentId">內嵌附件的 Content-ID（不含角括號）。</param>
    /// <param name="alt">替代文字。</param>
    /// <param name="width">寬度（像素）；不知道時為 <see langword="null"/>。</param>
    /// <param name="height">高度（像素）；不知道時為 <see langword="null"/>。</param>
    /// <exception cref="ArgumentException">Content-ID 不合法、替代文字太長，或寬高不是正整數。</exception>
    public static ComposeEditorCommand InsertImage(string contentId, string alt, int? width, int? height)
    {
        ComposeEditorImage.ThrowIfInvalidContentId(contentId, nameof(contentId));
        ArgumentNullException.ThrowIfNull(alt);
        if (alt.Length > 1000)
        {
            throw new ArgumentException("The alternative text is at most 1000 characters.", nameof(alt));
        }

        ThrowIfInvalidDimension(width, nameof(width));
        ThrowIfInvalidDimension(height, nameof(height));
        return new("insertImage", Arguments(writer =>
        {
            writer.WriteString("cid", contentId);
            writer.WriteString("alt", alt);
            WriteNullableNumber(writer, "width", width);
            WriteNullableNumber(writer, "height", height);
        }));
    }

    /// <summary>取代既有的簽名；沒有簽名時插在轉寄標頭或引文之前，都沒有時插在文件最後。</summary>
    /// <param name="id">簽名識別碼的十進位表示；臨時簽名為空字串。</param>
    /// <param name="html">由本編輯器產生的簽名 HTML。</param>
    /// <param name="text">簽名的純文字。</param>
    /// <exception cref="ArgumentException">識別碼不是十進位整數或空字串。</exception>
    public static ComposeEditorCommand SetSignature(string id, string html, string text)
    {
        ArgumentNullException.ThrowIfNull(id);
        ArgumentNullException.ThrowIfNull(html);
        ArgumentNullException.ThrowIfNull(text);
        if (id.Length > 19 || !id.All(char.IsAsciiDigit) || (id.Length > 1 && id[0] == '0'))
        {
            throw new ArgumentException("A signature id is a decimal number without leading zeros, or empty for a temporary signature.", nameof(id));
        }

        return new("setSignature", Arguments(writer =>
        {
            writer.WriteString("id", id);
            writer.WriteString("html", html);
            writer.WriteString("text", text);
        }));
    }

    /// <summary>以範本取代簽名、轉寄標頭與引文以外的所有內容。</summary>
    /// <param name="contentJson">區塊節點的 JSON 陣列；不得含具型別的區塊節點（編輯器會檢查）。</param>
    /// <exception cref="ArgumentException">不是 JSON 陣列。</exception>
    public static ComposeEditorCommand ApplyTemplate(string contentJson)
    {
        string content = ComposeEditorProtocol.ValidateJson(contentJson, JsonValueKind.Array, nameof(contentJson));
        return new("applyTemplate", Arguments(writer =>
        {
            writer.WritePropertyName("content");
            writer.WriteRawValue(content, skipInputValidation: true);
        }));
    }

    /// <summary>
    /// 以純文字取代一個讀出的範圍（<see cref="IComposeEditor.RequestSelectionAsync"/>）。範圍內的文字在讀出之後被改動過、
    /// 範圍已作廢（文件被取代、已經取代過一次），或範圍內的文字不等於 <paramref name="expected"/> 時，編輯器不取代並以
    /// <see cref="ComposeEditorStatus.Rejected"/> 結束；只有範圍之外的編輯時照常取代（範圍隨之移動）。
    /// 每一行成為一個段落；取代是編輯器中一個獨立的復原步驟。
    /// </summary>
    /// <param name="rangeId">讀出時的 <see cref="ComposeEditorTextRange.RangeId"/>。</param>
    /// <param name="expected">讀出時的 <see cref="ComposeEditorTextRange.Text"/>。</param>
    /// <param name="text">新的文字；不得是空的，只能有換行（LF）與 Tab 這兩種控制字元，最多 <see cref="MaxTextLength"/> 個字元。</param>
    /// <exception cref="ArgumentException">範圍識別不合法、文字是空的、太長或含有其他控制字元。</exception>
    public static ComposeEditorCommand ReplaceRange(string rangeId, string expected, string text)
    {
        if (!ComposeEditorProtocol.IsRequestId(rangeId))
        {
            throw new ArgumentException("A range id is 1 to 64 letters, digits or hyphens.", nameof(rangeId));
        }

        ArgumentNullException.ThrowIfNull(expected);
        if (expected.Length > MaxTextLength)
        {
            throw new ArgumentException($"The expected text is at most {MaxTextLength} characters.", nameof(expected));
        }

        ThrowIfInvalidText(text, nameof(text));
        return new("replaceRange", Arguments(writer =>
        {
            writer.WriteString("range", rangeId);
            writer.WriteString("expected", expected);
            writer.WriteString("text", text);
        }));
    }

    /// <summary>在游標（選取的結尾）插入純文字，不取代選取的內容；每一行成為一個段落，是編輯器中一個獨立的復原步驟。</summary>
    /// <param name="text">文字；規則同 <see cref="ReplaceRange"/>。</param>
    /// <exception cref="ArgumentException">文字是空的、太長或含有其他控制字元。</exception>
    public static ComposeEditorCommand InsertText(string text)
    {
        ThrowIfInvalidText(text, nameof(text));
        return new("insertText", Arguments(writer => writer.WriteString("text", text)));
    }

    /// <summary><see cref="ReplaceRange"/> 與 <see cref="InsertText"/> 的文字的字元數上限。</summary>
    public const int MaxTextLength = 1_000_000;

    /// <summary>文字可以交給 <see cref="ReplaceRange"/> 與 <see cref="InsertText"/>：不是空的、不超過上限、只有換行與 Tab 這兩種控制字元。</summary>
    public static bool IsValidText(string? text) =>
        !string.IsNullOrEmpty(text) && text.Length <= MaxTextLength && !text.Any(c => (c < ' ' && c is not '\n' and not '\t') || c == '\u007f');

    public override string ToString() => Name;

    private static void ThrowIfInvalidText(string text, string name)
    {
        ArgumentNullException.ThrowIfNull(text, name);
        if (!IsValidText(text))
        {
            throw new ArgumentException("The text must not be empty, at most 1,000,000 characters, and without control characters other than line feeds and tabs.", name);
        }
    }

    private static void ThrowIfInvalidDimension(int? value, string name)
    {
        if (value is <= 0 or > 100_000)
        {
            throw new ArgumentException("A dimension is a positive number of pixels, or null when unknown.", name);
        }
    }

    private static void WriteNullableString(Utf8JsonWriter writer, string name, string? value)
    {
        if (value is null)
        {
            writer.WriteNull(name);
        }
        else
        {
            writer.WriteString(name, value);
        }
    }

    private static void WriteNullableNumber(Utf8JsonWriter writer, string name, int? value)
    {
        if (value is { } number)
        {
            writer.WriteNumber(name, number);
        }
        else
        {
            writer.WriteNull(name);
        }
    }

    private static string Arguments(Action<Utf8JsonWriter> write)
    {
        var buffer = new ArrayBufferWriter<byte>();
        using (var writer = new Utf8JsonWriter(buffer, ComposeEditorProtocol.WriterOptions))
        {
            writer.WriteStartObject();
            write(writer);
            writer.WriteEndObject();
        }

        return Encoding.UTF8.GetString(buffer.WrittenSpan);
    }
}
