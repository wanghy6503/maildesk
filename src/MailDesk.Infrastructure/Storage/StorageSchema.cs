using System.Reflection;

namespace MailDesk.Infrastructure.Storage;

/// <summary>一個 schema 移轉：版本號與要執行的 SQL。</summary>
/// <param name="Version">套用之後資料庫的版本，從 1 開始連續編號。</param>
/// <param name="Name">檔名中版本號之後的說明。</param>
/// <param name="Sql">一個或多個以分號結尾的 SQL 敘述。</param>
public sealed record Migration(int Version, string Name, string Sql);

/// <summary>
/// 郵件資料庫的 schema。移轉指令稿以內嵌資源隨組件發布，檔名是「四位數版本號_說明.sql」；
/// 依版本順序套用即得到最新的 schema。指令稿一經發布不再修改，schema 的變更一律新增下一個版本。
/// </summary>
public static class StorageSchema
{
    private const string ResourcePrefix = "MailDesk.Storage.Migrations.";

    private static readonly Lazy<IReadOnlyList<Migration>> LazyMigrations = new(Load);

    /// <summary>依版本排列的所有移轉。</summary>
    public static IReadOnlyList<Migration> Migrations => LazyMigrations.Value;

    /// <summary>這個版本的應用程式支援的最新 schema 版本。</summary>
    public static int LatestVersion => Migrations[^1].Version;

    private static IReadOnlyList<Migration> Load()
    {
        Assembly assembly = typeof(StorageSchema).Assembly;
        var migrations = new List<Migration>();
        foreach (string resource in assembly.GetManifestResourceNames())
        {
            if (!resource.StartsWith(ResourcePrefix, StringComparison.Ordinal))
            {
                continue;
            }

            // 例如「0001_initial.sql」：前四位是版本號，底線之後到副檔名之前是說明
            string fileName = resource[ResourcePrefix.Length..];
            int version = int.Parse(fileName.AsSpan(0, 4), System.Globalization.CultureInfo.InvariantCulture);
            string name = Path.GetFileNameWithoutExtension(fileName)[5..];
            using Stream stream = assembly.GetManifestResourceStream(resource)!;
            using var reader = new StreamReader(stream);
            migrations.Add(new Migration(version, name, reader.ReadToEnd()));
        }

        return [.. migrations.OrderBy(m => m.Version)];
    }
}
