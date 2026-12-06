using System.Text.Json.Nodes;
using MailDesk.Core.Conversion;
using MailDesk.Infrastructure.Conversion;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Abstractions;

namespace MailDesk.Infrastructure.Tests.Conversion;

public sealed class OpenCcReliabilityTests
{
    private const string Sample = "她的头发很长，皇后后来发现内存不够，鼠标也坏了。";
    private const string ConvertedSample = "她的頭髮很長，皇后後來發現記憶體不夠，滑鼠也壞了。";

    [Fact]
    public void An_installation_path_with_chinese_characters_and_spaces_loads_and_converts()
    {
        using OpenCcInstallation installation = OpenCcInstallation.Create();
        using OpenCcChineseConverter converter = installation.CreateConverter();
        Assert.Contains("測試 ", installation.Directory, StringComparison.Ordinal);

        ChineseConversionResult result = converter.Convert(Sample, ChineseConversionMode.TaiwanPhrases);

        Assert.Equal(new ChineseConversionResult(ConvertedSample, Converted: true), result);
        Assert.Equal(ChineseConverterState.Available, converter.Status.State);
        // 程序中唯一的一份 DLL 是從含中文與空白的路徑載入的（每個測試的安裝都在這樣的路徑下）
        Assert.Contains(OpenCcTesting.LoadedLibraries(), path => path.StartsWith(OpenCcInstallation.Root, StringComparison.OrdinalIgnoreCase));
    }

    [Fact]
    public async Task A_loaded_engine_reports_the_versions_from_the_manifest()
    {
        using OpenCcInstallation installation = OpenCcInstallation.Create();
        using OpenCcChineseConverter converter = installation.CreateConverter();
        JsonNode manifest = JsonNode.Parse(File.ReadAllText(installation.PathOf("manifest.json")))!;

        ChineseConverterStatus status = await converter.EnsureLoadedAsync(TestContext.Current.CancellationToken);

        Assert.Equal(ChineseConverterState.Available, status.State);
        Assert.Equal(ChineseConverterFailure.None, status.Failure);
        Assert.Equal(manifest["engineVersion"]!.GetValue<string>(), status.EngineVersion);
        Assert.Equal(manifest["dictionaryVersion"]!.GetValue<string>(), status.DictionaryVersion);
        Assert.Same(status, converter.Status);
    }

    [Fact]
    public void Off_never_loads_the_engine_even_when_the_installation_is_broken()
    {
        using OpenCcInstallation installation = OpenCcInstallation.Create();
        File.Delete(installation.PathOf("opencc.dll"));
        using OpenCcChineseConverter converter = installation.CreateConverter();
        int changes = 0;
        converter.StatusChanged += (_, _) => Interlocked.Increment(ref changes);

        for (int round = 0; round < 3; round++)
        {
            Assert.Equal(new ChineseConversionResult(Sample, Converted: false), converter.Convert(Sample, ChineseConversionMode.Off));
        }

        // 嘗試載入就會因為缺少 DLL 而變成無法使用；狀態仍是未載入，表示從未嘗試
        Assert.Same(ChineseConverterStatus.NotLoaded, converter.Status);
        Assert.Equal(0, changes);
    }

    [Fact]
    public void Off_with_a_valid_installation_does_not_load_its_library()
    {
        using OpenCcInstallation installation = OpenCcInstallation.Create();
        using OpenCcChineseConverter converter = installation.CreateConverter();

        converter.Convert(Sample, ChineseConversionMode.Off);

        Assert.Equal(ChineseConverterState.NotLoaded, converter.Status.State);
        Assert.False(installation.LibraryIsLoaded());
    }

    [Theory]
    [InlineData("STFlat.ocd2", ChineseConverterFailure.FileMissing)]
    [InlineData("s2twp.json", ChineseConverterFailure.FileMissing)]
    [InlineData("opencc.dll", ChineseConverterFailure.FileMissing)]
    [InlineData("manifest.json", ChineseConverterFailure.ManifestInvalid)]
    public void A_missing_file_makes_the_engine_unavailable_without_calling_it(string file, ChineseConverterFailure failure)
    {
        using OpenCcInstallation installation = OpenCcInstallation.Create();
        File.Delete(installation.PathOf(file));

        AssertUnavailableWithoutLoading(installation, failure);
    }

    [Theory]
    [InlineData("STPhrasesMerged.ocd2")]
    [InlineData("TWPFlat.ocd2")]
    [InlineData("s2tw.json")]
    [InlineData("opencc.dll")]
    public void A_tampered_file_of_the_same_size_makes_the_engine_unavailable_without_calling_it(string file)
    {
        using OpenCcInstallation installation = OpenCcInstallation.Create();
        byte[] bytes = File.ReadAllBytes(installation.PathOf(file));
        bytes[bytes.Length / 2] ^= 0x20;
        File.WriteAllBytes(installation.PathOf(file), bytes);

        AssertUnavailableWithoutLoading(installation, ChineseConverterFailure.FileMismatch);
    }

