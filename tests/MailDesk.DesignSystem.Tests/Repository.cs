using System.Reflection;
using MailDesk.DesignSystem.Tokens;
using MailDesk.TokenGenerator;

namespace MailDesk.DesignSystem.Tests;

/// <summary>存放庫中的來源檔。測試讀取工作目錄中的檔案，而不是組件內嵌的副本，才能發現來源檔與產生物不一致。</summary>
internal static class Repository
{
    public static string Root { get; } = typeof(Repository).Assembly
        .GetCustomAttributes<AssemblyMetadataAttribute>()
        .Single(attribute => attribute.Key == "RepositoryRoot")
        .Value!;

    public static DesignTokens Tokens { get; } = DesignTokens.Parse(File.ReadAllText(PathOf(TokenArtifacts.SourcePath)));

    public static string PathOf(string relativePath) => Path.Combine(Root, relativePath.Replace('/', Path.DirectorySeparatorChar));
}
