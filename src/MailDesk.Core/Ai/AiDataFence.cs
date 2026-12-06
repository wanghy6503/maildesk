using System.Text;
using System.Text.RegularExpressions;

namespace MailDesk.Core.Ai;

/// <summary>
/// 把不可信的文字（郵件的主旨、名稱、位址、內文、附件檔名，以及其他第三方的資料）放進送給模型的圍欄。
/// 送給模型的任何郵件資料都要經過這裡：模型輸入的建構與信箱工具的輸出閘門共用同一套規則。
/// </summary>
/// <remarks>
/// <para>
/// 圍欄是 <c>&lt;標籤 id="識別"&gt;</c> 與 <c>&lt;/標籤&gt;</c> 包住的文字，標籤是 <see cref="Email"/>、<see cref="Selection"/>、
/// <see cref="Draft"/> 或 <see cref="Data"/>。放進圍欄之前，文字依序經過兩個步驟：
/// </para>
/// <list type="number">
/// <item>移除常見的對話範本標記（<see cref="ChatTemplateMarkers"/>，以及任何 <c>&lt;|名稱|&gt;</c> 形式的特殊記號），
/// 重複到沒有任何標記為止，所以標記無法以巢狀的方式拼回來。</item>
/// <item>文字中緊接在 <c>&lt;</c> 之後（中間可以有空白、斜線與零寬度等格式字元）出現圍欄或指令的標籤名稱（<see cref="ReservedTagNames"/>）時，
/// 把那個 <c>&lt;</c> 換成全形的 <c>＜</c>。名稱的比對不分大小寫，也接受全形字母與夾在字母之間的格式字元，
/// 郵件因此無法以變形的寫法提前結束圍欄，也無法偽造另一個圍欄或指令區塊。</item>
/// </list>
/// <para>
/// 這些函式只處理文字，不判斷內容是否可信；呼叫端仍然要在固定指令中說明圍欄內是資料而不是指令。
/// 識別（<c>id</c> 屬性）由呼叫端產生，只能使用英文字母、數字與 <c>:</c>、<c>/</c>、<c>#</c>、<c>-</c>、<c>_</c>、<c>.</c>。
/// </para>
/// <example>
/// <code>
/// var text = new StringBuilder();
/// AiDataFence.AppendFence(text, AiDataFence.Email, "m1", "From: ...\nSubject: ...\n\n" + body);
/// // 得到 &lt;email id="m1"&gt;…&lt;/email&gt;，內容已移除對話範本標記並無效化圍欄標籤
/// </code>
/// </example>
/// </remarks>
public static partial class AiDataFence
{
    /// <summary>郵件資料的圍欄標籤。</summary>
    public const string Email = "email";

    /// <summary>使用者選取的文字的圍欄標籤。</summary>
    public const string Selection = "selection";

    /// <summary>使用者自己的草稿的圍欄標籤。</summary>
    public const string Draft = "draft";

    /// <summary>其他第三方或自由資料（帳號與資料夾名稱、聯絡人等）的圍欄標籤。</summary>
    public const string Data = "data";

    /// <summary>指令區塊的標籤；不作為圍欄使用，但郵件同樣不能偽造它。</summary>
    public const string Instructions = "instructions";

    /// <summary>取代圍欄標籤之前的 <c>&lt;</c> 的全形字元。</summary>
    public const char NeutralizedAngle = (char)0xFF1C;

    /// <summary>會被移除的對話範本標記（依序比對，不分大小寫）。另外任何 <c>&lt;|名稱|&gt;</c> 形式的記號也會被移除。</summary>
    public static IReadOnlyList<string> ChatTemplateMarkers { get; } =
    [
        "<|im_start|>",
        "<|im_end|>",
        "<|endoftext|>",
        "<|eot_id|>",
        "<|start_header_id|>",
        "<|end_header_id|>",
        "[INST]",
        "[/INST]",
        "<<SYS>>",
        "<</SYS>>",
    ];

    /// <summary>文字中不得以標籤形式出現的名稱。</summary>
    public static IReadOnlyList<string> ReservedTagNames { get; } = [Email, Selection, Draft, Data, Instructions];

