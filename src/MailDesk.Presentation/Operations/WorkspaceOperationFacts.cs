using MailDesk.Core.Mailbox;
using MailDesk.Core.Operations;
using MailDesk.Core.Sync;
using MailDesk.Presentation.Mailbox;
using MailDesk.Presentation.Reading;
using MailDesk.Presentation.Status;

namespace MailDesk.Presentation.Operations;

/// <summary>
/// 以介面已經有的資料回答郵件操作需要的事實：帳號與資料夾樹取自帳號目錄的快照，
/// 討論串屬於哪個帳號取自清單已載入的列（不在清單中時看閱讀區顯示的討論串），
/// 帳號能不能操作取自同步狀態。
/// </summary>
/// <remarks>
/// <para>
/// 帳號是否使用標籤以資料夾樹判斷：使用標籤的帳號的收件匣、寄件備份與草稿是標籤，
/// 不使用標籤的帳號沒有任何標籤。帳號還沒列出資料夾時沒有集合，判斷結果不影響任何動作。
/// </para>
/// <para>只能在介面執行緒上呼叫；目錄改變的通知會先轉回建立時的同步內容。</para>
/// </remarks>
public sealed class WorkspaceOperationFacts : IMailOperationFacts, IDisposable
{
    private readonly IMailboxDirectory _directory;
    private readonly ThreadListViewModel _list;
    private readonly ReadingViewModel? _reading;
    private readonly SyncStatusViewModel _status;
    private readonly SynchronizationContext _ui;
    private Dictionary<AccountId, AccountFolders> _accounts = [];

    /// <param name="directory">帳號、資料夾樹的讀取介面。</param>
    /// <param name="list">討論串清單；已載入的列帶有所屬的帳號。</param>
    /// <param name="reading">主視窗的閱讀區；沒有時傳 <see langword="null"/>。</param>
    /// <param name="status">帳號的同步狀態；停用的帳號不能操作。</param>
    /// <param name="uiContext">目錄改變的通知要轉送到的同步內容，通常是介面執行緒的同步內容。</param>
    public WorkspaceOperationFacts(
        IMailboxDirectory directory,
        ThreadListViewModel list,
        ReadingViewModel? reading,
        SyncStatusViewModel status,
        SynchronizationContext uiContext)
    {
        ArgumentNullException.ThrowIfNull(directory);
        ArgumentNullException.ThrowIfNull(list);
        ArgumentNullException.ThrowIfNull(status);
        ArgumentNullException.ThrowIfNull(uiContext);
        _directory = directory;
        _list = list;
        _reading = reading;
        _status = status;
        _ui = uiContext;
        _directory.Changed += OnDirectoryChanged;
        _status.StatusChanged += OnStatusChanged;
    }

    /// <summary>帳號、資料夾樹或帳號狀態改變之後引發，在介面執行緒上；依事實決定的可用性要重新取得。</summary>
    public event EventHandler? Changed;

    /// <summary>最近一次讀取目錄；供呼叫端等待或觀察失敗。</summary>
    public Task CurrentLoad { get; private set; } = Task.CompletedTask;

    /// <summary>讀取帳號目錄；之後目錄改變時自動重新讀取。</summary>
    public Task ActivateAsync(CancellationToken cancellationToken)
    {
        CurrentLoad = LoadAsync(cancellationToken);
        return CurrentLoad;
    }

    /// <inheritdoc/>
    public AccountFacts? Account(AccountId account)
    {
        if (!_accounts.TryGetValue(account, out AccountFolders? entry))
        {
            return null;
        }

        List<MailFolder> folders = [.. Flatten(entry.Folders)];
        return new AccountFacts(
            account,
            usesLabels: folders.Exists(folder => folder.IsLabel),
            canOperate: _status.For(account).State != AccountSyncState.Disabled,
            [.. folders.Select(folder => new CollectionFacts(folder.Id, folder.Role, folder.IsLabel))])
        {
            IsLocalArchive = entry.Account.IsLocalArchive,
        };
    }

    /// <inheritdoc/>
    public AccountId? AccountOf(ThreadId thread) =>
        _list.FindThread(thread)?.Account
        ?? (_reading is { } reading && reading.Thread == thread ? reading.Account : null);

    /// <inheritdoc/>
    public IReadOnlyList<MailFolder> Collections(AccountId account) =>
        _accounts.TryGetValue(account, out AccountFolders? entry) ? entry.Folders : [];

    public void Dispose()
    {
        _directory.Changed -= OnDirectoryChanged;
        _status.StatusChanged -= OnStatusChanged;
    }

    private static IEnumerable<MailFolder> Flatten(IEnumerable<MailFolder> folders) =>
        folders.SelectMany(folder => Flatten(folder.Children).Prepend(folder));

    private async Task LoadAsync(CancellationToken cancellationToken)
    {
        MailboxDirectory directory = await _directory.GetAsync(cancellationToken);
        _accounts = directory.Accounts.ToDictionary(entry => entry.Account.Id);
        Changed?.Invoke(this, EventArgs.Empty);
    }

    private void OnDirectoryChanged(object? sender, EventArgs e) =>
        _ui.Post(_ => CurrentLoad = LoadAsync(CancellationToken.None), null);

    private void OnStatusChanged(object? sender, EventArgs e) =>
        _ui.Post(_ => Changed?.Invoke(this, EventArgs.Empty), null);
}
