using MailDesk.Core.Accounts;
using MailDesk.Core.Mailbox;
using MailDesk.Core.Maintenance;

namespace MailDesk.Presentation.Tests.Maintenance;

/// <summary>移除帳號的替身：影響由測試指定，記錄移除的帳號；可以讓讀取或移除失敗。</summary>
internal sealed class FakeAccountRemoval : IAccountRemoval
{
    public Dictionary<AccountId, AccountRemovalImpact> Impacts { get; } = [];

    public List<AccountId> Removed { get; } = [];

    public Exception? RemoveFailure { get; set; }

    public Task<AccountRemovalImpact?> GetImpactAsync(AccountId account, CancellationToken cancellationToken) =>
        Task.FromResult(Impacts.GetValueOrDefault(account));

    public Task<AccountRemovalResult> RemoveAsync(AccountId account)
    {
        if (RemoveFailure is { } failure)
        {
            return Task.FromException<AccountRemovalResult>(failure);
        }

        Removed.Add(account);
        return Task.FromResult(new AccountRemovalResult(Impacts.Remove(account)));
    }

    /// <summary>一個一般帳號的影響；預設什麼都沒有。</summary>
    public static AccountRemovalImpact Server(AccountId account, string name = "青嶼科技") =>
        new(account, name, "me@example.com", IsLocalArchive: false, Drafts: 0, Outbox: 0, ScheduledOutbox: 0, LocalSchedules: 0, Rules: 0, SmartTriageEnabled: false, AssistantAccess: false, McpAccess: false, LocalArchiveMessages: 0);
}

/// <summary>用量與清除的替身：用量由測試指定，記錄清除的種類；可以讓下一次清除等待或失敗。</summary>
internal sealed class FakeStorageMaintenance : IStorageMaintenance
{
    public StorageUsage Usage { get; set; } = new(
        DatabaseBytes: 10 * 1024 * 1024,
        SearchIndexBytes: 2 * 1024 * 1024,
        AiResultCacheBytes: 3 * 1024,
        DownloadedMail: new ContentUsage(40, 5 * 1024 * 1024),
        DerivedContent: new ContentUsage(3, 2048),
        UserData: new ContentUsage(2, 1024 * 1024),
        Unreferenced: new ContentUsage(1, 512));

    public int Measures { get; private set; }

    public List<CacheKind> Cleared { get; } = [];

    public CacheClearResult Result { get; set; } = new(12, 10, 4 * 1024 * 1024);

    public Exception? ClearFailure { get; set; }

    public Task<StorageUsage> MeasureAsync(CancellationToken cancellationToken)
    {
        Measures++;
        return Task.FromResult(Usage);
    }

    public Task<CacheClearResult> ClearAsync(CacheKind kind, CancellationToken cancellationToken)
    {
        Cleared.Add(kind);
        return ClearFailure is { } failure ? Task.FromException<CacheClearResult>(failure) : Task.FromResult(Result);
    }
}

/// <summary>全文索引重建的替身：狀態由測試推進，<see cref="Changed"/> 與產品的實作一樣在狀態改變後引發。</summary>
internal sealed class FakeSearchIndexRebuild : ISearchIndexRebuild
{
    public event EventHandler? Changed;

    public SearchIndexRebuildStatus Status { get; private set; }

    public Task Completion => Task.CompletedTask;

    public int Starts { get; private set; }

    public int Cancels { get; private set; }

    public bool Start()
    {
        if (Status.State == SearchIndexRebuildState.Rebuilding)
        {
            return false;
        }

        Starts++;
        Set(new SearchIndexRebuildStatus(SearchIndexRebuildState.Rebuilding, 0, 0));
        return true;
    }

    public void Cancel()
    {
        Cancels++;
        if (Status.State == SearchIndexRebuildState.Rebuilding)
        {
            Set(Status with { State = SearchIndexRebuildState.NeedsRebuild });
        }
    }

    public void Set(SearchIndexRebuildStatus status)
    {
        Status = status;
        Changed?.Invoke(this, EventArgs.Empty);
    }
}