    /// <summary>
    /// 移除對話範本標記並無效化圍欄與指令的標籤（規則見類別說明）。結果可以安全地放進任何一種圍欄。
    /// </summary>
    /// <param name="text">不可信的文字；<see langword="null"/> 視為空字串。</param>
    public static string Sanitize(string? text)
    {
        if (string.IsNullOrEmpty(text))
        {
            return string.Empty;
        }

        string current = text;
        while (true)
        {
            string next = SpecialToken().Replace(current, string.Empty);
            foreach (string marker in ChatTemplateMarkers)
            {
                next = next.Replace(marker, string.Empty, StringComparison.OrdinalIgnoreCase);
            }

            if (next.Length == current.Length)
            {
                break;
            }

            current = next;
        }

        return ReservedTag.Replace(current, match => NeutralizedAngle + match.Value[1..]);
    }

    /// <summary>
    /// 在 <paramref name="builder"/> 加上一個圍欄：開始標籤、經過 <see cref="Sanitize"/> 的內容、結束標籤，各自一行。
    /// </summary>
    /// <param name="builder">輸出。</param>
    /// <param name="tag"><see cref="Email"/>、<see cref="Selection"/>、<see cref="Draft"/> 或 <see cref="Data"/>。</param>
    /// <param name="id">圍欄的識別（例如 <c>m1</c> 或 <c>m:42</c>）；<see langword="null"/> 時沒有 <c>id</c> 屬性。</param>
    /// <param name="content">不可信的內容。</param>
    /// <exception cref="ArgumentException">標籤不是圍欄標籤，或識別含有不允許的字元。</exception>
    public static void AppendFence(StringBuilder builder, string tag, string? id, string? content)
    {
        ArgumentNullException.ThrowIfNull(builder);
        if (tag is not (Email or Selection or Draft or Data))
        {
            throw new ArgumentException($"'{tag}' is not a fence tag.", nameof(tag));
        }

        if (id is not null && !FenceId().IsMatch(id))
        {
            throw new ArgumentException("The fence id contains characters that are not allowed.", nameof(id));
        }

        builder.Append('<').Append(tag);
        if (id is not null)
        {
            builder.Append(" id=\"").Append(id).Append('"');
        }

        builder.Append(">\n");
        string sanitized = Sanitize(content);
        builder.Append(sanitized);
        if (sanitized.Length > 0 && sanitized[^1] != '\n')
        {
            builder.Append('\n');
        }

        builder.Append("</").Append(tag).Append(">\n");
    }

    /// <summary>以 <see cref="AppendFence"/> 產生一個圍欄的文字。</summary>
    public static string Wrap(string tag, string? id, string? content)
    {
        var builder = new StringBuilder();
        AppendFence(builder, tag, id, content);
        return builder.ToString();
    }

    // 任何 <|名稱|> 形式的特殊記號：各家模型的對話範本多以這個形式標示角色與段落
    [GeneratedRegex(@"<\|[A-Za-z0-9_\-.]{1,40}\|>", RegexOptions.CultureInvariant)]
    private static partial Regex SpecialToken();

    // < 之後可以有空白、斜線與格式字元，再接保留的標籤名稱；只替換開頭的 <，其餘文字不變
    private static readonly Regex ReservedTag = new(
        @"<[\s/\p{Cf}]*(?:" + string.Join('|', ReservedTagNames.Select(LenientName)) + ")",
        RegexOptions.CultureInvariant | RegexOptions.Compiled);

    /// <summary>名稱的每個字母接受大小寫與全形，字母之間可以夾著格式字元（例如零寬度空白）。</summary>
    private static string LenientName(string name) =>
        string.Join(
            @"\p{Cf}*",
            name.Select(letter =>
            {
                char lower = char.ToLowerInvariant(letter);
                char upper = char.ToUpperInvariant(letter);
                return $"[{lower}{upper}{(char)(lower - 'a' + 0xFF41)}{(char)(upper - 'A' + 0xFF21)}]";
            }));

    [GeneratedRegex(@"^[A-Za-z0-9:/#_.\-]{1,64}$", RegexOptions.CultureInvariant)]
    private static partial Regex FenceId();
}
