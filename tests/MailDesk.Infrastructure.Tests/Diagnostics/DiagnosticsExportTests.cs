using System.IO.Compression;
using System.Runtime.Versioning;
using System.Text;
using System.Text.Json.Nodes;
using Dapper;
using MailDesk.Core.Diagnostics;
using MailDesk.Core.Mailbox;
using MailDesk.Infrastructure.Diagnostics;
using MailDesk.Infrastructure.Logging;
using MailDesk.Infrastructure.Settings;
using MailDesk.Infrastructure.Tests.Backup;
using Microsoft.Data.Sqlite;
using Microsoft.Extensions.Logging.Abstractions;
using Serilog.Core;
using Serilog.Events;

namespace MailDesk.Infrastructure.Tests.Diagnostics;

/// <summary>
/// 診斷匯出：一個有機密（機密儲存與設定檔中的參照）、郵件的主旨與位址（資料庫與未遮罩的舊日誌）、AI 提示詞與所有設定區段的設定檔，
/// 匯出的每個檔案都找不到它們；位址清單以數量出現。
/// </summary>
[SupportedOSPlatform("windows")]
public sealed class DiagnosticsExportTests : IAsyncLifetime
{
    private BackupTestProfile _profile = null!;

    public async ValueTask InitializeAsync() => _profile = await BackupTestProfile.CreateAsync(messages: 12);

    public ValueTask DisposeAsync()
    {
        _profile.Dispose();
        return ValueTask.CompletedTask;
    }

    [Fact]
    public async Task No_file_in_the_export_contains_secrets_subjects_addresses_or_prompts()
    {
        CancellationToken cancellationToken = TestContext.Current.CancellationToken;
        (string subject, string accountAddress) = ReadMailData();
        string unmaskedAddress = "zhang.wei.private@example.com";
        File.WriteAllText(_profile.Profile.SettingsFile, DiagnosticsSettingsFile.Json.Replace(DiagnosticsSettingsFile.ApiKeyReference, _profile.Secret.Value, StringComparison.Ordinal));

        // 舊版本留下、沒有遮罩的日誌：位址、權杖與機密的明文
        Directory.CreateDirectory(_profile.Profile.LogsDirectory);
        string oldLog = Path.Combine(_profile.Profile.LogsDirectory, "maildesk-20261205.log");
        File.WriteAllText(
            oldLog,
            $"2026-12-05 10:00:00.000 +08:00 [WRN] Sync Login for {unmaskedAddress} failed: refresh_token={_profile.SecretValue}\r\n"
            + $"2026-12-05 10:00:01.000 +08:00 [WRN] Http Authorization: Bearer {_profile.SecretValue}\r\n"
            + $"2026-12-05 10:00:02.000 +08:00 [INF] Account {accountAddress} round completed\r\n");
        File.SetLastWriteTimeUtc(oldLog, DateTime.UtcNow.AddDays(-2));
        string expiredLog = Path.Combine(_profile.Profile.LogsDirectory, "maildesk-20261101.log");
        File.WriteAllText(expiredLog, "expired entry\r\n");
        File.SetLastWriteTimeUtc(expiredLog, DateTime.UtcNow.AddDays(-10));
        File.WriteAllText(Path.Combine(_profile.Profile.LogsDirectory, "notes.txt"), unmaskedAddress);

        string destination = _profile.PathIn("diagnostics.zip");
        var level = new LoggingLevelSwitch(LogEventLevel.Debug);
        DiagnosticsExportService service = CreateService(new FakeAccounts(new Account(new AccountId(1), "Work", accountAddress, 1)));
        DiagnosticsExportPlan plan;
        DiagnosticsExportResult result;

        // 今天的日誌由執行中的日誌開著
        using (Logger logger = FileLogging.Create(_profile.Profile, level))
        {
            logger.Information("Export requested by {Address}", unmaskedAddress);
            logger.Debug("Verbose detail for subject {Subject}", "Debug-marker");
            plan = await service.PlanAsync(cancellationToken);
            result = await service.ExportAsync(destination, cancellationToken);
        }

        Assert.Equal(
            [DiagnosticsExportPart.Environment, DiagnosticsExportPart.HealthCheck, DiagnosticsExportPart.Logs, DiagnosticsExportPart.Settings, DiagnosticsExportPart.DatabaseStatistics],
            plan.Parts);
        Assert.Equal(2, plan.LogFiles);
        Assert.Equal(destination, result.FilePath);

        Dictionary<string, string> entries = Entries(destination);
        string today = Assert.Single(entries.Keys, name => name.StartsWith("logs/", StringComparison.Ordinal) && name != "logs/maildesk-20261205.log");
        Assert.Equal(
            ["database.json", "environment.json", "health-check.json", "logs/maildesk-20261205.log", today, "settings.json"],
            entries.Keys.Order(StringComparer.Ordinal));

        string[] forbidden =
        [
            _profile.SecretValue,
            _profile.Secret.Value,
            DiagnosticsSettingsFile.McpTokenReference,
            DiagnosticsSettingsFile.PromptFragment,
            DiagnosticsSettingsFile.CustomActionName,
            subject,
            accountAddress,
            accountAddress[..accountAddress.IndexOf('@', StringComparison.Ordinal)] + "@",
            unmaskedAddress,
            "zhang.wei.private",
            .. DiagnosticsSettingsFile.Sensitive.Where(value => value != DiagnosticsSettingsFile.ApiKeyReference),
        ];
        foreach ((string name, string content) in entries)
        {
            foreach (string value in forbidden)
            {
                Assert.False(content.Contains(value, StringComparison.OrdinalIgnoreCase), $"{name} contains '{value}'.");
            }

            if (name.EndsWith(".json", StringComparison.Ordinal))
            {
                Assert.NotNull(JsonNode.Parse(content));
            }
        }

        // 日誌照樣有用：再遮罩一次之後保留網域與診斷的文字，詳細記錄期間的偵錯也在
        Assert.Contains("Login for ***@example.com failed: refresh_token=***", entries["logs/maildesk-20261205.log"], StringComparison.Ordinal);
        Assert.Contains("Debug-marker", entries[today], StringComparison.Ordinal);
        Assert.DoesNotContain("expired entry", string.Concat(entries.Values), StringComparison.Ordinal);

        // 位址清單以數量出現
        JsonNode settings = JsonNode.Parse(entries["settings.json"])!;
        Assert.Equal(3, (int)settings["sections"]!["remoteContent"]!["allowedSenders"]!["count"]!);
        Assert.Equal(2, (int)settings["sections"]!["links"]!["trustedDomains"]!["count"]!);

        // 資料庫只有數量與版本
        JsonNode database = JsonNode.Parse(entries["database.json"])!;
        Assert.Equal(MailDesk.Infrastructure.Storage.StorageSchema.LatestVersion, (int)database["schemaVersion"]!);
        Assert.Equal(2, database["accounts"]!.AsArray().Count);
        Assert.True(database["accounts"]!.AsArray().Sum(account => (int)account!["messages"]!) >= 12);
        Assert.Equal(1, (int)database["submissions"]!["queued"]!);
        Assert.Equal(1, (int)database["submissions"]!["scheduled"]!);

        JsonNode environment = JsonNode.Parse(entries["environment.json"])!;
        Assert.Equal(2, (int)environment["screenCount"]!);
        Assert.Equal(144, (int)environment["screens"]![1]!["dpiX"]!);

        JsonNode health = JsonNode.Parse(entries["health-check.json"])!;
        Assert.Contains(health["items"]!.AsArray(), item => (string?)item!["area"] == "Account" && (long)item["account"]! == 1);
    }

