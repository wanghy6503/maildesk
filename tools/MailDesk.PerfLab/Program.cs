using System.Diagnostics;
using System.Reflection;
using System.Runtime.InteropServices;
using MailDesk.PerfLab;
using MailDesk.PerfLab.Scenarios;
using Microsoft.Data.Sqlite;

Scenario[] scenarios =
[
    new("sqlite-environment", "SQLite build and FTS5 capabilities", EnvironmentScenario.Run),
    new("fts-correctness", "Search correctness on hand-written cases", CorrectnessScenario.Run),
    new("fts-index-build", "Corpus and index build", IndexBuildScenario.Run),
    new("fts-query-latency", "Query latency and result correctness", QueryLatencyScenario.Run),
    new("fts-incremental-update", "Per-message insert, update and delete cost", IncrementalUpdateScenario.Run),
    new("wal-single-writer", "WAL single writer throughput and concurrent reader latency", WalScenario.Run),
    new("storage-synthetic-write", "Product storage write throughput with synthetic profiles", SyntheticWriteScenario.Run),

    // 讀取模型的實作由工廠決定；換成 SQLite 的實作時只改這一行
    new("storage-read-model", "Read model: folder pane counts and thread list pages", (c, s) => ReadModelScenario.Run(c, s, StorageReadModel.Open)),
];

LabOptions options;
try
{
    options = LabOptions.Parse(args);
}
catch (Exception e) when (e is ArgumentException or FormatException)
{
    Console.Error.WriteLine(e.Message);
    return 2;
}

string perfDirectory = Path.Combine(ArtifactsPath(), "perf");
string workDirectory = Path.Combine(perfDirectory, "work-" + Environment.ProcessId);
Directory.CreateDirectory(workDirectory);

var report = new Report();
DescribeEnvironment(report, options);
var context = new LabContext(options, workDirectory);
long started = Stopwatch.GetTimestamp();
int exitCode = 0;
try
{
    foreach (Scenario scenario in scenarios)
    {
        LabContext.Progress($"Scenario {scenario.Name}");
        ReportSection section = report.Section(scenario.Name, scenario.Title);
        long scenarioStarted = Stopwatch.GetTimestamp();
        scenario.Run(context, section);
        section.DurationSeconds = Stopwatch.GetElapsedTime(scenarioStarted).TotalSeconds;
    }
}
catch (Exception e) when (e is SqliteException or InvalidOperationException or IOException)
{
    Console.Error.WriteLine($"PerfLab failed: {e}");
    exitCode = 1;
}
finally
{
    SqliteConnection.ClearAllPools();
    Directory.Delete(workDirectory, recursive: true);
}

report.DurationSeconds = Stopwatch.GetElapsedTime(started).TotalSeconds;
(string markdown, string json) = report.Write(perfDirectory);
LabContext.Progress($"Report written to {markdown} and {json}");
return exitCode;

static string ArtifactsPath()
{
    // 建置時寫入的 artifacts 目錄；未提供時退回存放庫根目錄的 artifacts
    string? configured = typeof(Report).Assembly.GetCustomAttributes<AssemblyMetadataAttribute>()
        .FirstOrDefault(a => a.Key == "ArtifactsPath")?.Value;
    return string.IsNullOrWhiteSpace(configured)
        ? Path.GetFullPath(Path.Combine(AppContext.BaseDirectory, "..", "..", "..", "..", "artifacts"))
        : Path.GetFullPath(configured);
}

static void DescribeEnvironment(Report report, LabOptions options)
{
    report.Environment["Machine"] = $"{ProcessorName()}, {Environment.ProcessorCount} logical processors, "
        + $"{GC.GetGCMemoryInfo().TotalAvailableMemoryBytes / (1024 * 1024 * 1024)} GB RAM visible to .NET";
    report.Environment["OS"] = RuntimeInformation.OSDescription;
    report.Environment["Runtime"] = $"{RuntimeInformation.FrameworkDescription} {RuntimeInformation.ProcessArchitecture}";
#if DEBUG
    report.Environment["Build"] = "Debug (timings are not representative)";
#else
    report.Environment["Build"] = "Release";
#endif
    report.Environment["Microsoft.Data.Sqlite"] = InformationalVersion(typeof(SqliteConnection).Assembly);
    report.Environment["SQLitePCLRaw.core"] = InformationalVersion(typeof(SQLitePCL.raw).Assembly);
    report.Environment["Options"] = $"sizes={string.Join(",", options.Sizes)}, full={options.Full}, seed={options.Seed}";
    report.Environment["Arguments"] = Environment.CommandLine;
}

static string InformationalVersion(Assembly assembly) =>
    assembly.GetCustomAttribute<AssemblyInformationalVersionAttribute>()?.InformationalVersion ?? assembly.GetName().Version?.ToString() ?? "?";

static string ProcessorName()
{
    if (OperatingSystem.IsWindows())
    {
        using Microsoft.Win32.RegistryKey? key = Microsoft.Win32.Registry.LocalMachine.OpenSubKey(@"HARDWARE\DESCRIPTION\System\CentralProcessor\0");
        if (key?.GetValue("ProcessorNameString") is string name)
        {
            return name.Trim();
        }
    }

    return RuntimeInformation.ProcessArchitecture.ToString();
}
