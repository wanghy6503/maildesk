using MailDesk.SyntheticMail;

namespace MailDesk.Infrastructure.Tests.SyntheticMail;

/// <summary>同一組參數產生的資料完全相同；命令列拒絕覆寫既有的資料，除非明確要求。</summary>
public sealed class SyntheticMailDeterminismTests
{
    [Fact]
    public async Task Same_parameters_produce_the_same_data_and_the_same_database_bytes()
    {
        using var profile = new SyntheticProfile();
        SyntheticMailResult first = await profile.GenerateAsync(400, seed: 3, name: "first");
        SyntheticMailResult second = await profile.GenerateAsync(400, seed: 3, name: "second");

        // 先比較位元組：計算指紋的唯讀連線會在旁邊留下空的 WAL 與共用記憶體檔，但不改變資料庫檔案
        Assert.Equal(File.ReadAllBytes(first.Profile.DatabaseFile), File.ReadAllBytes(second.Profile.DatabaseFile));
        Assert.Equal(ProfileDigest.Compute(first.Profile.Root), ProfileDigest.Compute(second.Profile.Root));
        Assert.Equal(first.ContentFiles, second.ContentFiles);
    }

    [Fact]
    public async Task A_different_seed_produces_different_data()
    {
        using var profile = new SyntheticProfile();
        SyntheticMailResult first = await profile.GenerateAsync(200, seed: 3, name: "first");
        SyntheticMailResult second = await profile.GenerateAsync(200, seed: 4, name: "second");

        Assert.NotEqual(ProfileDigest.Compute(first.Profile.Root), ProfileDigest.Compute(second.Profile.Root));
        SyntheticProfile.AssertConsistent(second);
    }

    [Fact]
    public async Task Command_refuses_a_profile_with_data_unless_overwrite_is_given()
    {
        using var profile = new SyntheticProfile();
        string target = profile.Directory("cli");
        string[] arguments = ["--profile", target, "--messages", "60", "--seed", "5", "--accounts", "4"];

        Assert.Equal(SyntheticMailCommand.Succeeded, await RunAsync(arguments));
        string digest = ProfileDigest.Compute(target);

        var error = new StringWriter();
        Assert.Equal(SyntheticMailCommand.Refused, await RunAsync(["--profile", target, "--messages", "30"], error));
        Assert.Contains("--overwrite", error.ToString(), StringComparison.Ordinal);
        Assert.Equal(digest, ProfileDigest.Compute(target));

        Assert.Equal(SyntheticMailCommand.Succeeded, await RunAsync([.. arguments, "--overwrite"]));
        Assert.Equal(digest, ProfileDigest.Compute(target));
    }

    [Fact]
    public async Task Overwrite_leaves_a_directory_alone_when_it_holds_files_that_are_not_part_of_a_profile()
    {
        using var profile = new SyntheticProfile();
        string target = profile.Directory("documents");
        Directory.CreateDirectory(target);
        string unrelated = Path.Combine(target, "notes.txt");
        await File.WriteAllTextAsync(unrelated, "keep me", TestContext.Current.CancellationToken);

        var error = new StringWriter();
        Assert.Equal(SyntheticMailCommand.Refused, await RunAsync(["--profile", target, "--messages", "10", "--overwrite"], error));
        Assert.Contains("notes.txt", error.ToString(), StringComparison.Ordinal);
        Assert.Equal(["notes.txt"], Directory.GetFileSystemEntries(target).Select(Path.GetFileName));
    }

    [Theory]
    [InlineData("--messages", "10")]
    [InlineData("--profile", "x", "--messages", "many")]
    [InlineData("--profile", "x", "--accounts", "0")]
    [InlineData("--profile", "x", "--colour", "blue")]
    public async Task Command_rejects_missing_or_invalid_arguments(params string[] arguments)
    {
        var error = new StringWriter();
        Assert.Equal(SyntheticMailCommand.Refused, await RunAsync(arguments, error));
        Assert.Contains("Usage:", error.ToString(), StringComparison.Ordinal);
    }

    private static Task<int> RunAsync(string[] arguments, StringWriter? error = null) =>
        SyntheticMailCommand.RunAsync(arguments, TextWriter.Null, error ?? new StringWriter(), TestContext.Current.CancellationToken);
}

/// <summary>
/// 一萬與十萬封的資料集以從頭計算核對。產生與核對要數十秒到數分鐘，只在明確要求時執行：
/// <c>dotnet test --project tests/MailDesk.Infrastructure.Tests -- --filter-class "*SyntheticMailScaleTests" --explicit only</c>。
/// </summary>
public sealed class SyntheticMailScaleTests
{
    [Fact(Explicit = true)]
    public Task Ten_thousand_messages_match_the_from_scratch_computation() => GenerateAndVerifyAsync(10_000);

    [Fact(Explicit = true)]
    public Task One_hundred_thousand_messages_match_the_from_scratch_computation() => GenerateAndVerifyAsync(100_000);

    private static async Task GenerateAndVerifyAsync(int messages)
    {
        using var profile = new SyntheticProfile();
        SyntheticMailResult result = await profile.GenerateAsync(messages, seed: 1);
        TestContext.Current.TestOutputHelper?.WriteLine(
            $"{result.Messages} messages, {result.Placements} copies, {result.Threads} threads, {result.ContentFiles} content files: {result.Elapsed.TotalSeconds:F1} s");
        SyntheticProfile.AssertConsistent(result);
    }
}
