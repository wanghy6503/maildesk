using System.Globalization;
using System.Text.Json;
using System.Text.Json.Nodes;
using MailDesk.Core.Settings;
using Microsoft.Extensions.Logging;

namespace MailDesk.Infrastructure.Settings;

/// <summary>
/// 以單一 JSON 檔保存設定：<c>{ "version": n, "sections": { 區段名稱: 區段內容 } }</c>。
/// 整份內容在開啟時讀進記憶體，每次寫入都把整份檔案原子地換掉。
/// </summary>
/// <remarks>
/// 設定檔被截斷、被外部修改或由較新的版本寫入時，原檔改名保留為備份後以預設值開始：
/// 不覆寫也不刪除使用者的檔案，較新的版本日後仍能從備份還原。
/// </remarks>
public sealed partial class JsonSettingsStore : ISettingsStore
{
    private const string VersionProperty = "version";
    private const string SectionsProperty = "sections";

    /// <summary>
    /// 由版本 n 升級到 n + 1 的步驟依序排列：第 i 個步驟把版本 i + 1 的區段內容改寫成版本 i + 2。
    /// 目前的版本因此是步驟數加一；格式變動時在最後加入一個步驟，既有步驟不再修改。
    /// </summary>
    private static readonly Action<JsonObject>[] Upgrades = [];

    /// <summary>取代設定檔被拒絕時的重試間隔，合計不到一秒。</summary>
    private static readonly TimeSpan[] ReplaceRetryDelays =
    [
        TimeSpan.FromMilliseconds(25), TimeSpan.FromMilliseconds(50), TimeSpan.FromMilliseconds(100), TimeSpan.FromMilliseconds(200), TimeSpan.FromMilliseconds(400),
    ];

    private static readonly JsonSerializerOptions SerializerOptions = new()
    {
        PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
    };

    private readonly Lock _gate = new();
    private readonly string _path;
    private readonly int _currentVersion;
    private readonly ILogger _logger;
    private JsonObject _sections = [];

    private JsonSettingsStore(string path, int currentVersion, ILogger logger)
    {
        _path = path;
        _currentVersion = currentVersion;
        _logger = logger;
    }

    public SettingsRecovery? Recovery { get; private set; }

    /// <summary>開啟設定檔並套用應用程式目前所有的升級步驟。檔案不存在時以空白設定開始，第一次寫入時才建立。</summary>
    public static JsonSettingsStore Open(string path, TimeProvider timeProvider, ILogger logger) =>
        Open(path, timeProvider, logger, Upgrades);

    /// <summary>以指定的升級步驟開啟設定檔；目前的版本是步驟數加一。</summary>
    public static JsonSettingsStore Open(string path, TimeProvider timeProvider, ILogger logger, IReadOnlyList<Action<JsonObject>> upgrades)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(path);
        ArgumentNullException.ThrowIfNull(timeProvider);
        ArgumentNullException.ThrowIfNull(logger);
        ArgumentNullException.ThrowIfNull(upgrades);

