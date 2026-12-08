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
    /// 讀取組件中繼資料裡的更新來源。沒有設定或只有空白時為 <see langword="null"/>。
    /// </summary>
    public static string? Read(Assembly assembly)
    {
        ArgumentNullException.ThrowIfNull(assembly);
        string? value = assembly
            .GetCustomAttributes<AssemblyMetadataAttribute>()
            .FirstOrDefault(attribute => string.Equals(attribute.Key, MetadataKey, StringComparison.Ordinal))
            ?.Value;
        return string.IsNullOrWhiteSpace(value) ? null : value.Trim();
    }

    /// <summary>這個應用程式的更新來源。</summary>
    public static string? ForCurrentApplication() => Read(typeof(UpdateFeed).Assembly);
}
