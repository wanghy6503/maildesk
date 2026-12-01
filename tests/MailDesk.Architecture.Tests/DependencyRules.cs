using System.Text.RegularExpressions;

namespace MailDesk.Architecture.Tests;

/// <summary>
/// 一個產品專案的相依規則。名稱樣式可用 <c>*</c> 代表任意字元，比對不分大小寫。
/// </summary>
/// <param name="Project">專案檔名稱（不含副檔名），也是 <c>src</c> 下的資料夾名稱。</param>
/// <param name="AssemblyName">建置出的組件名稱。</param>
/// <param name="Description">規則的文字說明，出現在失敗訊息中。</param>
/// <param name="AllowedProjects">可參考的產品專案。</param>
/// <param name="AllowedPackages">可參考的套件樣式；<see langword="null"/> 表示任何套件都可以。</param>
/// <param name="AllowedAssemblies">編譯後可參考的非產品組件樣式；<see langword="null"/> 表示不限。</param>
/// <param name="Forbidden">不論套件或組件都不得相依的名稱樣式。</param>
internal sealed record DependencyRule(
    string Project,
    string AssemblyName,
    string Description,
    IReadOnlyList<string> AllowedProjects,
    IReadOnlyList<string>? AllowedPackages,
    IReadOnlyList<string>? AllowedAssemblies,
    IReadOnlyList<string> Forbidden);

internal static class DependencyRules
{
    private const string Core = "MailDesk.Core";
    private const string Infrastructure = "MailDesk.Infrastructure";
    private const string Presentation = "MailDesk.Presentation";
    private const string DesignSystem = "MailDesk.DesignSystem";
    private const string Desktop = "MailDesk.Desktop";

    // 只有抽象套件不會把具體實作帶進領域層
    private static readonly string[] ExtensionAbstractions =
    [
        "Microsoft.Extensions.*.Abstractions",
        "Microsoft.Extensions.Options",
        "Microsoft.Extensions.Primitives",
    ];

    // ViewModel 必須能在沒有視窗的情況下測試，因此任何 WPF 與 WebView2 的組件或套件都不得出現
    private static readonly string[] UserInterfaceFrameworks =
    [
        "PresentationFramework",
        "PresentationCore",
        "WindowsBase",
        "System.Xaml",
        "WPF-UI",
        "Wpf.Ui*",
        "Microsoft.Web.WebView2*",
    ];

    public static readonly IReadOnlyList<DependencyRule> All =
    [
        new(
            Core,
            Core,
            "MailDesk.Core may depend only on the base class library and Microsoft.Extensions abstraction packages",
            AllowedProjects: [],
            AllowedPackages: ExtensionAbstractions,
            AllowedAssemblies: ["System.*", "netstandard", .. ExtensionAbstractions],
            Forbidden: []),
        new(
            Infrastructure,
            Infrastructure,
            "MailDesk.Infrastructure may depend only on MailDesk.Core and NuGet packages",
            AllowedProjects: [Core],
            AllowedPackages: null,
            AllowedAssemblies: null,
            Forbidden: []),
        new(
            Presentation,
            Presentation,
            "MailDesk.Presentation may depend only on MailDesk.Core and NuGet packages other than WPF and WebView2",
            AllowedProjects: [Core],
            AllowedPackages: null,
            AllowedAssemblies: null,
            Forbidden: UserInterfaceFrameworks),
        new(
            DesignSystem,
            DesignSystem,
            "MailDesk.DesignSystem must not reference any product project",
            AllowedProjects: [],
            AllowedPackages: null,
            AllowedAssemblies: null,
            Forbidden: []),
        new(
            Desktop,
            "MailDesk",
            "MailDesk.Desktop may depend on every other product project",
            AllowedProjects: [Core, Infrastructure, Presentation, DesignSystem],
            AllowedPackages: null,
            AllowedAssemblies: null,
            Forbidden: []),
    ];

    public static DependencyRule For(string project) => All.Single(rule => rule.Project == project);

    public static bool Matches(IEnumerable<string> patterns, string name) =>
        patterns.Any(pattern => Regex.IsMatch(
            name,
            "^" + Regex.Escape(pattern).Replace(@"\*", ".*", StringComparison.Ordinal) + "$",
            RegexOptions.IgnoreCase | RegexOptions.CultureInvariant));
}
