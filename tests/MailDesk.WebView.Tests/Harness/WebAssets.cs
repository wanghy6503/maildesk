using System.Reflection;

namespace MailDesk.WebView.Tests.Harness;

/// <summary>
/// 網頁資產的建置輸出位置。存放庫根目錄在建置時寫入測試組件，
/// 不從測試的輸出目錄往上猜，因為建置輸出可以被導向任意位置。
/// </summary>
public static class WebAssets
{
    public static string RepositoryRoot { get; } =
        typeof(WebAssets).Assembly
            .GetCustomAttributes<AssemblyMetadataAttribute>()
            .SingleOrDefault(attribute => attribute.Key == "RepositoryRoot")?.Value
        ?? throw new InvalidOperationException("Assembly metadata 'RepositoryRoot' is missing; it is written by the test project build.");

    public static string DistDirectory => Path.Combine(RepositoryRoot, "src", "web", "dist");

    /// <summary>傳回指定信任區的建置輸出資料夾；尚未建置時以可照做的訊息失敗。</summary>
    public static string GetZoneDirectory(string zone)
    {
        string directory = Path.Combine(DistDirectory, zone);
        if (!File.Exists(Path.Combine(directory, "index.html")))
        {
            throw new InvalidOperationException(
                $"Built web assets were not found at '{directory}'. " +
                "Run 'npm ci && npm run build' in src/web before running these tests.");
        }

        return directory;
    }
}
