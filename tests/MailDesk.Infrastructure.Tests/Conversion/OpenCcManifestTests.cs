using System.Security.Cryptography;
using System.Text;
using System.Text.Json.Nodes;

namespace MailDesk.Infrastructure.Tests.Conversion;

public sealed class OpenCcManifestTests
{
    public static TheoryData<string> Directories => new()
    {
        OpenCcTesting.RepositoryOpenCcDirectory(),
        OpenCcInstallation.BuildOutputDirectory,
    };

    [Theory]
    [MemberData(nameof(Directories))]
    public void Every_file_matches_the_manifest_and_nothing_else_is_shipped(string directory)
    {
        JsonNode manifest = ReadManifest(directory);
        var listed = new List<string>();
        foreach (JsonNode? file in manifest["files"]!.AsArray())
        {
            string relative = file!["path"]!.GetValue<string>();
            string path = Path.Combine(directory, relative);
            listed.Add(relative);
            Assert.True(File.Exists(path), $"{relative} is listed in the manifest but missing");
            Assert.Equal(file["bytes"]!.GetValue<long>(), new FileInfo(path).Length);
            Assert.Equal(file["sha256"]!.GetValue<string>(), Sha256(File.ReadAllBytes(path)));
        }

        string[] present = [.. Directory.EnumerateFiles(directory, "*", SearchOption.AllDirectories)
            .Select(path => Path.GetRelativePath(directory, path).Replace('\\', '/'))
            .Where(path => path != "manifest.json")
            .Order(StringComparer.Ordinal)];
        Assert.Equal(present, listed);
    }

    [Fact]
    public void The_manifest_records_the_pinned_source_and_a_library_that_depends_only_on_kernel32()
    {
        JsonNode manifest = ReadManifest(OpenCcTesting.RepositoryOpenCcDirectory());

        Assert.Equal("1.4.2", manifest["opencc"]!["version"]!.GetValue<string>());
        Assert.Equal("ver.1.4.2", manifest["opencc"]!["tag"]!.GetValue<string>());
        Assert.Equal("025f371dc76b598d77384fbdab90c937471844d8", manifest["opencc"]!["commit"]!.GetValue<string>());
        Assert.Equal(["KERNEL32.dll"], manifest["libraryDependents"]!.AsArray().Select(node => node!.GetValue<string>()));
        Assert.Contains("opencc_open_w", manifest["libraryExports"]!.AsArray().Select(node => node!.GetValue<string>()));
        string[] roles = [.. manifest["files"]!.AsArray().Select(file => file!["role"]!.GetValue<string>()).Distinct().Order(StringComparer.Ordinal)];
        Assert.Equal(["config", "dictionary", "library", "license"], roles);
    }

    [Fact]
    public void The_versions_are_derived_from_the_build_parameters_and_the_dictionary_hashes()
    {
        JsonNode manifest = ReadManifest(OpenCcTesting.RepositoryOpenCcDirectory());

        string dictionaryLines = string.Concat(manifest["files"]!.AsArray()
            .Where(file => file!["role"]!.GetValue<string>() is "dictionary" or "config")
            .Select(file => $"{file!["path"]!.GetValue<string>()}\t{file["sha256"]!.GetValue<string>()}\n"));
        Assert.Equal("1.4.2+" + Sha256(Encoding.UTF8.GetBytes(dictionaryLines))[..16], manifest["dictionaryVersion"]!.GetValue<string>());
        Assert.Matches("^1\\.4\\.2\\+[0-9a-f]{12}$", manifest["engineVersion"]!.GetValue<string>());
    }

    private static JsonNode ReadManifest(string directory) =>
        JsonNode.Parse(File.ReadAllText(Path.Combine(directory, "manifest.json")))!;

    private static string Sha256(byte[] bytes) => Convert.ToHexStringLower(SHA256.HashData(bytes));
}
