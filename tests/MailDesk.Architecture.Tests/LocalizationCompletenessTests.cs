using System.Globalization;
using System.Reflection;
using System.Text.RegularExpressions;
using System.Xml;
using System.Xml.Linq;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;

namespace MailDesk.Architecture.Tests;

/// <summary>
/// 掃描 <c>src</c> 下的原始檔，確認介面文字都經過資源檔，而且每個資源檔都有完整的英文版本。
/// </summary>
public sealed partial class LocalizationCompletenessTests
{
    private const string EnglishCulture = "en";

    private static readonly string Source = Path.Combine(
        typeof(LocalizationCompletenessTests).Assembly
            .GetCustomAttributes<AssemblyMetadataAttribute>()
            .Single(attribute => attribute.Key == "RepositoryRoot")
            .Value!,
        "src");

    // 範例資料的郵件內容是展示用的資料，不是介面文字：中文郵件本來就該是中文，翻譯它們沒有意義。
    // 資料夾名稱表是用來比對各語言伺服器回報的名稱的協定資料，同樣不是介面文字；只略過這一個檔案，同一類別的其他檔案照常檢查
    private static readonly string[] ExcludedPaths =
    [
        Path.Combine(Source, "MailDesk.Infrastructure", "SampleData") + Path.DirectorySeparatorChar,
        Path.Combine(Source, "MailDesk.Infrastructure", "Protocols", "Imap", "FolderClassifier.CommonNames.cs"),
    ];

    private static readonly string[] IgnoredDirectoryNames = ["bin", "obj", "node_modules"];

    [Fact]
    public void Every_resource_file_has_an_english_version_with_the_same_keys_and_placeholders()
    {
        string[] files = SourceFiles("*.resx");
        ILookup<bool, string> byCulture = files.ToLookup(file => CultureOf(file) is not null);
        string[] neutral = [.. byCulture[false]];
        Assert.NotEmpty(neutral);

        List<string> violations = [];
        foreach (string file in byCulture[true])
        {
            if (CultureOf(file) != EnglishCulture)
            {
                violations.Add($"{Relative(file)}: the interface is only translated into English; remove this culture-specific file.");
            }
            else if (!File.Exists(NeutralOf(file)))
            {
                violations.Add($"{Relative(file)}: there is no neutral (Traditional Chinese) resource file {Path.GetFileName(NeutralOf(file))}.");
            }
        }

        foreach (string file in neutral)
        {
            string english = Path.ChangeExtension(file, $".{EnglishCulture}.resx");
            if (!File.Exists(english))
            {
                violations.Add($"{Relative(file)}: the English version {Path.GetFileName(english)} is missing.");
                continue;
            }

            Dictionary<string, string> chineseTexts = ReadResources(file);
            Dictionary<string, string> englishTexts = ReadResources(english);
            violations.AddRange(chineseTexts.Keys.Except(englishTexts.Keys).Select(key => $"{Relative(english)}: key '{key}' is missing."));
            violations.AddRange(englishTexts.Keys.Except(chineseTexts.Keys).Select(key => $"{Relative(file)}: key '{key}' is missing."));
            foreach (string key in chineseTexts.Keys.Intersect(englishTexts.Keys))
            {
                string chinese = string.Join(", ", Placeholders(chineseTexts[key]));
                string translated = string.Join(", ", Placeholders(englishTexts[key]));
                if (chinese != translated)
                {
                    violations.Add($"{Relative(file)}: key '{key}' uses placeholders [{chinese}] but the English version uses [{translated}].");
                }
            }
        }

        Assert.True(violations.Count == 0, string.Join(Environment.NewLine, violations));
    }

    [Fact]
    public void Product_code_and_xaml_contain_no_CJK_text_outside_comments()
    {
        List<string> violations = [];

        foreach (string file in SourceFiles("*.cs"))
        {
            SyntaxNode root = CSharpSyntaxTree.ParseText(File.ReadAllText(file), path: file, cancellationToken: TestContext.Current.CancellationToken).GetRoot(TestContext.Current.CancellationToken);

            // 只檢查語彙單元本身；註解與文件註解屬於附屬的空白資訊（trivia），不在這裡
            foreach (SyntaxToken token in root.DescendantTokens())
            {
                if (ContainsCjk(token.Text))
                {
                    int line = token.GetLocation().GetLineSpan().StartLinePosition.Line + 1;
                    violations.Add($"{Relative(file)}({line}): {token.Text}");
                }
            }
        }

        foreach (string file in SourceFiles("*.xaml"))
        {
            XDocument document = XDocument.Load(file, LoadOptions.SetLineInfo);
            IEnumerable<XObject> texts = document.Descendants().Attributes().Cast<XObject>()
                .Concat(document.DescendantNodes().OfType<XText>());
            foreach (XObject text in texts)
            {
                string value = text is XAttribute attribute ? attribute.Value : ((XText)text).Value;
                if (ContainsCjk(value))
                {
                    violations.Add($"{Relative(file)}({((IXmlLineInfo)text).LineNumber}): {value.Trim()}");
                }
            }
        }

        Assert.True(
            violations.Count == 0,
            "Interface text must come from resource files; move these strings into a .resx and its .en.resx:"
            + Environment.NewLine + string.Join(Environment.NewLine, violations));
    }

