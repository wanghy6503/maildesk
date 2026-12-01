using System.Globalization;
using System.IO;
using MailDesk.DesignSystem.Theming;
using MailDesk.DesignSystem.Tokens;

namespace MailDesk.Gallery.Export;

/// <summary>
/// 批次輸出截圖的命令列選項。每個選項都可以用逗號列出多個值，輸出的是所有組合：
/// <c>--export 目錄</c>（必要）、<c>--theme system|light|dark|high-contrast</c>（預設 light,dark）、
/// <c>--density standard|compact</c>（預設 standard）、<c>--font-scale 90|100|115|130|150</c>（預設 100）、
/// <c>--accent maildesk|system</c>（預設 maildesk）、<c>--page 頁面識別字</c>（預設全部）。
/// </summary>
internal sealed record ExportOptions(
    string Directory,
    IReadOnlyList<ThemePreference> Themes,
    IReadOnlyList<Density> Densities,
    IReadOnlyList<FontScale> FontScales,
    IReadOnlyList<AccentSource> Accents,
    IReadOnlyList<string>? PageIds)
{
    private static readonly Dictionary<string, ThemePreference> ThemeNames = new()
    {
        ["system"] = ThemePreference.System,
        ["light"] = ThemePreference.Light,
        ["dark"] = ThemePreference.Dark,
        ["high-contrast"] = ThemePreference.HighContrast,
    };

    private static readonly Dictionary<string, Density> DensityNames = new()
    {
        ["standard"] = Density.Standard,
        ["compact"] = Density.Compact,
    };

    private static readonly Dictionary<string, AccentSource> AccentNames = new()
    {
        ["maildesk"] = AccentSource.MailDeskBlue,
        ["system"] = AccentSource.System,
    };

    /// <summary>沒有 <c>--export</c> 時回傳 <see langword="null"/>，表示開啟互動式的 Gallery。</summary>
    /// <exception cref="ArgumentException">選項無法辨識或值不正確。</exception>
    public static ExportOptions? Parse(IReadOnlyList<string> args)
    {
        Dictionary<string, string> values = [];
        for (int i = 0; i < args.Count; i++)
        {
            string name = args[i];
            if (name is not ("--export" or "--theme" or "--density" or "--font-scale" or "--accent" or "--page"))
            {
                throw new ArgumentException($"Unknown option '{name}'.");
            }

            if (i + 1 >= args.Count)
            {
                throw new ArgumentException($"The option '{name}' needs a value.");
            }

            values[name] = args[++i];
        }

        if (!values.TryGetValue("--export", out string? directory))
        {
            return values.Count == 0 ? null : throw new ArgumentException("Export options need --export <directory>.");
        }

        return new ExportOptions(
            Path.GetFullPath(directory),
            List(values, "--theme", "light,dark", ThemeNames),
            List(values, "--density", "standard", DensityNames),
            List(values, "--font-scale", "100", FontScaleNames()),
            List(values, "--accent", "maildesk", AccentNames),
            values.TryGetValue("--page", out string? pages) ? Split(pages) : null);
    }

    /// <summary>檔名：頁面識別字、主題、密度、字級百分比，使用系統強調色時再加上標示，頁面的額外狀態放在最後。</summary>
    public static string FileName(string pageId, AppearanceSettings settings, string? state = null) => string.Join('_', new[]
    {
        pageId,
        ThemeNames.Single(pair => pair.Value == settings.Theme).Key,
        DensityNames.Single(pair => pair.Value == settings.Density).Key,
        FontScaleNames().Single(pair => pair.Value == settings.FontScale).Key,
        settings.Accent == AccentSource.System ? "system-accent" : null,
        state,
    }.OfType<string>()) + ".png";

    private static Dictionary<string, FontScale> FontScaleNames() => Enum.GetValues<FontScale>().ToDictionary(
        scale => Math.Round(DesignTokens.Default.FontScale(scale.ToString()) * 100).ToString(CultureInfo.InvariantCulture));

    private static T[] List<T>(Dictionary<string, string> values, string option, string defaults, Dictionary<string, T> names) =>
        [.. Split(values.GetValueOrDefault(option, defaults)).Select(value => names.TryGetValue(value, out T? parsed)
            ? parsed
            : throw new ArgumentException($"'{value}' is not a valid value for {option}; use {string.Join(", ", names.Keys)}."))];

    private static string[] Split(string value) => value.Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);
}