    [Fact]
    public void A_truncated_dictionary_makes_the_engine_unavailable_without_calling_it()
    {
        using OpenCcInstallation installation = OpenCcInstallation.Create();
        byte[] bytes = File.ReadAllBytes(installation.PathOf("STFlat.ocd2"));
        File.WriteAllBytes(installation.PathOf("STFlat.ocd2"), bytes[..(bytes.Length / 2)]);

        AssertUnavailableWithoutLoading(installation, ChineseConverterFailure.FileMismatch);
    }

    [Theory]
    [InlineData("{ not json")]
    [InlineData("""{ "schemaVersion": 2 }""")]
    [InlineData("""{ "schemaVersion": 1, "engineVersion": "x", "dictionaryVersion": "y", "library": "opencc.dll", "configs": { "s2tw": "s2tw.json", "s2twp": "s2twp.json" }, "files": [] }""")]
    public void An_invalid_manifest_makes_the_engine_unavailable(string manifest)
    {
        using OpenCcInstallation installation = OpenCcInstallation.Create();
        File.WriteAllText(installation.PathOf("manifest.json"), manifest);

        AssertUnavailableWithoutLoading(installation, ChineseConverterFailure.ManifestInvalid);
    }

    [Fact]
    public void A_manifest_entry_outside_the_installation_directory_is_rejected()
    {
        using OpenCcInstallation installation = OpenCcInstallation.Create();
        string path = installation.PathOf("manifest.json");
        JsonNode manifest = JsonNode.Parse(File.ReadAllText(path))!;
        manifest["files"]!.AsArray().Add(new JsonObject { ["path"] = "../outside.ocd2", ["role"] = "dictionary", ["bytes"] = 1, ["sha256"] = "00" });
        File.WriteAllText(path, manifest.ToJsonString());

        AssertUnavailableWithoutLoading(installation, ChineseConverterFailure.ManifestInvalid);
    }

    [Fact]
    public async Task After_a_failure_the_engine_is_not_retried_automatically_but_an_explicit_retry_recovers()
    {
        using OpenCcInstallation installation = OpenCcInstallation.Create();
        string dictionary = installation.PathOf("TWFlat.ocd2");
        string moved = dictionary + ".moved";
        File.Move(dictionary, moved);
        using OpenCcChineseConverter converter = installation.CreateConverter();
        int changes = 0;
        converter.StatusChanged += (_, _) => Interlocked.Increment(ref changes);

        Assert.Equal(new ChineseConversionResult(Sample, Converted: false), converter.Convert(Sample, ChineseConversionMode.TaiwanCharacters));
        Assert.Equal(ChineseConverterFailure.FileMissing, converter.Status.Failure);

        File.Move(moved, dictionary);
        Assert.Equal(new ChineseConversionResult(Sample, Converted: false), converter.Convert(Sample, ChineseConversionMode.TaiwanPhrases));
        Assert.Equal(ChineseConverterFailure.FileMissing, (await converter.EnsureLoadedAsync(TestContext.Current.CancellationToken)).Failure);

        ChineseConverterStatus retried = await converter.RetryAsync(TestContext.Current.CancellationToken);

        Assert.Equal(ChineseConverterState.Available, retried.State);
        Assert.Equal(ConvertedSample, converter.Convert(Sample, ChineseConversionMode.TaiwanPhrases).Text);
        Assert.Equal(2, Volatile.Read(ref changes));
    }

    [Fact]
    public async Task When_the_engine_refuses_to_create_a_converter_the_message_is_kept_out_of_the_log()
    {
        using OpenCcInstallation installation = OpenCcInstallation.Create();
        string config = installation.PathOf("s2twp.json");
        string original = File.ReadAllText(config);
        File.WriteAllText(config, original[..(original.Length / 2)]);
        installation.RewriteManifest();
        var logger = new ListLogger<OpenCcChineseConverter>();
        using OpenCcChineseConverter converter = installation.CreateConverter(logger);

        ChineseConversionResult result = converter.Convert(Sample, ChineseConversionMode.TaiwanCharacters);

        Assert.Equal(new ChineseConversionResult(Sample, Converted: false), result);
        ChineseConverterStatus status = converter.Status;
        Assert.Equal(ChineseConverterState.Unavailable, status.State);
        Assert.Equal(ChineseConverterFailure.CreateFailed, status.Failure);
        Assert.False(string.IsNullOrEmpty(status.EngineMessage));
        Assert.NotNull(status.EngineVersion);
        (LogLevel level, string message) = Assert.Single(logger.Entries);
        Assert.Equal(LogLevel.Warning, level);
        Assert.Contains(nameof(ChineseConverterFailure.CreateFailed), message, StringComparison.Ordinal);
        Assert.Contains(status.EngineVersion, message, StringComparison.Ordinal);
        Assert.DoesNotContain(status.EngineMessage, message, StringComparison.Ordinal);
        Assert.DoesNotContain(OpenCcInstallation.Root, message, StringComparison.OrdinalIgnoreCase);
        Assert.DoesNotContain("王小明", message, StringComparison.Ordinal);

        File.WriteAllText(config, original);
        installation.RewriteManifest();
        Assert.Equal(ChineseConverterState.Available, (await converter.RetryAsync(TestContext.Current.CancellationToken)).State);
    }

