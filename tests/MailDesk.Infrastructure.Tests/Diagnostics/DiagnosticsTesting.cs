using System.Text.Json;
using MailDesk.Core.Diagnostics;
using MailDesk.Core.Mailbox;
using MailDesk.Core.Search;
using MailDesk.Core.Settings;
using MailDesk.Core.Sync;
using MailDesk.Infrastructure.Profiles;
using MailDesk.Infrastructure.Storage;
using Microsoft.Data.Sqlite;
using Microsoft.Extensions.Logging.Abstractions;

namespace MailDesk.Infrastructure.Tests.Diagnostics;

/// <summary>暫存目錄中的一個設定檔，郵件資料庫已移轉到最新版本、沒有任何資料。釋放時整個刪除。</summary>
internal sealed class DiagnosticsProfile : IDisposable
{
    private readonly string _root;

    public DiagnosticsProfile()
    {
        _root = Path.Combine(Path.GetTempPath(), "maildesk-tests", "diagnostics-" + Guid.NewGuid().ToString("N"));
        Profile = ProfileLayout.Resolve(Path.Combine(_root, "profile"));
        Profile.EnsureCreated();
        Connections = new StorageConnectionFactory(Profile.DatabaseFile);
        new MigrationRunner(Connections, Profile.BackupsDirectory, StorageSchema.Migrations, TimeProvider.System, NullLogger<MigrationRunner>.Instance).Migrate();
        Reader = new StorageReader(Connections);
    }

    public ProfileLayout Profile { get; }

    public StorageConnectionFactory Connections { get; }

    public StorageReader Reader { get; }

    /// <summary>關閉所有連線，之後可以直接改動資料庫檔案。</summary>
    public void CloseConnections()
    {
        Reader.Dispose();
        SqliteConnection.ClearAllPools();
    }

    public void Dispose()
    {
        Reader.Dispose();
        SqliteConnection.ClearAllPools();
        if (Directory.Exists(_root))
        {
            Directory.Delete(_root, recursive: true);
        }
    }
}

/// <summary>記憶體中的設定，以與設定檔相同的 JSON 序列化保存每個區段；啟動時的復原由測試指定。</summary>
internal sealed class MemorySettings : ISettingsStore
{
    private static readonly JsonSerializerOptions Options = new() { PropertyNamingPolicy = JsonNamingPolicy.CamelCase };

    private readonly Dictionary<string, string> _sections = new(StringComparer.Ordinal);

    public SettingsRecovery? Recovery { get; set; }

    public T Read<T>(string section, T defaultValue)
    {
        lock (_sections)
        {
            return _sections.TryGetValue(section, out string? json) ? JsonSerializer.Deserialize<T>(json, Options) ?? defaultValue : defaultValue;
        }
    }

    public void Write<T>(string section, T value)
    {
        lock (_sections)
        {
            _sections[section] = JsonSerializer.Serialize(value, Options);
        }
    }

    public string? Raw(string section)
    {
        lock (_sections)
        {
            return _sections.GetValueOrDefault(section);
        }
    }
}

/// <summary>帳號狀態的替身：測試直接設定每個帳號的狀態。</summary>
internal sealed class FakeSync : IMailSyncService
{
    private readonly Dictionary<AccountId, AccountSyncStatus> _statuses = [];

    public IReadOnlyList<AccountSyncStatus> Statuses => [.. _statuses.Values];

    public void Set(AccountSyncStatus status) => _statuses[status.Account] = status;

    public AccountSyncStatus? StatusOf(AccountId account) => _statuses.GetValueOrDefault(account);

    public IDisposable Subscribe(Action<AccountSyncStatus> handler) => new Nothing();

    public Task StartAccountAsync(AccountId account, CancellationToken cancellationToken = default) => Task.CompletedTask;

    public Task StopAccountAsync(AccountId account, AccountStopReason reason, CancellationToken cancellationToken = default) => Task.CompletedTask;

    public void SyncNow(AccountId account)
    {
    }

    public void Retry(AccountId account)
    {
    }

    public void SettingsChanged(AccountId account)
    {
    }

    public void SystemResumed()
    {
    }

    private sealed class Nothing : IDisposable
    {
        public void Dispose()
        {
        }
    }
}

/// <summary>帳號清單的替身。</summary>
internal sealed class FakeAccounts(params Account[] accounts) : IMailboxDirectory
{
    public event EventHandler? Changed
    {
        add { }
        remove { }
    }

    public ValueTask<MailboxDirectory> GetAsync(CancellationToken cancellationToken) =>
        ValueTask.FromResult(new MailboxDirectory([.. accounts.Select(account => new AccountFolders(account, []))], new Dictionary<MailboxViewKind, FolderCounts>()));
}

internal sealed class FakeSearchIndex(SearchIndexProgress current) : ISearchIndexStatus
{
    public SearchIndexProgress Current { get; set; } = current;

    public event EventHandler? Changed
    {
        add { }
        remove { }
    }
}

internal sealed class FakeBrowser(Func<BrowserRuntimeInfo> probe) : IBrowserRuntimeProbe
{
    public BrowserRuntimeInfo Probe() => probe();
}
