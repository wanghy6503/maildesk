using System.Reflection;

namespace MailDesk.E2E.Tests.Harness;

/// <summary>
/// 建置時寫進測試組件的位置：應用程式執行檔與 artifacts 目錄。
/// 兩者都隨組態與 ArtifactsPath 改變，因此不在程式碼中寫死。
/// </summary>
internal static class BuildOutput
{
    public static string ExecutablePath { get; } = Read("MailDeskExecutablePath");

    public static string ArtifactsPath { get; } = Read("MailDeskArtifactsPath");

    public static string ScreenshotDirectory => Path.Combine(ArtifactsPath, "e2e", "screenshots");

    private static string Read(string key) =>
        typeof(BuildOutput).Assembly
            .GetCustomAttributes<AssemblyMetadataAttribute>()
            .SingleOrDefault(attribute => attribute.Key == key)?.Value
        ?? throw new InvalidOperationException($"Assembly metadata '{key}' is missing; it is written by the test project build.");
}
