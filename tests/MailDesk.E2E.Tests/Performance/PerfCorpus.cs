using System.Diagnostics;
using System.Globalization;
using MailDesk.Core.Mailbox;
using MailDesk.Core.Search;
using MailDesk.E2E.Tests.Harness;
using MailDesk.Infrastructure.Profiles;
using MailDesk.Infrastructure.Storage;
using MailDesk.Infrastructure.Storage.SavedSearches;
using Microsoft.Data.Sqlite;
using Microsoft.Extensions.Logging.Abstractions;

namespace MailDesk.E2E.Tests.Performance;

/// <summary>
/// 量測共用的資料集：兩個帳號、一萬封郵件，由合成資料產生器以產品的寫入路徑建立（內文與全文索引都在其中）。
/// 產生一次之後留在建置輸出目錄下，之後的執行直接沿用；每次啟動把它複製成一份新的設定檔目錄，
/// 所以每次量測看到的資料完全相同，而且不會互相影響。
/// </summary>
internal static class PerfCorpus
{
    public const int MessageCount = 10_000;
    public const int AccountCount = 2;
    public const int Seed = 1;

    /// <summary>量測用的查詢：常見字、罕見字、兩個詞與沒有結果；名稱同時是已儲存搜尋的名稱。</summary>
    public static readonly (string Name, string Query)[] Queries =
    [
        ("常見字", "會議"),
        ("罕見字", "門禁卡"),
        ("兩個詞", "會議 invoice"),
        ("沒有結果", "麒麟獸"),
    ];

    private static readonly TimeSpan GenerateTimeout = TimeSpan.FromMinutes(20);
    private static readonly Lock Gate = new();

    private static string? _master;

    /// <summary>資料集的母本目錄；第一次呼叫時產生。</summary>
    public static string Master
    {
        get
        {
            lock (Gate)
            {
                return _master ??= Generate();
            }
        }
    }

    /// <summary>把母本複製進一個全新的設定檔目錄，並寫入介面設定與量測用的已儲存搜尋。</summary>
    public static void Prepare(string profileDirectory)
    {
        CopyDirectory(Master, profileDirectory);
        ProfileSettings.InChinese().ManualMarkRead().Window(40, 40, 1440, 900).WriteTo(profileDirectory);
        SaveSearches(profileDirectory);
    }

    /// <summary>存放庫根目錄：測試組件在建置輸出中，往上找到方案檔；輸出目錄被改道時以環境變數指定。</summary>
    public static string RepositoryRoot()
    {
        if (Environment.GetEnvironmentVariable("MAILDESK_REPOSITORY_ROOT") is { Length: > 0 } configured)
        {
            return configured;
        }

        for (DirectoryInfo? directory = new(AppContext.BaseDirectory); directory is not null; directory = directory.Parent)
        {
            if (File.Exists(Path.Combine(directory.FullName, "MailDesk.slnx")))
            {
                return directory.FullName;
            }
        }

        throw new InvalidOperationException(
            "The repository root was not found above the test assembly; set MAILDESK_REPOSITORY_ROOT to it.");
    }

    private static string Generate()
    {
        string directory = Path.Combine(
            BuildOutput.ArtifactsPath,
            "perf",
            "corpus",
            string.Create(CultureInfo.InvariantCulture, $"{AccountCount}x{MessageCount}-seed{Seed}"));
        if (File.Exists(Path.Combine(directory, "mail.db")))
        {
            return directory;
        }

        string root = RepositoryRoot();
        var startInfo = new ProcessStartInfo("dotnet")
        {
            UseShellExecute = false,
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            WorkingDirectory = root,
        };
        foreach (string argument in new[]
        {
            "run", "--project", Path.Combine(root, "tools", "MailDesk.SyntheticMail"), "-c", "Release", "--",
            "--profile", directory,
            "--messages", MessageCount.ToString(CultureInfo.InvariantCulture),
            "--accounts", AccountCount.ToString(CultureInfo.InvariantCulture),
            "--seed", Seed.ToString(CultureInfo.InvariantCulture),
            "--overwrite",
        })
        {
            startInfo.ArgumentList.Add(argument);
        }

        using Process process = Process.Start(startInfo)
            ?? throw new InvalidOperationException("Process.Start returned no process for the synthetic mail generator.");
        Task<string> output = process.StandardOutput.ReadToEndAsync();
        Task<string> error = process.StandardError.ReadToEndAsync();
        if (!process.WaitForExit(GenerateTimeout))
        {
            process.Kill(entireProcessTree: true);
            throw new TimeoutException($"The synthetic mail generator did not finish within {GenerateTimeout.TotalMinutes:0} minutes.");
        }

        process.WaitForExit();
        if (process.ExitCode != 0)
        {
            throw new InvalidOperationException(
                $"The synthetic mail generator exited with code {process.ExitCode}: {error.GetAwaiter().GetResult()}");
        }

        TestContext.Current.TestOutputHelper?.WriteLine(output.GetAwaiter().GetResult());
        return directory;
    }

    /// <summary>以產品的已儲存搜尋寫入量測用的四個查詢，範圍都是所有郵件。</summary>
    private static void SaveSearches(string profileDirectory)
    {
        ProfileLayout layout = ProfileLayout.Resolve(profileDirectory);
        var connections = new StorageConnectionFactory(layout.DatabaseFile);
        using (var reader = new StorageReader(connections))
        using (var writer = new StorageWriter(connections, [], TimeProvider.System, NullLogger<StorageWriter>.Instance))
        {
            var store = new StorageSavedSearches(reader, writer, TimeProvider.System);
            foreach ((string name, string query) in Queries)
            {
                string text = SearchQueryParser.Parse(query).Query?.ToQueryText()
                    ?? throw new InvalidOperationException($"The measurement query '{query}' did not parse.");
                store.CreateAsync(name, text, new MailboxView(MailboxViewKind.AllMail), TestContext.Current.CancellationToken)
                    .GetAwaiter().GetResult();
            }
        }

        SqliteConnection.ClearAllPools();
    }

    private static void CopyDirectory(string source, string destination)
    {
        Directory.CreateDirectory(destination);
        foreach (string file in Directory.GetFiles(source))
        {
            File.Copy(file, Path.Combine(destination, Path.GetFileName(file)), overwrite: true);
        }

        foreach (string child in Directory.GetDirectories(source))
        {
            CopyDirectory(child, Path.Combine(destination, Path.GetFileName(child)));
        }
    }
}
