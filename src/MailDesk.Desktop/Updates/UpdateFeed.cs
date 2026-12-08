using System.IO;
using System.Reflection;

namespace MailDesk.Desktop.Updates;

/// <summary>
/// 更新來源的位置。發行時由封裝指令稿以建置屬性寫進組件的中繼資料；
/// 開發建置沒有這個中繼資料，更新功能因此不出現，也不會對外連線。
/// </summary>
public static class UpdateFeed
{
    /// <summary>中繼資料的鍵，與建置屬性同名。</summary>
    public const string MetadataKey = "MailDeskUpdateFeed";

    /// <summary>
    /// 讀取組件中繼資料裡的更新來源。沒有設定、只有空白或不是可接受的來源時為 <see langword="null"/>。
    /// </summary>
    public static string? Read(Assembly assembly)
    {
        ArgumentNullException.ThrowIfNull(assembly);
        return Accept(assembly
            .GetCustomAttributes<AssemblyMetadataAttribute>()
            .FirstOrDefault(attribute => string.Equals(attribute.Key, MetadataKey, StringComparison.Ordinal))
            ?.Value);
    }

    /// <summary>
    /// 只接受 https 網址與絕對路徑的目錄（本機或分享資料夾），其餘視同沒有設定，更新功能因此關閉。
    /// 更新套件只以同一個來源提供的雜湊驗證，沒有另外的簽章：明文 http 或其他配置的來源可以在傳輸途中被換掉。
    /// 發行指令稿已經拒絕這些值，這裡再擋一次，避免以其他方式建置的發行物從不安全的來源更新。
    /// </summary>
    public static string? Accept(string? value)
    {
        if (string.IsNullOrWhiteSpace(value))
        {
            return null;
        }

        string feed = value.Trim();
        if (Uri.TryCreate(feed, UriKind.Absolute, out Uri? uri) && uri.Scheme == Uri.UriSchemeHttps)
        {
            return feed;
        }

        // 磁碟機代號只有一個字母；兩個字母以上接冒號的是網址配置（例如 file:、http:），不是目錄
        bool hasScheme = feed.IndexOf(':', StringComparison.Ordinal) > 1;
        return Path.IsPathFullyQualified(feed) && !hasScheme ? feed : null;
    }

    /// <summary>這個應用程式的更新來源。</summary>
    public static string? ForCurrentApplication() => Read(typeof(UpdateFeed).Assembly);
}