    [Theory]
    [InlineData("// 註解\nclass A { }", false)]
    [InlineData("/// <summary>說明</summary>\nclass A { }", false)]
    [InlineData("/* 區塊 */ class A { }", false)]
    [InlineData("class A { string s = \"中文\"; }", true)]
    [InlineData("class A { string s = $\"{1} 封\"; }", true)]
    [InlineData("class A { string s = @\"//\" + \"\"\"\n    ひらがな\n    \"\"\"; }", true)]
    [InlineData("class A { char c = '中'; }", true)]
    [InlineData("class A { string s = \"// 不是註解\"; }", true)]
    [InlineData("class A { string s = \"！\"; }", true)]
    [InlineData("class A { string s = \"\U00020000\"; }", true)]
    [InlineData("class A { string s = \"Ünrécögnízéd · English\"; }", false)]
    public void Scanner_tells_code_text_from_comments(string code, bool expected)
    {
        bool found = CSharpSyntaxTree.ParseText(code, cancellationToken: TestContext.Current.CancellationToken).GetRoot(TestContext.Current.CancellationToken).DescendantTokens().Any(token => ContainsCjk(token.Text));

        Assert.Equal(expected, found);
    }

    private static bool ContainsCjk(string text) =>
        text.EnumerateRunes().Any(rune => rune.Value is
            (>= 0x2E80 and <= 0x9FFF) // 部首、標點、注音、假名、中日韓統一表意文字
            or (>= 0xAC00 and <= 0xD7AF) // 韓文音節
            or (>= 0xF900 and <= 0xFAFF) // 相容表意文字
            or (>= 0xFE30 and <= 0xFE4F) // 相容形式（直書標點）
            or (>= 0xFF00 and <= 0xFFEF) // 全形與半形字元
            or (>= 0x20000 and <= 0x3FFFF)); // 擴充區

    private static string[] SourceFiles(string pattern) =>
        [.. Directory.EnumerateFiles(Source, pattern, SearchOption.AllDirectories)
            .Where(file => !ExcludedPaths.Any(excluded => file.StartsWith(excluded, StringComparison.OrdinalIgnoreCase)))
            .Where(file => !Path.GetRelativePath(Source, file).Split(Path.DirectorySeparatorChar).Any(segment => IgnoredDirectoryNames.Contains(segment, StringComparer.OrdinalIgnoreCase)))
            .Order(StringComparer.Ordinal)];

    /// <summary><c>Name.en.resx</c> 回傳 <c>en</c>；沒有文化後綴的中性資源檔回傳 <see langword="null"/>。</summary>
    private static string? CultureOf(string file)
    {
        string suffix = Path.GetExtension(Path.GetFileNameWithoutExtension(file)).TrimStart('.');
        if (suffix.Length == 0)
        {
            return null;
        }

        try
        {
            return CultureInfo.GetCultureInfo(suffix, predefinedOnly: true).Name;
        }
        catch (CultureNotFoundException)
        {
            return null;
        }
    }

    private static string NeutralOf(string cultureFile) =>
        Path.Combine(Path.GetDirectoryName(cultureFile)!, Path.GetFileNameWithoutExtension(Path.GetFileNameWithoutExtension(cultureFile)) + ".resx");

    private static Dictionary<string, string> ReadResources(string file) =>
        XDocument.Load(file).Root!.Elements("data")
            .ToDictionary(data => (string)data.Attribute("name")!, data => (string?)data.Element("value") ?? string.Empty, StringComparer.Ordinal);

    /// <summary>格式化預留位置的索引集合；跳脫的大括號不算。</summary>
    private static SortedSet<int> Placeholders(string text) =>
        [.. FormatItem().Matches(text.Replace("{{", string.Empty, StringComparison.Ordinal).Replace("}}", string.Empty, StringComparison.Ordinal))
            .Select(match => int.Parse(match.Groups[1].Value, CultureInfo.InvariantCulture))];

    private static string Relative(string file) => Path.GetRelativePath(Source, file);

    [GeneratedRegex(@"\{(\d+)\s*(,[^{}:]*)?(:[^{}]*)?\}", RegexOptions.CultureInvariant)]
    private static partial Regex FormatItem();
}
