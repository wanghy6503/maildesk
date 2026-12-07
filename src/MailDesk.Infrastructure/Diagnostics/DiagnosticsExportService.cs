using System.Globalization;
using System.IO.Compression;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Text.Json.Serialization;
using MailDesk.Core.Diagnostics;
using MailDesk.Infrastructure.Logging;
using MailDesk.Infrastructure.Profiles;
using MailDesk.Infrastructure.Storage;
using Microsoft.Extensions.Logging;

namespace MailDesk.Infrastructure.Diagnostics;

/// <summary>
/// <see cref="IDiagnosticsExportService"/> 的實作。ZIP 中的檔案：<c>environment.json</c>、<c>health-check.json</c>、
/// <c>logs/maildesk-*.log</c>（最近 7 天，再以日誌的遮罩器處理一次）、<c>settings.json</c>（以
/// <see cref="DiagnosticSettingsMasker"/> 改寫）與 <c>database.json</c>（<see cref="DatabaseStatistics"/>）。
/// </summary>
/// <remarks>
/// 不讀取機密儲存、內容檔案區與郵件的任何欄位；資料庫只取數量與版本。日誌與設定檔都在寫進 ZIP 之前於記憶體中遮罩，
/// 原始的檔案不會以任何形式進入匯出。
/// </remarks>
public sealed partial class DiagnosticsExportService : IDiagnosticsExportService
{
    /// <summary>匯出包含最近幾天的日誌。</summary>
    public static readonly TimeSpan LogAge = TimeSpan.FromDays(7);

    private const string LogPattern = "maildesk-*.log";

    private static readonly JsonSerializerOptions JsonOptions = new()
    {
        WriteIndented = true,
        PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
        DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingNull,
        Converters = { new JsonStringEnumConverter() },
    };

    private readonly ProfileLayout _profile;
    private readonly IHealthCheckService _health;
    private readonly IStorageReader? _storage;
    private readonly IDiagnosticsEnvironmentSource? _environment;
    private readonly TimeProvider _time;
    private readonly ILogger<DiagnosticsExportService> _logger;

    /// <param name="profile">設定檔目錄：日誌與設定檔的位置。</param>
    /// <param name="health">最近一次的健康檢查結果；沒有時當場做一次不耗時的檢查。</param>
    /// <param name="storage">郵件資料庫的讀取；沒有時不包含資料庫的統計。</param>
    /// <param name="environment">環境資訊；沒有時只寫入程序本身知道的部分。</param>
    /// <param name="time">日誌的期限與檔名的時間。</param>
    /// <param name="logger">日誌；只記錄部分的數量與失敗。</param>
    public DiagnosticsExportService(
        ProfileLayout profile,
        IHealthCheckService health,
        IStorageReader? storage,
        IDiagnosticsEnvironmentSource? environment,
        TimeProvider time,
        ILogger<DiagnosticsExportService> logger)
    {
        ArgumentNullException.ThrowIfNull(profile);
        ArgumentNullException.ThrowIfNull(health);
        ArgumentNullException.ThrowIfNull(time);
        ArgumentNullException.ThrowIfNull(logger);
        _profile = profile;
        _health = health;
        _storage = storage;
        _environment = environment;
        _time = time;
        _logger = logger;
    }

    public string SuggestFileName()
    {
        DateTimeOffset local = TimeZoneInfo.ConvertTime(_time.GetUtcNow(), _time.LocalTimeZone);
        return string.Create(CultureInfo.InvariantCulture, $"MailDesk-diagnostics-{local:yyyyMMdd-HHmm}.zip");
    }

    public Task<DiagnosticsExportPlan> PlanAsync(CancellationToken cancellationToken = default) => Task.Run(
        () =>
        {
            List<DiagnosticsExportPart> parts = [DiagnosticsExportPart.Environment, DiagnosticsExportPart.HealthCheck];
            int logs = RecentLogs().Count;
            if (logs > 0)
            {
                parts.Add(DiagnosticsExportPart.Logs);
            }

            if (File.Exists(_profile.SettingsFile))
            {
                parts.Add(DiagnosticsExportPart.Settings);
            }

            if (_storage is not null)
            {
                parts.Add(DiagnosticsExportPart.DatabaseStatistics);
            }

            return new DiagnosticsExportPlan(parts, logs);
        },
        cancellationToken);

    public async Task<DiagnosticsExportResult> ExportAsync(string destinationPath, CancellationToken cancellationToken = default)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(destinationPath);
        string destination = Path.GetFullPath(destinationPath);
        string temporary = Path.Combine(Path.GetDirectoryName(destination)!, "." + Path.GetFileName(destination) + "." + Guid.NewGuid().ToString("N")[..8] + ".tmp");

        // 先在背景準備好所有內容（讀取資料庫、檢查），再一次寫出
        HealthCheckReport health = _health.Latest ?? await _health.RunAsync(HealthCheckDepth.Quick, cancellationToken).ConfigureAwait(false);
        DatabaseStatistics? statistics = null;
        bool databaseUnavailable = false;
        if (_storage is not null)
        {
            try
            {
                statistics = await DatabaseStatistics.ReadAsync(_storage, cancellationToken).ConfigureAwait(false);
            }
            catch (Exception exception) when (exception is Microsoft.Data.Sqlite.SqliteException or InvalidOperationException)
            {
                // 資料庫無法讀取時仍然匯出其他部分：這正是最需要診斷資訊的時候
                StatisticsUnavailable(_logger, exception);
                databaseUnavailable = true;
            }
        }

