using System.Reflection;
using System.Text.Json;

namespace MailDesk.Architecture.Tests;

/// <summary>
/// 第三方聲明的完整性：五個產品專案的套件鎖定檔中每個套件，以及網頁資產中會被打包進產品的套件，
/// 都要列在 <c>THIRD_PARTY_NOTICES.md</c> 中，版本一致。新增相依而忘了登記時這個測試失敗。
/// </summary>
public sealed class ThirdPartyNoticesTests
{
    private static readonly string Root = typeof(ThirdPartyNoticesTests).Assembly
        .GetCustomAttributes<AssemblyMetadataAttribute>()
        .Single(attribute => attribute.Key == "RepositoryRoot")
        .Value!;

    private static readonly string[] ProductProjects =
    [
        "MailDesk.Core",
        "MailDesk.Infrastructure",
        "MailDesk.Presentation",
        "MailDesk.DesignSystem",
        "MailDesk.Desktop",
    ];

    private static string Notices => File.ReadAllText(Path.Combine(Root, "THIRD_PARTY_NOTICES.md"));

    [Fact]
    public void Every_package_the_product_depends_on_is_listed_with_its_version()
    {
        string notices = Notices;
        Dictionary<string, string> packages = ProductPackages();

        Assert.NotEmpty(packages);
        List<string> missing = [];
        foreach ((string id, string version) in packages.OrderBy(entry => entry.Key, StringComparer.Ordinal))
        {
            if (!notices.Contains($"| {id} | {version} |", StringComparison.Ordinal))
            {
                missing.Add($"{id} {version}");
            }
        }

        Assert.True(
            missing.Count == 0,
            "These packages are not listed in THIRD_PARTY_NOTICES.md with their locked version; run scripts/New-ThirdPartyNotices.ps1."
                + Environment.NewLine
                + string.Join(Environment.NewLine, missing));
    }

    [Fact]
    public void Every_web_asset_that_is_bundled_into_the_product_is_listed_with_its_version()
    {
        string notices = Notices;
        Dictionary<string, string> packages = WebPackages();

        Assert.NotEmpty(packages);
        List<string> missing =
        [
            .. packages
                .Where(entry => !notices.Contains($"| {entry.Key} | {entry.Value} |", StringComparison.Ordinal))
                .Select(entry => $"{entry.Key} {entry.Value}")
                .Order(StringComparer.Ordinal),
        ];

        Assert.True(
            missing.Count == 0,
            "These web asset packages are bundled into the product but are not listed in THIRD_PARTY_NOTICES.md; run scripts/New-ThirdPartyNotices.ps1."
                + Environment.NewLine
                + string.Join(Environment.NewLine, missing));
    }

    /// <summary>每一列都要寫出授權；空白或 unknown 代表還沒有確認過。</summary>
    [Fact]
    public void Every_listed_component_states_a_licence()
    {
        List<string> problems = [];
        foreach (string line in Notices.Split('\n'))
        {
            if (!line.StartsWith("| ", StringComparison.Ordinal) || line.StartsWith("|---", StringComparison.Ordinal))
            {
                continue;
            }

            string[] cells = [.. line.Trim('|', ' ', '\r').Split('|', StringSplitOptions.TrimEntries)];
            if (cells.Length < 4 || cells[0] is "元件" or "內容")
            {
                continue;
            }

            if (string.IsNullOrWhiteSpace(cells[3]) || cells[3].Contains("unknown", StringComparison.OrdinalIgnoreCase))
            {
                problems.Add(cells[0]);
            }
        }

        Assert.True(problems.Count == 0, "These components have no licence: " + string.Join(", ", problems));
    }

    /// <summary>套件鎖定檔中的每個套件與它鎖定的版本（專案參考不是第三方元件）。</summary>
    private static Dictionary<string, string> ProductPackages()
    {
        Dictionary<string, string> packages = new(StringComparer.Ordinal);
        foreach (string project in ProductProjects)
        {
            string file = Path.Combine(Root, "src", project, "packages.lock.json");
            Assert.True(File.Exists(file), $"The package lock file is missing: src/{project}/packages.lock.json");

            using JsonDocument document = JsonDocument.Parse(File.ReadAllText(file));
            foreach (JsonProperty framework in document.RootElement.GetProperty("dependencies").EnumerateObject())
            {
                foreach (JsonProperty package in framework.Value.EnumerateObject())
                {
                    if (package.Value.GetProperty("type").GetString() == "Project")
                    {
                        continue;
                    }

                    string? version = package.Value.TryGetProperty("resolved", out JsonElement resolved)
                        ? resolved.GetString()
                        : package.Value.GetProperty("requested").GetString();
                    if (version is not null)
                    {
                        packages[package.Name] = version;
                    }
                }
            }
        }

        return packages;
    }

    /// <summary>網頁資產的鎖定檔中會被打包進產品的套件；只用於開發與測試的不算。</summary>
    private static Dictionary<string, string> WebPackages()
    {
        string file = Path.Combine(Root, "src", "web", "package-lock.json");
        Assert.True(File.Exists(file), "The web asset lock file is missing: src/web/package-lock.json");

        Dictionary<string, string> packages = new(StringComparer.Ordinal);
        using JsonDocument document = JsonDocument.Parse(File.ReadAllText(file));
        foreach (JsonProperty entry in document.RootElement.GetProperty("packages").EnumerateObject())
        {
            if (entry.Name.Length == 0
                || (entry.Value.TryGetProperty("dev", out JsonElement dev) && dev.GetBoolean())
                || (entry.Value.TryGetProperty("devOptional", out JsonElement devOptional) && devOptional.GetBoolean()))
            {
                continue;
            }

            const string Marker = "node_modules/";
            int index = entry.Name.LastIndexOf(Marker, StringComparison.Ordinal);
            if (index < 0 || !entry.Value.TryGetProperty("version", out JsonElement version))
            {
                continue;
            }

            packages[entry.Name[(index + Marker.Length)..]] = version.GetString()!;
        }

        return packages;
    }
}
