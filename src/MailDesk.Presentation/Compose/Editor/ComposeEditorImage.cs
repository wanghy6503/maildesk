namespace MailDesk.Presentation.Compose.Editor;

/// <summary>
/// 一張內嵌圖片的內容，由主機以編輯器專用的虛擬主機提供給編輯器顯示。來源是檔案（例如內容檔案區中的附件）或記憶體中的位元組。
/// 提供時才讀取檔案並依內容判斷格式，只接受 PNG、GIF、JPEG 與 WebP；其他內容（包含讀取失敗）一律不提供。
/// </summary>
public sealed class ComposeEditorImage
{
    private ComposeEditorImage(string? path, ReadOnlyMemory<byte> bytes)
    {
        FilePath = path;
        Bytes = bytes;
    }

    /// <summary>圖片檔的完整路徑；來源是位元組時為 <see langword="null"/>。</summary>
    public string? FilePath { get; }

    /// <summary>圖片的位元組；來源是檔案時是空的。</summary>
    public ReadOnlyMemory<byte> Bytes { get; }

    /// <param name="path">圖片檔的完整路徑。提供時才讀取，不存在或無法讀取時不提供。</param>
    /// <exception cref="ArgumentException">路徑是空的或不是完整路徑。</exception>
    public static ComposeEditorImage FromFile(string path)
    {
        ArgumentException.ThrowIfNullOrEmpty(path);
        if (!Path.IsPathFullyQualified(path))
        {
            throw new ArgumentException("The image path must be fully qualified.", nameof(path));
        }

        return new ComposeEditorImage(path, ReadOnlyMemory<byte>.Empty);
    }

    /// <param name="bytes">圖片的位元組；呼叫端之後不得修改。</param>
    public static ComposeEditorImage FromBytes(ReadOnlyMemory<byte> bytes) => new(null, bytes);

    /// <summary>依檔頭判斷圖片格式。</summary>
    /// <returns><c>image/png</c>、<c>image/gif</c>、<c>image/jpeg</c> 或 <c>image/webp</c>；其他內容為 <see langword="null"/>。</returns>
    public static string? SniffMimeType(ReadOnlySpan<byte> content)
    {
        if (content.StartsWith((ReadOnlySpan<byte>)[0x89, 0x50, 0x4E, 0x47, 0x0D, 0x0A, 0x1A, 0x0A]))
        {
            return "image/png";
        }

        if (content.StartsWith("GIF87a"u8) || content.StartsWith("GIF89a"u8))
        {
            return "image/gif";
        }

        if (content.StartsWith((ReadOnlySpan<byte>)[0xFF, 0xD8, 0xFF]))
        {
            return "image/jpeg";
        }

        if (content.Length >= 12 && content.StartsWith("RIFF"u8) && content[8..12].SequenceEqual("WEBP"u8))
        {
            return "image/webp";
        }

        return null;
    }

    /// <summary>Content-ID 的規則與編輯器相同：1 ～ 255 個字元，不含空白、角括號、引號與反斜線。</summary>
    public static bool IsValidContentId(string? contentId) =>
        contentId is { Length: >= 1 and <= 255 } && !contentId.Any(character => char.IsWhiteSpace(character) || character is '<' or '>' or '"' or '\'' or '\\');

    internal static void ThrowIfInvalidContentId(string? contentId, string parameterName)
    {
        if (!IsValidContentId(contentId))
        {
            throw new ArgumentException("A content id is 1 to 255 characters without whitespace, angle brackets, quotes or backslashes.", parameterName);
        }
    }
}
