using System.Text;
using MailDesk.DesignSystem.Tokens;
using MailDesk.TokenGenerator;

namespace MailDesk.DesignSystem.Tests;

public sealed class GeneratedArtifactsTests
{
    private const string Regenerate = "dotnet run --project tools/MailDesk.TokenGenerator";

    public static TheoryData<string> GeneratedPaths => [.. TokenArtifacts.Generate(Repository.Tokens).Select(file => file.Path)];

    [Theory]
    [MemberData(nameof(GeneratedPaths))]
    public void Checked_in_artifact_matches_what_the_generator_produces_from_the_token_source(string path)
    {
        string expected = TokenArtifacts.Generate(Repository.Tokens).Single(file => file.Path == path).Content;
        string file = Repository.PathOf(path);

        Assert.True(File.Exists(file), $"{path} is missing. Regenerate it with: {Regenerate}");
        Assert.True(
            File.ReadAllBytes(file).AsSpan().SequenceEqual(new UTF8Encoding(encoderShouldEmitUTF8Identifier: false).GetBytes(expected)),
            $"{path} does not match {TokenArtifacts.SourcePath}. Do not edit generated files by hand; change the token source and regenerate with: {Regenerate}");
    }

    [Fact]
    public void Generated_dictionary_folder_contains_only_generator_output()
    {
        string[] expected = [.. TokenArtifacts.Generate(Repository.Tokens)
            .Where(file => file.Path.StartsWith(TokenArtifacts.XamlDirectory + "/", StringComparison.Ordinal))
            .Select(file => Path.GetFileName(file.Path))
            .Order(StringComparer.Ordinal)];
        string[] actual = [.. Directory.EnumerateFiles(Repository.PathOf(TokenArtifacts.XamlDirectory))
            .Select(Path.GetFileName)
            .Order(StringComparer.Ordinal)!];

        Assert.Equal(expected, actual);
    }

    [Fact]
    public void Embedded_token_source_is_the_checked_in_file()
    {
        // 組件內嵌的來源檔供執行期使用；與工作目錄中的來源檔不同表示組件是舊的建置
        Assert.Equal(Repository.Tokens.Colors, DesignTokens.Default.Colors);
    }
}
