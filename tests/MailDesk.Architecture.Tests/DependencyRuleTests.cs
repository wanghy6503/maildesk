using System.Reflection;
using System.Xml.Linq;

namespace MailDesk.Architecture.Tests;

/// <summary>
/// 以兩個層次檢查相依規則：專案檔宣告的參考能抓到「已宣告但尚未使用」的相依，
/// 編譯後組件的參考能抓到經由其他途徑間接帶進來的相依。
/// </summary>
public sealed class DependencyRuleTests
{
    private const string TestOrToolRule = "product projects must not depend on anything under tests/ or tools/";

    private static readonly string RepositoryRoot = typeof(DependencyRuleTests).Assembly
        .GetCustomAttributes<AssemblyMetadataAttribute>()
        .Single(attribute => attribute.Key == "RepositoryRoot")
        .Value!;

    private static readonly string[] TestAndToolDirectories =
    [
        Path.Combine(RepositoryRoot, "tests") + Path.DirectorySeparatorChar,
        Path.Combine(RepositoryRoot, "tools") + Path.DirectorySeparatorChar,
    ];

    public static TheoryData<string> ProductProjects => [.. DependencyRules.All.Select(rule => rule.Project)];

    [Fact]
    public void Every_product_project_under_src_has_a_dependency_rule()
    {
        string[] projects = Directory
            .EnumerateFiles(Path.Combine(RepositoryRoot, "src"), "*.csproj", SearchOption.AllDirectories)
            .Select(Path.GetFileNameWithoutExtension)
            .Order(StringComparer.Ordinal)
            .ToArray()!;

        Assert.Equal(DependencyRules.All.Select(rule => rule.Project).Order(StringComparer.Ordinal), projects);
    }

    [Theory]
    [MemberData(nameof(ProductProjects))]
    public void Declared_project_references_follow_the_rules(string project)
    {
        DependencyRule rule = DependencyRules.For(project);
        List<string> violations = [];

        foreach (string include in ReadItems(project, "ProjectReference"))
        {
            string path = Path.GetFullPath(Path.Combine(Path.GetDirectoryName(ProjectFile(project))!, include));
            string name = Path.GetFileNameWithoutExtension(path);

            if (IsUnderTestsOrTools(path))
            {
                violations.Add($"{project} declares a project reference to {name} ({path}), which breaks the rule: {TestOrToolRule}");
            }
            else if (!rule.AllowedProjects.Contains(name))
            {
                violations.Add($"{project} declares a project reference to {name}, which breaks the rule: {rule.Description}");
            }
        }

        AssertNoViolations(violations);
    }

    [Theory]
    [MemberData(nameof(ProductProjects))]
    public void Declared_package_references_follow_the_rules(string project)
    {
        DependencyRule rule = DependencyRules.For(project);
        List<string> violations = [];

        foreach (string package in ReadItems(project, "PackageReference"))
        {
            if (DependencyRules.Matches(rule.Forbidden, package)
                || (rule.AllowedPackages is not null && !DependencyRules.Matches(rule.AllowedPackages, package)))
            {
                violations.Add($"{project} declares a package reference to {package}, which breaks the rule: {rule.Description}");
            }
        }

        AssertNoViolations(violations);
    }

    [Theory]
    [MemberData(nameof(ProductProjects))]
    public void Compiled_assembly_references_follow_the_rules(string project)
    {
        DependencyRule rule = DependencyRules.For(project);
        HashSet<string> allowedProductAssemblies = [.. rule.AllowedProjects.Select(allowed => DependencyRules.For(allowed).AssemblyName)];
        HashSet<string> testAndToolAssemblies = FindTestAndToolProjects();
        List<string> violations = [];

        foreach (AssemblyName reference in Assembly.Load(rule.AssemblyName).GetReferencedAssemblies())
        {
            string name = reference.Name!;
            string? broken =
                DependencyRules.All.Any(other => other.AssemblyName == name)
                    ? (allowedProductAssemblies.Contains(name) ? null : rule.Description)
                : testAndToolAssemblies.Contains(name) ? TestOrToolRule
                : DependencyRules.Matches(rule.Forbidden, name) ? rule.Description
                : rule.AllowedAssemblies is not null && !DependencyRules.Matches(rule.AllowedAssemblies, name) ? rule.Description
                : null;

            if (broken is not null)
            {
                violations.Add($"{project} ({rule.AssemblyName}.dll) references assembly {name}, which breaks the rule: {broken}");
            }
        }

        AssertNoViolations(violations);
    }

    private static string ProjectFile(string project) =>
        Path.Combine(RepositoryRoot, "src", project, project + ".csproj");

    private static IEnumerable<string> ReadItems(string project, string itemType) =>
        XDocument.Load(ProjectFile(project))
            .Descendants(itemType)
            .Select(item => (string?)item.Attribute("Include"))
            .OfType<string>();

    private static bool IsUnderTestsOrTools(string path) =>
        TestAndToolDirectories.Any(directory => path.StartsWith(directory, StringComparison.OrdinalIgnoreCase));

    private static HashSet<string> FindTestAndToolProjects() =>
    [
        .. TestAndToolDirectories
            .Where(Directory.Exists)
            .SelectMany(directory => Directory.EnumerateFiles(directory, "*.csproj", SearchOption.AllDirectories))
            .Select(path => Path.GetFileNameWithoutExtension(path)),
    ];

    private static void AssertNoViolations(List<string> violations)
    {
        if (violations.Count > 0)
        {
            Assert.Fail(string.Join(Environment.NewLine, violations));
        }
    }
}