    [Fact]
    public void Converted_text_never_appears_in_the_log()
    {
        using OpenCcInstallation installation = OpenCcInstallation.Create();
        var logger = new ListLogger<OpenCcChineseConverter>();
        using OpenCcChineseConverter converter = installation.CreateConverter(logger);

        converter.Convert(Sample, ChineseConversionMode.TaiwanPhrases);
        converter.Convert(Sample, ChineseConversionMode.TaiwanCharacters);

        (LogLevel level, string message) = Assert.Single(logger.Entries);
        Assert.Equal(LogLevel.Information, level);
        Assert.DoesNotContain("头发", message, StringComparison.Ordinal);
        Assert.DoesNotContain("頭髮", message, StringComparison.Ordinal);
        Assert.DoesNotContain(OpenCcInstallation.Root, message, StringComparison.OrdinalIgnoreCase);
    }

    [Fact]
    public void Concurrent_first_conversions_share_a_single_load()
    {
        using OpenCcInstallation installation = OpenCcInstallation.Create();
        var logger = new ListLogger<OpenCcChineseConverter>();
        using OpenCcChineseConverter converter = installation.CreateConverter(logger);

        string[] results = new string[8];
        Parallel.For(0, results.Length, index => results[index] = converter.Convert(Sample, ChineseConversionMode.TaiwanPhrases).Text);

        Assert.All(results, text => Assert.Equal(ConvertedSample, text));
        Assert.Single(logger.Entries);
    }

    [Fact]
    public void After_disposal_conversions_return_the_original_text()
    {
        using OpenCcInstallation installation = OpenCcInstallation.Create();
        OpenCcChineseConverter converter = installation.CreateConverter();
        Assert.True(converter.Convert(Sample, ChineseConversionMode.TaiwanPhrases).Converted);

        converter.Dispose();

        Assert.Equal(new ChineseConversionResult(Sample, Converted: false), converter.Convert(Sample, ChineseConversionMode.TaiwanPhrases));
    }

    [Fact]
    public void The_registration_uses_the_opencc_directory_of_the_application_and_does_not_load_it()
    {
        using ServiceProvider provider = new ServiceCollection()
            .AddSingleton(typeof(ILogger<>), typeof(NullLogger<>))
            .AddChineseConversion()
            .BuildServiceProvider();

        IChineseConverter converter = provider.GetRequiredService<IChineseConverter>();

        Assert.IsType<OpenCcChineseConverter>(converter);
        Assert.Same(converter, provider.GetRequiredService<IChineseConverter>());
        Assert.Equal(ChineseConverterState.NotLoaded, converter.Status.State);
        Assert.True(File.Exists(Path.Combine(OpenCcInstallation.BuildOutputDirectory, "manifest.json")));
    }

    private static void AssertUnavailableWithoutLoading(OpenCcInstallation installation, ChineseConverterFailure failure)
    {
        var logger = new ListLogger<OpenCcChineseConverter>();
        using OpenCcChineseConverter converter = installation.CreateConverter(logger);

        ChineseConversionResult result = converter.Convert(Sample, ChineseConversionMode.TaiwanPhrases);

        Assert.Equal(new ChineseConversionResult(Sample, Converted: false), result);
        Assert.Equal(ChineseConverterState.Unavailable, converter.Status.State);
        Assert.Equal(failure, converter.Status.Failure);
        Assert.Null(converter.Status.EngineMessage);
        Assert.False(installation.LibraryIsLoaded());
        (LogLevel level, string message) = Assert.Single(logger.Entries);
        Assert.Equal(LogLevel.Warning, level);
        Assert.Contains(failure.ToString(), message, StringComparison.Ordinal);
        Assert.DoesNotContain(OpenCcInstallation.Root, message, StringComparison.OrdinalIgnoreCase);
    }
}