    [Fact]
    public async Task A_cancelled_export_leaves_no_file_behind()
    {
        string destination = _profile.PathIn("cancelled.zip");
        using var cancellation = new CancellationTokenSource();
        await cancellation.CancelAsync();

        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => CreateService(null).ExportAsync(destination, cancellation.Token));

        Assert.False(File.Exists(destination));
        Assert.Empty(Directory.GetFiles(_profile.Root, "*.tmp"));
    }

    [Fact]
    public void The_suggested_file_name_uses_the_local_time()
    {
        DiagnosticsExportService service = new(
            _profile.Profile,
            new HealthCheckService(new HealthCheckSources(_profile.Profile, new MemorySettings(), TimeProvider.System), NullLogger<HealthCheckService>.Instance),
            null,
            null,
            new ZonedTime(new DateTimeOffset(2026, 12, 7, 7, 30, 0, TimeSpan.Zero), TimeSpan.FromHours(8)),
            NullLogger<DiagnosticsExportService>.Instance);

        Assert.Equal("MailDesk-diagnostics-20261207-1530.zip", service.SuggestFileName());
    }

    private DiagnosticsExportService CreateService(IMailboxDirectory? accounts)
    {
        JsonSettingsStore settings = JsonSettingsStore.Open(_profile.Profile.SettingsFile, TimeProvider.System, NullLogger.Instance);
        var health = new HealthCheckService(
            new HealthCheckSources(_profile.Profile, settings, TimeProvider.System) { Storage = _profile.Reader, Accounts = accounts },
            NullLogger<HealthCheckService>.Instance);
        return new DiagnosticsExportService(_profile.Profile, health, _profile.Reader, new FakeEnvironment(), TimeProvider.System, NullLogger<DiagnosticsExportService>.Instance);
    }

    private (string Subject, string Address) ReadMailData()
    {
        using SqliteConnection connection = _profile.OpenWrite();
        return (
            connection.ExecuteScalar<string>("SELECT subject FROM message WHERE length(subject) > 6 ORDER BY id LIMIT 1")!,
            connection.ExecuteScalar<string>("SELECT address FROM account ORDER BY id LIMIT 1")!);
    }

    private static Dictionary<string, string> Entries(string path)
    {
        using ZipArchive archive = ZipFile.OpenRead(path);
        var entries = new Dictionary<string, string>(StringComparer.Ordinal);
        foreach (ZipArchiveEntry entry in archive.Entries)
        {
            using var reader = new StreamReader(entry.Open(), Encoding.UTF8);
            entries[entry.FullName] = reader.ReadToEnd();
        }

        return entries;
    }

    private sealed class FakeEnvironment : IDiagnosticsEnvironmentSource
    {
        public DiagnosticsEnvironment Capture() => new(
            "Microsoft Windows 10.0.26300",
            ".NET 11.0.0",
            "158.0.4370.45",
            "0.1.0-test",
            [new DiagnosticsScreen(96, 96), new DiagnosticsScreen(144, 144)],
            "zh-TW");
    }

    private sealed class ZonedTime(DateTimeOffset now, TimeSpan offset) : TimeProvider
    {
        public override DateTimeOffset GetUtcNow() => now;

        public override TimeZoneInfo LocalTimeZone { get; } = TimeZoneInfo.CreateCustomTimeZone("Test", offset, "Test", "Test");
    }
}
