using System.Globalization;
using System.Text;

namespace MailDesk.Core.Reading;

/// <summary>
/// 附件檔名的規則：顯示用的淨化、寫到磁碟的淨化、同名時的編號，以及依副檔名判斷的危險類型。
/// 郵件中的檔名完全不可信：它可以含路徑、控制字元、雙向格式字元，或是會讓系統另作他用的保留名稱。
/// </summary>
public static class AttachmentFileNames
{
    /// <summary>寫到磁碟的檔名長度上限（UTF-16 字元）；截斷時保留副檔名。</summary>
    public const int MaxLength = 200;

    /// <summary>Windows 的保留裝置名稱；主檔名是它們時在前面加上底線。</summary>
    private static readonly string[] ReservedNames =
    [
        "CON", "PRN", "AUX", "NUL",
        "COM0", "COM1", "COM2", "COM3", "COM4", "COM5", "COM6", "COM7", "COM8", "COM9",
        "LPT0", "LPT1", "LPT2", "LPT3", "LPT4", "LPT5", "LPT6", "LPT7", "LPT8", "LPT9",
    ];

    private static readonly char[] ReplacedCharacters = ['<', '>', ':', '"', '/', '\\', '|', '?', '*'];

    /// <summary>
    /// 顯示用的檔名：移除控制字元與雙向格式字元（它們可以讓顯示的副檔名與實際的不同），其餘原樣保留。
    /// 不做路徑與保留名稱的處理：那是寫到磁碟時才需要的。
    /// </summary>
    public static string ForDisplay(string? fileName)
    {
        if (string.IsNullOrEmpty(fileName))
        {
            return string.Empty;
        }

        var text = new StringBuilder(fileName.Length);
        foreach (char character in fileName)
        {
            if (!IsRemovedCharacter(character))
            {
                text.Append(character);
            }
        }

        return text.ToString().Trim();
    }

    /// <summary>
    /// 寫到磁碟的檔名：只取路徑的最後一段、移除控制字元與雙向格式字元、把不能用於檔名的字元換成底線、
    /// 去掉結尾的點與空白、以 Unicode NFC 正規化、保留裝置名稱前面加底線，再截斷到長度上限（保留副檔名）。
    /// 結果一定是非空、不含路徑分隔字元的單一檔名。
    /// </summary>
    /// <param name="fileName">郵件中的檔名；沒有時傳入 <see langword="null"/>。</param>
    /// <param name="fallbackName">檔名是空的或只剩點時使用的名稱（已在地化，例如「附件.pdf」）。</param>
    /// <exception cref="ArgumentException"><paramref name="fallbackName"/> 本身淨化後是空的。</exception>
    public static string ForDisk(string? fileName, string fallbackName)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(fallbackName);
        string sanitized = Sanitize(fileName);
        if (sanitized.Length == 0)
        {
            sanitized = Sanitize(fallbackName);
            if (sanitized.Length == 0)
            {
                throw new ArgumentException("The fallback name is empty once sanitized.", nameof(fallbackName));
            }
        }