        var store = new JsonSettingsStore(path, upgrades.Count + 1, logger);
        store.Load(timeProvider, upgrades);
        return store;
    }

    public T Read<T>(string section, T defaultValue)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(section);
        lock (_gate)
        {
            JsonNode? node = _sections[section];
            if (node is null)
            {
                return defaultValue;
            }

            try
            {
                return node.Deserialize<T>(SerializerOptions) ?? defaultValue;
            }
            catch (JsonException exception)
            {
                SectionUnreadable(_logger, section, typeof(T).Name, exception);
                return defaultValue;
            }
        }
    }

    public void Write<T>(string section, T value)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(section);
        JsonNode? node = JsonSerializer.SerializeToNode(value, SerializerOptions);
        lock (_gate)
        {
            _sections.Remove(section, out JsonNode? previous);
            _sections.Add(section, node);
            try
            {
                Save();
            }
            catch
            {
                _sections.Remove(section);
                if (previous is not null)
                {
                    _sections.Add(section, previous);
                }

                throw;
            }
        }
    }

    private void Load(TimeProvider timeProvider, IReadOnlyList<Action<JsonObject>> upgrades)
    {
        if (!File.Exists(_path))
        {
            return;
        }

        JsonObject? root;
        try
        {
            root = JsonNode.Parse(File.ReadAllText(_path)) as JsonObject;
        }
        catch (JsonException exception)
        {
            Recover(SettingsRecoveryReason.Unreadable, exception.Message, timeProvider);
            return;
        }

        if (root?[VersionProperty] is not JsonValue versionValue
            || !versionValue.TryGetValue(out int version)
            || version < 1
            || root[SectionsProperty] is not JsonObject sections)
        {
            Recover(SettingsRecoveryReason.Unreadable, "The file is not a versioned settings document.", timeProvider);
            return;
        }

        if (version > _currentVersion)
        {
            Recover(
                SettingsRecoveryReason.NewerVersion,
                string.Create(CultureInfo.InvariantCulture, $"The file has version {version}; this build understands up to version {_currentVersion}."),
                timeProvider);
            return;
        }

        root.Remove(SectionsProperty);
        _sections = sections;
        if (version == _currentVersion)
        {
            return;
        }

        for (int step = version; step < _currentVersion; step++)
        {
            upgrades[step - 1](_sections);
        }

        Save();
        Upgraded(_logger, version, _currentVersion);
    }

    private void Recover(SettingsRecoveryReason reason, string detail, TimeProvider timeProvider)
    {
        string directory = Path.GetDirectoryName(_path)!;
        string name = Path.GetFileNameWithoutExtension(_path);
        string extension = Path.GetExtension(_path);
        string stamp = timeProvider.GetUtcNow().ToString("yyyyMMdd'T'HHmmssfff'Z'", CultureInfo.InvariantCulture);

        // 同一刻已有備份時加上序號，絕不覆寫先前留下的備份
        for (int attempt = 1; ; attempt++)
        {
            string suffix = attempt == 1 ? string.Empty : string.Create(CultureInfo.InvariantCulture, $"-{attempt}");
            string backup = Path.Combine(directory, $"{name}.backup-{stamp}{suffix}{extension}");
            if (File.Exists(backup))
            {
                continue;
            }

            File.Move(_path, backup, overwrite: false);
            Recovery = new SettingsRecovery(reason, backup);
            FileSetAside(_logger, _path, reason, detail, backup);
            return;
        }
    }

    /// <summary>
    /// 先完整寫入同目錄的暫存檔並寫到磁碟，再以單一的取代動作換掉原檔：
    /// 程序在任何時間點被終止，留下的設定檔不是舊的完整內容就是新的完整內容。
    /// </summary>
    private void Save()
    {
        string temporary = _path + ".tmp";
        using (var stream = new FileStream(temporary, FileMode.Create, FileAccess.Write, FileShare.None))
        {
            using (var writer = new Utf8JsonWriter(stream, new JsonWriterOptions { Indented = true }))
            {
                writer.WriteStartObject();
                writer.WriteNumber(VersionProperty, _currentVersion);
                writer.WritePropertyName(SectionsProperty);
                _sections.WriteTo(writer);
                writer.WriteEndObject();
            }

            stream.Flush(flushToDisk: true);
        }

        Replace(temporary, _path);
    }

    /// <summary>
    /// 以暫存檔取代設定檔。防毒軟體、搜尋索引或同步工具會在剛寫好的檔案上短暫開著不允許刪除的控制代碼，
    /// 這時取代會被拒絕；這種佔用很快就結束，所以短暫重試，持續被佔用才把失敗交給呼叫端。
    /// </summary>
    private static void Replace(string temporary, string path)
    {
        for (int attempt = 0; ; attempt++)
        {
            try
            {
                File.Move(temporary, path, overwrite: true);
                return;
            }
            catch (Exception exception) when ((exception is IOException or UnauthorizedAccessException) && attempt < ReplaceRetryDelays.Length)
            {
                Thread.Sleep(ReplaceRetryDelays[attempt]);
            }
        }
    }

    [LoggerMessage(Level = LogLevel.Warning, Message = "Settings section {Section} could not be read as {Type}; using its default value")]
    private static partial void SectionUnreadable(ILogger logger, string section, string type, Exception exception);

    [LoggerMessage(Level = LogLevel.Warning, Message = "Settings file {Path} could not be used ({Reason}: {Detail}); it was moved to {BackupPath} and defaults are in effect")]
    private static partial void FileSetAside(ILogger logger, string path, SettingsRecoveryReason reason, string detail, string backupPath);

    [LoggerMessage(Level = LogLevel.Information, Message = "Settings file upgraded from version {FromVersion} to {ToVersion}")]
    private static partial void Upgraded(ILogger logger, int fromVersion, int toVersion);
}
