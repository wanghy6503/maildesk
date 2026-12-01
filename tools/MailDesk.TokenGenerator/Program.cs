using System.IO;
using System.Reflection;
using System.Text;
using MailDesk.DesignSystem.Tokens;
using MailDesk.TokenGenerator;

// 讀取設計 tokens 的來源檔，重新產生 WPF 資源字典與網頁用的 CSS 變數，覆寫存放庫中的產生物
string root = typeof(TokenArtifacts).Assembly
    .GetCustomAttributes<AssemblyMetadataAttribute>()
    .Single(attribute => attribute.Key == "RepositoryRoot")
    .Value!;

DesignTokens tokens = DesignTokens.Parse(File.ReadAllText(Path.Combine(root, TokenArtifacts.SourcePath)));
foreach (GeneratedFile file in TokenArtifacts.Generate(tokens))
{
    string path = Path.Combine(root, file.Path);
    Directory.CreateDirectory(Path.GetDirectoryName(path)!);
    File.WriteAllText(path, file.Content, new UTF8Encoding(encoderShouldEmitUTF8Identifier: false));
    Console.WriteLine(file.Path);
}
