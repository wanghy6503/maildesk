using MailDesk.Core.Mailbox;
using MailDesk.Core.Operations;
using MailDesk.Core.Sync;
using MailDesk.Presentation.Commands;
using MailDesk.Presentation.Localization;
using MailDesk.Presentation.Status;

namespace MailDesk.Presentation.Folders;

/// <summary>
/// 資料夾與標籤管理的命令此刻是否適用、是否可用：作用對象的事實由 <see cref="IFolderManagement"/> 讀出後保留在記憶體，
/// 帳號的狀態取自同步狀態的即時值，判斷交給 Core 的 <see cref="FolderCommandAvailability"/>。
/// 工作脈絡把 <see cref="ICommandContext.FindUnavailableReason"/> 轉給它，命令列、右鍵選單與命令面板因此得到同一個原因。
/// </summary>
/// <remarks>
/// <para>
/// 事實要讀資料庫，所以只保留目前作用對象的一份，作用對象改變或帳號目錄改變時重新讀取，讀完引發 <see cref="Changed"/>。
/// 還沒讀到時只以項目的種類判斷是否適用，其餘視為可用；執行者在執行之前一定以 <see cref="RefreshAsync"/> 重新讀取再判斷一次，
/// 右鍵選單也在開啟之前等它讀完，所以使用者看到的不會是過時的結果。
/// </para>
/// <para>只能在介面執行緒上建立與呼叫；通知一律轉回建立時指定的同步內容。</para>
/// </remarks>
public sealed class FolderCommandStatus : IDisposable
{
    private readonly IFolderManagement? _management;
    private readonly FolderCommandTargets _targets;
    private readonly SyncStatusViewModel _status;
    private readonly IMailboxDirectory? _directory;
    private readonly SynchronizationContext _ui;
    private readonly Action<Exception> _onFailure;
    private readonly StringTable _text = FolderManagementStrings.Table;
    private FolderTarget? _loadedFor;
    private FolderCommandFacts? _facts;
    private int _generation;

    /// <param name="management">資料夾與標籤管理；沒有時（以範例資料啟動）傳 <see langword="null"/>，這時命令一律不可用。</param>
    /// <param name="targets">命令的作用對象。</param>
    /// <param name="status">帳號的同步狀態；建立、更名與刪除需要帳號是同步中或已同步。</param>
    /// <param name="directory">帳號目錄；它改變時重新讀取事實。沒有時不自動重新讀取。</param>
    /// <param name="uiContext">通知要轉送到的同步內容，通常是介面執行緒的同步內容。</param>
    /// <param name="onFailure">讀取事實失敗時呼叫。</param>
    public FolderCommandStatus(
        IFolderManagement? management,
        FolderCommandTargets targets,
        SyncStatusViewModel status,
        IMailboxDirectory? directory,
        SynchronizationContext uiContext,
        Action<Exception> onFailure)
    {
        ArgumentNullException.ThrowIfNull(targets);
        ArgumentNullException.ThrowIfNull(status);
        ArgumentNullException.ThrowIfNull(uiContext);
        ArgumentNullException.ThrowIfNull(onFailure);
        _management = management;
        _targets = targets;
        _status = status;
        _directory = directory;
        _ui = uiContext;
        _onFailure = onFailure;
        _targets.Changed += OnTargetChanged;
        _status.StatusChanged += OnStatusChanged;
        if (_directory is not null)
        {
            _directory.Changed += OnDirectoryChanged;
        }
    }

    /// <summary>命令的可用性可能已經改變；一律在介面執行緒上引發。</summary>
    public event EventHandler? Changed;

    /// <summary>有資料夾與標籤管理可以使用（不是以範例資料啟動）。</summary>
    public bool IsAvailable => _management is not null;

    /// <summary>最近一次讀取；供呼叫端等待或觀察失敗。</summary>
    public Task CurrentLoad { get; private set; } = Task.CompletedTask;

    /// <summary>命令代表的資料夾命令；不是資料夾命令時為 <see langword="null"/>。</summary>
    public static FolderCommandKind? KindOf(string commandId) => commandId switch
    {
        CommandIds.FolderMarkAllRead => FolderCommandKind.MarkAllRead,
        CommandIds.FolderCreate => FolderCommandKind.Create,
        CommandIds.FolderRename => FolderCommandKind.Rename,
        CommandIds.FolderDelete => FolderCommandKind.Delete,
        CommandIds.FolderEmpty => FolderCommandKind.Empty,
        CommandIds.FolderAssignRole => FolderCommandKind.AssignRole,
        _ => null,
    };

    /// <summary>
    /// 一個項目已經讀到的事實，帳號的狀態換成此刻的值；還沒讀到或已不存在時為 <see langword="null"/>。
    /// </summary>
    public FolderCommandFacts? FactsFor(FolderTarget target)
    {
        ArgumentNullException.ThrowIfNull(target);
        return _facts is { } facts && target == _loadedFor ? WithLiveAccount(target, facts) : null;
    }

