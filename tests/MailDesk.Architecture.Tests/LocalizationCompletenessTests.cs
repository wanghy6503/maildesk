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

    [Fact]
    public void Xaml_text_properties_take_their_text_from_resources_instead_of_literals()
    {
        string[] files = SourceFiles("*.xaml");
        HashSet<string> textProperties = TextProperties(files);
        List<string> violations = [];
        foreach (string file in files)
        {
            XDocument document = XDocument.Load(file, LoadOptions.SetLineInfo);
            foreach (XElement element in document.Descendants())
            {
                foreach (XAttribute attribute in element.Attributes().Where(attribute => !attribute.IsNamespaceDeclaration))
                {
                    if (textProperties.Contains(PropertyName(attribute.Name.LocalName))
                        && (IsLiteralText(attribute.Value) || BindingLiteral(attribute.Value) is not null))
                    {
                        violations.Add($"{Relative(file)}({((IXmlLineInfo)attribute).LineNumber}): {element.Name.LocalName}.{attribute.Name.LocalName}=\"{attribute.Value}\"");
                    }
                }

                // 以元素寫的繫結（<Binding StringFormat="…"/>、<MultiBinding …>）的格式與替代值同樣是顯示的文字
                if (element.Name.LocalName is "Binding" or "MultiBinding")
                {
                    foreach (XAttribute attribute in element.Attributes().Where(attribute => attribute.Name.LocalName is "StringFormat" or "FallbackValue" or "TargetNullValue"))
                    {
                        if (ContainsWords(attribute.Value))
                        {
                            violations.Add($"{Relative(file)}({((IXmlLineInfo)attribute).LineNumber}): {element.Name.LocalName}.{attribute.Name.LocalName}=\"{attribute.Value}\"");
                        }
                    }
                }

                // 屬性的值用 Setter 指定時，Property 寫的是屬性名稱、Value 才是文字
                if (element.Name.LocalName == "Setter"
                    && (string?)element.Attribute("Property") is { } property
                    && textProperties.Contains(PropertyName(property))
                    && (string?)element.Attribute("Value") is { } value
                    && IsLiteralText(value))
                {
                    violations.Add($"{Relative(file)}({((IXmlLineInfo)element).LineNumber}): Setter {property}=\"{value}\"");
                }

                // 文字直接寫在元素內容中，例如 <TextBlock>Send</TextBlock> 或 <Run>…</Run>
                if (TextContentElements.Contains(element.Name.LocalName)
                    && element.Nodes().OfType<XText>().FirstOrDefault(text => IsLiteralText(text.Value)) is { } content)
                {
                    violations.Add($"{Relative(file)}({((IXmlLineInfo)content).LineNumber}): <{element.Name.LocalName}>{content.Value.Trim()}</{element.Name.LocalName}>");
                }
            }
        }

        Assert.True(
            violations.Count == 0,
            "Interface text in XAML must come from resource files ({loc:Text …} or {x:Static …Strings.…}); move these literals into a .resx and its .en.resx:"
            + Environment.NewLine + string.Join(Environment.NewLine, violations));
    }

    [Theory]
    [InlineData("Send", true)]
    [InlineData("Move to folder", true)]
    [InlineData("{loc:Text {x:Type local:Strings}, Send}", false)]
    [InlineData("{Binding Title}", false)]
    [InlineData("{}{0} items", true)]
    [InlineData("Dismiss16", false)]
    [InlineData("name@example.com", false)]
    [InlineData("https://", false)]
    [InlineData("12", false)]
    [InlineData(" — ", false)]
    public void Literal_text_detection_tells_text_from_markup_icons_and_format_examples(string value, bool expected) =>
        Assert.Equal(expected, IsLiteralText(value));

    [Theory]
    [InlineData("{Binding Count, StringFormat='{}{0} items'}", true)]
    [InlineData("{Binding Name, FallbackValue=Unknown}", true)]
    [InlineData("{Binding Name, TargetNullValue='No name'}", true)]
    [InlineData("{Binding Preview, StringFormat=' — {0}'}", false)]
    [InlineData("{Binding Mode=OneTime, StringFormat={x:Static md:ControlStrings.RemoveItem}}", false)]
    [InlineData("{Binding Title}", false)]
    public void Binding_literal_detection_finds_words_in_formats_and_substitute_values(string value, bool expected) =>
        Assert.Equal(expected, BindingLiteral(value) is not null);

    /// <summary>
    /// 承載介面文字的屬性：在任何 XAML 中以資源檔取得文字的屬性名稱，加上一定是文字的常見屬性。
    /// 以實際的用法推導，新的控制項只要有一處以資源檔設定某個屬性，其他地方的同名屬性就不能再寫常值。
    /// </summary>
    private static HashSet<string> TextProperties(IEnumerable<string> files)
    {
        HashSet<string> properties = new(StringComparer.Ordinal)
        {
            "Text", "Content", "Header", "ToolTip", "Title", "Name", "HelpText", "ItemStatus",
            "PlaceholderText", "Placeholder", "Description", "Label", "Message", "Watermark",
        };
        foreach (string file in files)
        {
            foreach (XAttribute attribute in XDocument.Load(file).Descendants().Attributes())
            {
                if (ResourceText().IsMatch(attribute.Value))
                {
                    properties.Add(PropertyName(attribute.Name.LocalName));
                }
            }
        }

        // AutomationId 是識別名稱，不是文字；Setter 與觸發條件的 Value 依它的 Property 判斷，另外處理
        properties.Remove("AutomationId");
        properties.Remove("Value");
        return properties;
    }

    /// <summary>
    /// 附加屬性（例如 <c>AutomationProperties.Name</c>）取最後一段作為屬性名稱。
    /// 元素自己的 <c>Name</c> 與 <c>x:Name</c> 一樣是識別名稱，不視為文字。
    /// </summary>
    private static string PropertyName(string attributeName) =>
        attributeName == "Name" ? "(identifier)" : attributeName[(attributeName.LastIndexOf('.') + 1)..];

    /// <summary>
    /// 值是給人看的文字常值：含有英文字母，而且不是標記延伸。圖示名稱（例如 <c>Dismiss16</c>）、
    /// 示範格式的範例位址（<c>name@example.com</c>、<c>https://</c>）不分語言，不算介面文字。
    /// <c>{}</c> 開頭是跳脫的常值，仍然是文字。
    /// </summary>
    private static bool IsLiteralText(string value)
    {
        string text = value.StartsWith("{}", StringComparison.Ordinal) ? value[2..] : value;
        if ((value.StartsWith('{') && !value.StartsWith("{}", StringComparison.Ordinal)) || !text.Any(char.IsAsciiLetter))
        {
            return false;
        }

        string trimmed = text.Trim();
        return !IconName().IsMatch(trimmed) && !FormatExample().IsMatch(trimmed);
    }

    /// <summary>
    /// 文字屬性上的繫結中，<c>StringFormat</c>、<c>FallbackValue</c> 或 <c>TargetNullValue</c> 寫了英文字：
    /// 繫結本身取自資源檔，格式與替代值卻是寫死的文字。回傳那一段，沒有時回傳 <see langword="null"/>。
    /// </summary>
    private static string? BindingLiteral(string value) =>
        value.StartsWith('{') && !value.StartsWith("{}", StringComparison.Ordinal)
            ? BindingText().Matches(value).Select(match => match.Groups[2].Value.Trim('\'')).Where(text => !text.StartsWith("{x:", StringComparison.Ordinal) && !text.StartsWith("{Static", StringComparison.Ordinal) && !text.StartsWith("{Dynamic", StringComparison.Ordinal)).FirstOrDefault(ContainsWords)
            : null;

    /// <summary>去掉格式化的預留位置與跳脫之後還有英文字母。</summary>
    private static bool ContainsWords(string format) =>
        FormatItem().Replace(format.Replace("{}", string.Empty, StringComparison.Ordinal), string.Empty).Any(char.IsAsciiLetter);

    [GeneratedRegex(@"(StringFormat|FallbackValue|TargetNullValue)=('[^']*'|[^,}]*)", RegexOptions.CultureInvariant)]
    private static partial Regex BindingText();

    private static readonly HashSet<string> TextContentElements = new(StringComparer.Ordinal)
    {
        "TextBlock", "Run", "Span", "Bold", "Italic", "Underline", "Hyperlink", "Paragraph", "Label", "Button",
        "CheckBox", "RadioButton", "ToggleButton", "MenuItem", "ComboBoxItem", "ListBoxItem", "ToolTip", "AccessText", "String",
    };

    [GeneratedRegex(@"^\{(loc:Text|x:Static\s+[\w:.]*Strings\.)", RegexOptions.CultureInvariant)]
    private static partial Regex ResourceText();

    [GeneratedRegex(@"^[A-Z][A-Za-z]+\d{2}$", RegexOptions.CultureInvariant)]
    private static partial Regex IconName();

    [GeneratedRegex(@"^([\w.+-]+@example\.(com|org|net)|https?://)$", RegexOptions.CultureInvariant)]
    private static partial Regex FormatExample();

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