        try
        {
            int parts = await Task.Run(() => Write(temporary, health, statistics, databaseUnavailable, cancellationToken), cancellationToken).ConfigureAwait(false);
            File.Move(temporary, destination, overwrite: true);
            long bytes = new FileInfo(destination).Length;
            Exported(_logger, parts, bytes);
            return new DiagnosticsExportResult(destination, bytes);
        }
        catch
        {
            TryDelete(temporary);
            throw;
        }
    }

    private int Write(string path, HealthCheckReport health, DatabaseStatistics? statistics, bool databaseUnavailable, CancellationToken cancellationToken)
    {
        int entries = 0;
        using (var stream = new FileStream(path, FileMode.CreateNew, FileAccess.Write, FileShare.None))
        using (var archive = new ZipArchive(stream, ZipArchiveMode.Create))
        {
            AddJson(archive, "environment.json", EnvironmentNode());
            AddJson(archive, "health-check.json", HealthNode(health));
            entries += 2;

            foreach (FileInfo log in RecentLogs())
            {
                cancellationToken.ThrowIfCancellationRequested();
                AddText(archive, "logs/" + log.Name, SensitiveDataRedactor.Redact(ReadShared(log.FullName)));
                entries++;
            }

            cancellationToken.ThrowIfCancellationRequested();
            if (File.Exists(_profile.SettingsFile))
            {
                JsonObject? settings = DiagnosticSettingsMasker.MaskDocument(ReadShared(_profile.SettingsFile));
                AddJson(archive, "settings.json", settings ?? new JsonObject { ["unreadable"] = true });
                entries++;
            }

            if (statistics is not null)
            {
                AddJson(archive, "database.json", JsonSerializer.SerializeToNode(statistics, JsonOptions));
                entries++;
            }
            else if (databaseUnavailable)
            {
                AddJson(archive, "database.json", new JsonObject { ["unavailable"] = true });
                entries++;
            }
        }

        return entries;
    }

    private JsonObject EnvironmentNode()
    {
        DiagnosticsEnvironment environment = _environment?.Capture() ?? new DiagnosticsEnvironment(
            System.Runtime.InteropServices.RuntimeInformation.OSDescription,
            System.Runtime.InteropServices.RuntimeInformation.FrameworkDescription,
            null,
            typeof(DiagnosticsExportService).Assembly.GetName().Version?.ToString() ?? "unknown",
            [],
            CultureInfo.CurrentUICulture.Name);
        JsonObject node = JsonSerializer.SerializeToNode(environment, JsonOptions)!.AsObject();
        node["screenCount"] = environment.Screens.Count;
        return node;
    }

    /// <summary>健康檢查的結果：帳號只以識別碼表示，沒有任何名稱、位址或已在地化的文字。</summary>
    private static JsonObject HealthNode(HealthCheckReport report) => new JsonObject
    {
        ["completedAt"] = report.CompletedAt.ToString("O", CultureInfo.InvariantCulture),
        ["depth"] = report.Depth.ToString(),
        ["overall"] = report.Overall.ToString(),
        ["items"] = new JsonArray([.. report.Items.Select(item => JsonSerializer.SerializeToNode(
            new
            {
                item.Area,
                item.Status,
                item.Finding,
                item.Action,
                Account = item.Account?.Value,
                item.Version,
                item.MinimumVersion,
                item.SchemaVersion,
                item.SupportedSchemaVersion,
                item.Count,
                item.Total,
                item.LastSyncedAt,
                item.ErrorCategory,
                item.FreeBytes,
            },
            JsonOptions))]),
    };

    /// <summary>最近 <see cref="LogAge"/> 內寫入過的日誌檔，依名稱排列。</summary>
    private List<FileInfo> RecentLogs()
    {
        var directory = new DirectoryInfo(_profile.LogsDirectory);
        if (!directory.Exists)
        {
            return [];
        }

        DateTime since = (_time.GetUtcNow() - LogAge).UtcDateTime;
        return [.. directory.EnumerateFiles(LogPattern).Where(file => file.LastWriteTimeUtc >= since).OrderBy(file => file.Name, StringComparer.Ordinal)];
    }

    /// <summary>日誌的寫入者一直開著今天的檔案，所以以允許他人同時寫入的方式讀取。</summary>
    private static string ReadShared(string path)
    {
        using var stream = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
        using var reader = new StreamReader(stream, Encoding.UTF8);
        return reader.ReadToEnd();
    }

    private static void AddJson(ZipArchive archive, string name, JsonNode? node) =>
        AddText(archive, name, node?.ToJsonString(JsonOptions) ?? "null");

    private static void AddText(ZipArchive archive, string name, string text)
    {
        ZipArchiveEntry entry = archive.CreateEntry(name, CompressionLevel.Optimal);
        using Stream stream = entry.Open();
        using var writer = new StreamWriter(stream, new UTF8Encoding(encoderShouldEmitUTF8Identifier: false));
        writer.Write(text);
    }

    private void TryDelete(string path)
    {
        try
        {
            File.Delete(path);
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
        {
            TemporaryNotDeleted(_logger, exception);
        }
    }

    [LoggerMessage(Level = LogLevel.Information, Message = "Diagnostics exported: {Entries} entries, {Bytes} bytes")]
    private static partial void Exported(ILogger logger, int entries, long bytes);

    [LoggerMessage(Level = LogLevel.Warning, Message = "The database statistics could not be read for a diagnostics export; the other parts are exported")]
    private static partial void StatisticsUnavailable(ILogger logger, Exception exception);

    [LoggerMessage(Level = LogLevel.Warning, Message = "The temporary file of a diagnostics export could not be deleted")]
    private static partial void TemporaryNotDeleted(ILogger logger, Exception exception);
}
