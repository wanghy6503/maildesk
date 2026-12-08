namespace MailDesk.Desktop.Performance;

/// <summary>
/// 量測期間正在進行的事情的標籤，停頓記錄下來時一併寫出，用來判斷停頓發生在哪個情境。
/// 標籤由量測工具經控制通道設定，只允許英數字、連字號、底線與句點，長度有上限，
/// 因此不可能帶進郵件內容、位址或檔名。沒有設定時是 <see cref="Unlabelled"/>。
/// </summary>
internal static class UiActivity
{
    public const string Unlabelled = "unlabelled";

    private const int MaxLength = 40;

    private static string _current = Unlabelled;

    public static string Current => Volatile.Read(ref _current);

    /// <summary>設定標籤並回傳清理後實際採用的值；清理後是空的時候回到 <see cref="Unlabelled"/>。</summary>
    public static string Set(string? label)
    {
        string cleaned = Clean(label);
        Volatile.Write(ref _current, cleaned);
        return cleaned;
    }

    private static string Clean(string? label)
    {
        if (string.IsNullOrWhiteSpace(label))
        {
            return Unlabelled;
        }

        Span<char> buffer = stackalloc char[MaxLength];
        int length = 0;
        foreach (char character in label.Trim())
        {
            if (length == MaxLength)
            {
                break;
            }

            if (char.IsAsciiLetterOrDigit(character) || character is '-' or '_' or '.')
            {
                buffer[length++] = character;
            }
        }

        return length == 0 ? Unlabelled : new string(buffer[..length]);
    }
}
