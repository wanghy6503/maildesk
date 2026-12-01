using System.IO;
using System.Text.Json;

namespace MailDesk.DesignSystem.Tokens;

/// <summary>一個色彩 token 在三種主題下的值。高對比的值是 Windows 系統色的名稱，或寫死的色碼。</summary>
public sealed record ColorToken(string Name, string Light, string Dark, string HighContrast);

/// <summary>對比檢查的一列：每個前景、每個背景、每個疊加的狀態圖層（<see langword="null"/> 表示不疊加）的組合都必須達到最低對比。</summary>
public sealed record ContrastRule(
    IReadOnlyList<string> Foregrounds,
    IReadOnlyList<string> Backgrounds,
    IReadOnlyList<string?> Overlays,
    double Minimum);

/// <summary>字階的一級，尺寸與行高是字級倍率 1.0 時的 DIP。</summary>
public sealed record TypeRampStep(string Name, double Size, double LineHeight, int Weight);

public sealed record NamedValue(string Name, double Value);

/// <summary>三次貝茲曲線的緩動，兩個控制點與 CSS 的 <c>cubic-bezier()</c> 相同。</summary>
public sealed record EasingCurve(string Name, double X1, double Y1, double X2, double Y2);

/// <summary>一種密度下隨密度改變的尺寸。</summary>
public sealed record DensityValues(string Name, IReadOnlyList<NamedValue> Values);

/// <summary>
/// 設計 tokens 來源檔的內容。產生器、執行期的主題服務與測試都由這個型別讀取來源檔，
/// 順序與來源檔相同，讓產生出來的檔案保持穩定。
/// </summary>
public sealed class DesignTokens
{
    private const string EmbeddedResourceName = "MailDesk.DesignSystem.Tokens.tokens.json";

    private static readonly Lazy<DesignTokens> Embedded = new(LoadEmbedded);

    private DesignTokens()
    {
    }

    /// <summary>隨組件內嵌的來源檔，也就是建置這個組件時的 tokens。</summary>
    public static DesignTokens Default => Embedded.Value;

    public IReadOnlyList<ColorToken> Colors { get; private init; } = [];

    public IReadOnlyList<ContrastRule> ContrastRules { get; private init; } = [];

    public IReadOnlyList<string> UiFontFamily { get; private init; } = [];

    public IReadOnlyList<string> MonoFontFamily { get; private init; } = [];

    public IReadOnlyList<TypeRampStep> TypeRamp { get; private init; } = [];

    public IReadOnlyList<NamedValue> FontScales { get; private init; } = [];

    public IReadOnlyList<double> SpaceSteps { get; private init; } = [];

    public IReadOnlyList<NamedValue> Radius { get; private init; } = [];

    public IReadOnlyList<NamedValue> Stroke { get; private init; } = [];

    public IReadOnlyList<NamedValue> Icon { get; private init; } = [];

    public IReadOnlyList<NamedValue> Avatar { get; private init; } = [];

    /// <summary>動態的時間，單位毫秒。</summary>
    public IReadOnlyList<NamedValue> MotionDurations { get; private init; } = [];

    public IReadOnlyList<EasingCurve> MotionEasings { get; private init; } = [];

    public IReadOnlyList<DensityValues> Densities { get; private init; } = [];

    /// <summary>外殼的版面尺寸；巢狀的項目以點號連接名稱，例如 <c>FolderPane.Default</c>。</summary>
    public IReadOnlyList<NamedValue> Layout { get; private init; } = [];

    public ColorToken Color(string name) =>
        Colors.FirstOrDefault(token => token.Name == name)
        ?? throw new KeyNotFoundException($"The color token '{name}' is not defined.");

    public double FontScale(string name) =>
        FontScales.FirstOrDefault(scale => scale.Name == name)?.Value
        ?? throw new KeyNotFoundException($"The font scale '{name}' is not defined.");

    public DensityValues Density(string name) =>
        Densities.FirstOrDefault(density => density.Name == name)
        ?? throw new KeyNotFoundException($"The density '{name}' is not defined.");