        return Truncate(sanitized);
    }

    /// <summary>
    /// 沒有檔名的附件的預設名稱：<paramref name="baseName"/> 加上依型別決定的副檔名。
    /// </summary>
    /// <param name="baseName">已在地化的名稱，例如「附件」。</param>
    /// <param name="contentType">宣告的型別；沒有時傳入 <see langword="null"/>。</param>
    public static string DefaultName(string baseName, string? contentType)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(baseName);
        string mediaType = (contentType ?? string.Empty).Split(';', 2)[0].Trim().ToLowerInvariant();
        string extension = MediaTypeExtensions.ByMediaType.TryGetValue(mediaType, out string? known) ? known : MediaTypeExtensions.Fallback;
        return baseName + extension;
    }

    /// <summary>
    /// 目的地已有同名檔案時在主檔名之後加上「 (2)」「 (3)」…，直到 <paramref name="exists"/> 說不存在為止；
    /// 不覆寫任何檔案。長度仍然不超過上限。
    /// </summary>
    /// <param name="fileName">已經過 <see cref="ForDisk"/> 的檔名。</param>
    /// <param name="exists">檔名是否已存在於目的地。</param>
    public static string Unique(string fileName, Func<string, bool> exists)
    {
        ArgumentException.ThrowIfNullOrEmpty(fileName);
        ArgumentNullException.ThrowIfNull(exists);
        if (!exists(fileName))
        {
            return fileName;
        }

        (string stem, string extension) = SplitExtension(fileName);
        for (int number = 2; ; number++)
        {
            string suffix = string.Create(CultureInfo.InvariantCulture, $" ({number})");
            int keep = Math.Max(0, MaxLength - extension.Length - suffix.Length);
            string candidate = (stem.Length <= keep ? stem : stem[..keep]) + suffix + extension;
            if (!exists(candidate))
            {
                return candidate;
            }
        }
    }

    /// <summary>
    /// 副檔名是危險類型（系統依副檔名決定如何開啟）：開啟前一律確認，確認畫面顯示 <see cref="ActualExtension"/>。
    /// </summary>
    /// <param name="fileName">檔名（顯示用或磁碟用皆可）。</param>
    public static bool IsDangerous(string? fileName) => DangerousFileTypes.Extensions.Contains(ActualExtension(fileName));

    /// <summary>
    /// 真正的副檔名（小寫、含點）：最後一個點之後的部分，已去掉控制字元與雙向格式字元。沒有副檔名時是空字串。
    /// </summary>
    public static string ActualExtension(string? fileName)
    {
        string clean = ForDisplay(fileName).TrimEnd('.', ' ');
        int dot = clean.LastIndexOf('.');
        return dot < 0 ? string.Empty : clean[dot..].ToLowerInvariant();
    }

    private static string Sanitize(string? fileName)
    {
        if (string.IsNullOrEmpty(fileName))
        {
            return string.Empty;
        }

        // 只取最後一段：郵件宣告的「檔名」可以是 ../../evil 這樣的路徑
        string lastSegment = fileName;
        int separator = lastSegment.LastIndexOfAny(['/', '\\']);
        if (separator >= 0)
        {
            lastSegment = lastSegment[(separator + 1)..];
        }

        var text = new StringBuilder(lastSegment.Length);
        foreach (char character in lastSegment)
        {
            if (IsRemovedCharacter(character))
            {
                continue;
            }

            text.Append(Array.IndexOf(ReplacedCharacters, character) >= 0 ? '_' : character);
        }

        string trimmed = text.ToString().Trim().TrimEnd('.', ' ');
        return trimmed.Length == 0 ? string.Empty : Reserve(trimmed.Normalize(NormalizationForm.FormC));
    }

    /// <summary>主檔名（第一個點之前，不分大小寫）是保留裝置名稱時前面加底線。</summary>
    private static string Reserve(string fileName)
    {
        int dot = fileName.IndexOf('.', StringComparison.Ordinal);
        string stem = dot < 0 ? fileName : fileName[..dot];
        return ReservedNames.Contains(stem, StringComparer.OrdinalIgnoreCase) ? "_" + fileName : fileName;
    }

    /// <summary>截斷到長度上限，優先保留副檔名。</summary>
    private static string Truncate(string fileName)
    {
        if (fileName.Length <= MaxLength)
        {
            return fileName;
        }

        (string stem, string extension) = SplitExtension(fileName);

        // 副檔名本身就超過上限時沒有可以保留的副檔名，整個名稱直接截斷
        return extension.Length >= MaxLength ? fileName[..MaxLength] : stem[..(MaxLength - extension.Length)] + extension;
    }

    /// <summary>主檔名與副檔名（最後一個點之後；沒有副檔名或以點開頭時副檔名是空的）。</summary>
    private static (string Stem, string Extension) SplitExtension(string fileName)
    {
        int dot = fileName.LastIndexOf('.');
        return dot <= 0 ? (fileName, string.Empty) : (fileName[..dot], fileName[dot..]);
    }

    /// <summary>控制字元與雙向格式字元：它們可以讓顯示的檔名與實際的內容不同。</summary>
    private static bool IsRemovedCharacter(char character) =>
        character <= '\u001F'
        || character == '\u007F'
        || character is '\u200E' or '\u200F'
        || character is >= '\u202A' and <= '\u202E'
        || character is >= '\u2066' and <= '\u2069';
}