    /// <summary>重新讀取一個項目的事實並保留它；讀完之後引發 <see cref="Changed"/>。</summary>
    /// <returns>事實（帳號的狀態是此刻的值）；項目已不存在或沒有資料夾與標籤管理時為 <see langword="null"/>。</returns>
    public async Task<FolderCommandFacts?> RefreshAsync(FolderTarget target, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(target);
        if (_management is null)
        {
            return null;
        }

        int generation = ++_generation;
        FolderCommandFacts? facts = await _management.GetFactsAsync(target, cancellationToken);

        // 讀取期間又開始了另一次讀取時，保留較新的那一次
        if (generation == _generation)
        {
            _loadedFor = target;
            _facts = facts;
            Changed?.Invoke(this, EventArgs.Empty);
        }

        return facts is null ? null : WithLiveAccount(target, facts);
    }

    /// <summary>
    /// 一個命令對一個項目此刻不可用的原因；可用時為 <see langword="null"/>。事實還沒讀到時只判斷是否適用。
    /// </summary>
    public string? ReasonFor(FolderCommandKind command, FolderTarget target)
    {
        ArgumentNullException.ThrowIfNull(target);
        if (_management is null)
        {
            return _text["Unavailable.OperationsUnavailable"];
        }

        if (FactsFor(target) is not { } facts)
        {
            return AppliesToKind(command, target.Kind) ? null : _text["Unavailable.NotApplicable"];
        }

        return Reason(command, target, facts);
    }

    /// <summary>
    /// 以已經讀到的事實判斷：不適用時說明這個項目沒有這個命令，帳號沒有連線時以帳號目前的狀態說明。
    /// </summary>
    public string? Reason(FolderCommandKind command, FolderTarget target, FolderCommandFacts facts)
    {
        ArgumentNullException.ThrowIfNull(target);
        ArgumentNullException.ThrowIfNull(facts);
        if (!FolderCommandAvailability.Applies(command, facts))
        {
            return _text["Unavailable.NotApplicable"];
        }

        return FolderCommandAvailability.Evaluate(command, facts) switch
        {
            null => null,
            FolderCommandUnavailableReason.AccountNotConnected => AccountStateText(target),
            { } reason => _text["Unavailable." + reason],
        };
    }

    /// <summary>工作脈絡的額外不可用原因；不是資料夾命令或沒有作用對象時為 <see langword="null"/>。</summary>
    public string? FindUnavailableReason(string commandId, CommandTarget? target) =>
        KindOf(commandId) is { } kind && target is { Kind: CommandTargetKind.Folder }
            ? ReasonFor(kind, FolderCommandTargets.TargetOf(target))
            : null;

    public void Dispose()
    {
        _targets.Changed -= OnTargetChanged;
        _status.StatusChanged -= OnStatusChanged;
        if (_directory is not null)
        {
            _directory.Changed -= OnDirectoryChanged;
        }
    }

    /// <summary>帳號節點只有新增，跨帳號檢視只有全部標為已讀；集合要看事實才知道。</summary>
    private static bool AppliesToKind(FolderCommandKind command, FolderTargetKind kind) => kind switch
    {
        FolderTargetKind.Account => command == FolderCommandKind.Create,
        FolderTargetKind.CrossAccountView => command == FolderCommandKind.MarkAllRead,
        _ => true,
    };

    /// <summary>帳號的狀態以同步狀態的即時值取代讀取時的值：連線與停用隨時會改變，不必重新讀取資料庫。</summary>
    private FolderCommandFacts WithLiveAccount(FolderTarget target, FolderCommandFacts facts)
    {
        if (target.Account is not { } account || _status.For(account).State is not { } state)
        {
            return facts;
        }

        return facts with
        {
            CanOperate = state != AccountSyncState.Disabled,
            IsConnected = state is AccountSyncState.Syncing or AccountSyncState.Synced,
        };
    }

    /// <summary>帳號沒有連線時的原因：帳號目前的狀態說明；狀態還不知道時是一般的說明。</summary>
    private string AccountStateText(FolderTarget target) =>
        target.Account is { } account && _status.For(account).Message is { Length: > 0 } message
            ? message
            : _text["Unavailable.AccountNotConnected"];

    private void Reload()
    {
        if (_targets.Current is { } target)
        {
            CurrentLoad = Observe(RefreshAsync(target, CancellationToken.None));
        }
        else
        {
            Changed?.Invoke(this, EventArgs.Empty);
        }
    }

    private void OnTargetChanged(object? sender, EventArgs e) => _ui.Post(_ => Reload(), null);

    private void OnDirectoryChanged(object? sender, EventArgs e) => _ui.Post(_ => Reload(), null);

    private void OnStatusChanged(object? sender, EventArgs e) => _ui.Post(_ => Changed?.Invoke(this, EventArgs.Empty), null);

    private async Task Observe(Task work)
    {
        try
        {
            await work;
        }
#pragma warning disable CA1031 // 可用性的讀取失敗不得讓應用程式結束；失敗交給呼叫端回報
        catch (Exception exception)
        {
            _onFailure(exception);
        }
#pragma warning restore CA1031
    }
}