    public static DesignTokens Parse(string json)
    {
        using JsonDocument document = JsonDocument.Parse(json);
        JsonElement root = document.RootElement;
        JsonElement contrast = root.GetProperty("contrast");
        JsonElement font = root.GetProperty("font");
        JsonElement motion = root.GetProperty("motion");

        return new DesignTokens
        {
            Colors = [.. Entries(root.GetProperty("color")).Select(entry => new ColorToken(
                entry.Name,
                entry.Value.GetProperty("light").GetString()!,
                entry.Value.GetProperty("dark").GetString()!,
                entry.Value.GetProperty("highContrast").GetString()!))],
            ContrastRules = [.. contrast.GetProperty("pairs").EnumerateArray().Select(pair => new ContrastRule(
                Strings(pair.GetProperty("foreground")),
                Strings(pair.GetProperty("background")),
                pair.TryGetProperty("over", out JsonElement over)
                    ? [.. over.EnumerateArray().Select(item => item.ValueKind == JsonValueKind.Null ? null : item.GetString())]
                    : [null],
                contrast.GetProperty(pair.GetProperty("minimum").GetString()!).GetDouble()))],
            UiFontFamily = Strings(font.GetProperty("family").GetProperty("ui")),
            MonoFontFamily = Strings(font.GetProperty("family").GetProperty("mono")),
            TypeRamp = [.. Entries(font.GetProperty("ramp")).Select(entry => new TypeRampStep(
                entry.Name,
                entry.Value.GetProperty("size").GetDouble(),
                entry.Value.GetProperty("lineHeight").GetDouble(),
                entry.Value.GetProperty("weight").GetInt32()))],
            FontScales = Numbers(font.GetProperty("scale")),
            SpaceSteps = [.. root.GetProperty("space").GetProperty("steps").EnumerateArray().Select(step => step.GetDouble())],
            Radius = Numbers(root.GetProperty("radius")),
            Stroke = Numbers(root.GetProperty("stroke")),
            Icon = Numbers(root.GetProperty("icon")),
            Avatar = Numbers(root.GetProperty("avatar")),
            MotionDurations = Numbers(motion.GetProperty("duration")),
            MotionEasings = [.. Entries(motion.GetProperty("easing")).Select(entry =>
            {
                double[] points = [.. entry.Value.EnumerateArray().Select(point => point.GetDouble())];
                return new EasingCurve(entry.Name, points[0], points[1], points[2], points[3]);
            })],
            Densities = [.. Entries(root.GetProperty("density")).Select(entry => new DensityValues(entry.Name, Numbers(entry.Value)))],
            Layout = Flatten(root.GetProperty("layout")),
        };
    }

    private static DesignTokens LoadEmbedded()
    {
        using Stream stream = typeof(DesignTokens).Assembly.GetManifestResourceStream(EmbeddedResourceName)
            ?? throw new InvalidOperationException($"The embedded resource '{EmbeddedResourceName}' is missing.");
        using var reader = new StreamReader(stream);
        return Parse(reader.ReadToEnd());
    }

    // 來源檔以 about 與 use 欄位記錄說明文字，它們不是 token
    private static IEnumerable<(string Name, JsonElement Value)> Entries(JsonElement element) =>
        element.EnumerateObject()
            .Where(property => property.Name is not ("about" or "use"))
            .Select(property => (property.Name, property.Value));

    private static string[] Strings(JsonElement array) => [.. array.EnumerateArray().Select(item => item.GetString()!)];

    private static NamedValue[] Numbers(JsonElement element) =>
        [.. Entries(element).Select(entry => new NamedValue(entry.Name, entry.Value.GetDouble()))];

    private static NamedValue[] Flatten(JsonElement element) =>
        [.. Entries(element).SelectMany(entry => entry.Value.ValueKind == JsonValueKind.Object
            ? Entries(entry.Value).Select(child => new NamedValue($"{entry.Name}.{Capitalize(child.Name)}", child.Value.GetDouble()))
            : [new NamedValue(entry.Name, entry.Value.GetDouble())])];

    private static string Capitalize(string name) => char.ToUpperInvariant(name[0]) + name[1..];
}
