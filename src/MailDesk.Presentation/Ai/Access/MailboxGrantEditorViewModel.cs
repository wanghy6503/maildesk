using System.Collections.ObjectModel;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using MailDesk.Core.Ai.Access;
using MailDesk.Core.Mailbox;
using MailDesk.Presentation.Localization;

namespace MailDesk.Presentation.Ai.Access;

/// <summary>授權編輯需要的服務。</summary>
/// <param name="Access">存取政策：讀取與保存授權。</param>
/// <param name="Defaults">帳號加入授權時的預設排除（垃圾郵件與垃圾桶）。</param>
/// <param name="Directory">帳號與資料夾樹。</param>
public sealed record MailboxGrantEditorServices(IMailboxAccessPolicy Access, IMailboxGrantDefaults Defaults, IMailboxDirectory Directory)
{
    /// <summary>非預期的例外（記錄用）；使用者看到的是編輯器上的說明。</summary>
    public Action<Exception>? ReportFailure { get; init; }
}

/// <summary>授權等級的一個選項。</summary>
/// <param name="Level">等級。</param>
/// <param name="Text">說明：等級與它允許的事。</param>
public sealed record MailboxGrantLevelOption(MailboxAccessLevel Level, string Text);

/// <summary>帳號中的一個資料夾或標籤：是否排除。</summary>
public sealed class MailboxGrantFolderViewModel : ObservableObject
{
    private bool _isExcluded;

    /// <param name="folder">資料夾或標籤。</param>
    /// <param name="depth">在資料夾樹中的深度（最上層是 0）。</param>
    /// <param name="isExcluded">目前是否排除。</param>
    public MailboxGrantFolderViewModel(MailFolder folder, int depth, bool isExcluded)
    {
        ArgumentNullException.ThrowIfNull(folder);
        Id = folder.Id;
        Name = folder.Name;
        Role = folder.Role;
        IsLabel = folder.IsLabel;
        Depth = depth;
        _isExcluded = isExcluded;
    }

    public FolderId Id { get; }

    public string Name { get; }

    public FolderRole Role { get; }

    public bool IsLabel { get; }

    /// <summary>在資料夾樹中的深度；畫面以它縮排。</summary>
    public int Depth { get; }

    /// <summary>標籤的標示；資料夾是空字串。</summary>
    public string Tag => IsLabel ? MailboxGrantStrings.Get("Folder.LabelTag") : string.Empty;

    /// <summary>排除：討論串中任何一封郵件在這裡時，整個討論串都不可存取。</summary>
    public bool IsExcluded
    {
        get => _isExcluded;
        set => SetProperty(ref _isExcluded, value);
    }

    public string AutomationName => MailboxGrantStrings.Format("Folder.Exclude", Name);
}

/// <summary>授權中的一個帳號：是否允許存取，以及它的排除清單。</summary>
public sealed class MailboxGrantAccountViewModel : ObservableObject
{
    private readonly Action<MailboxGrantAccountViewModel> _granted;
    private readonly IReadOnlyList<FolderId> _unknownExclusions;
    private bool _isGranted;
    private IReadOnlyList<FolderId> _missing = [];

    internal MailboxGrantAccountViewModel(
        Account account,
        IReadOnlyList<MailboxGrantFolderViewModel> folders,
        bool isGranted,
        IReadOnlyList<FolderId> unknownExclusions,
        Action<MailboxGrantAccountViewModel> granted)
    {
        Id = account.Id;
        Title = MailboxGrantStrings.Format("Account.Title", account.Name, account.Address);
        Folders = folders;
        _isGranted = isGranted;
        _unknownExclusions = unknownExclusions;
        _granted = granted;
        ExcludeMissingCommand = new RelayCommand(ExcludeMissing, () => HasMissingExclusions);
    }

    public AccountId Id { get; }

    /// <summary>名稱與位址。</summary>
    public string Title { get; }

    public string GrantLabel => MailboxGrantStrings.Format("Account.Grant", Title);

    /// <summary>帳號的資料夾與標籤，依資料夾樹的順序攤平（子資料夾緊接在上層之後，以 <see cref="MailboxGrantFolderViewModel.Depth"/> 縮排）。</summary>
    public IReadOnlyList<MailboxGrantFolderViewModel> Folders { get; }

    public bool HasFolders => Folders.Count > 0;

    /// <summary>
    /// 允許存取。由使用者改為允許時，以 <see cref="IMailboxGrantDefaults.CreateAccountGrantAsync"/> 取得預設的排除（垃圾郵件與垃圾桶）並勾選；
    /// 使用者之後可以再取消排除。
    /// </summary>
    public bool IsGranted
    {
        get => _isGranted;
        set
        {
            if (!SetProperty(ref _isGranted, value))
            {
                return;
            }

            OnPropertyChanged(nameof(HasMissingExclusions));
            ExcludeMissingCommand.NotifyCanExecuteChanged();
            if (value)
            {
                _granted(this);
            }
        }
    }

    /// <summary>
    /// 已授權的帳號中，存在卻沒有排除的垃圾郵件或垃圾桶資料夾（授權建立時可能還沒同步到它們）；沒有時是空的。
    /// </summary>
    public IReadOnlyList<FolderId> MissingExclusions
    {
        get => _missing;
        internal set
        {
            _missing = value;
            OnPropertyChanged();
            OnPropertyChanged(nameof(HasMissingExclusions));
            ExcludeMissingCommand.NotifyCanExecuteChanged();
        }
    }

    public bool HasMissingExclusions => _isGranted && _missing.Count > 0;

    /// <summary>一鍵排除 <see cref="MissingExclusions"/>（在儲存之前只改變編輯中的內容）。</summary>
    public IRelayCommand ExcludeMissingCommand { get; }

    /// <summary>排除清單：勾選的資料夾，加上原本排除、但已不在資料夾樹中的識別碼（保留，不默默放寬）。</summary>
    internal IReadOnlyList<FolderId> ExcludedFolders => [.. Folders.Where(folder => folder.IsExcluded).Select(folder => folder.Id), .. _unknownExclusions];

    internal void Exclude(IEnumerable<FolderId> folders)
    {
        HashSet<FolderId> targets = [.. folders];
        foreach (MailboxGrantFolderViewModel folder in Folders.Where(folder => targets.Contains(folder.Id)))
        {
            folder.IsExcluded = true;
        }
    }

    private void ExcludeMissing()
    {
        Exclude(_missing);
        MissingExclusions = [];
    }
}

/// <summary>
/// 一種用戶端（「詢問信箱」助手或 MCP）的信箱存取授權的編輯：等級、可以存取的帳號，以及每個帳號排除的資料夾與標籤。
/// 介面以 <see cref="LoadAsync"/> 讀取目前的授權，使用者修改之後以 <see cref="Save"/> 保存；沒有保存就關閉時授權不變。
/// </summary>
/// <remarks>
/// <para>
/// 帳號加入授權時以 <see cref="IMailboxGrantDefaults.CreateAccountGrantAsync"/> 取得預設的排除（垃圾郵件與垃圾桶）；顯示既有的授權時，
/// 帳號的垃圾郵件或垃圾桶存在卻不在排除清單中，以 <see cref="MailboxGrantAccountViewModel.MissingExclusions"/> 提示並提供一鍵排除。
/// </para>
/// <para>助手與 MCP 的設定都使用這個型別與同一個控制項；只能在介面執行緒上使用。</para>
/// </remarks>
public sealed class MailboxGrantEditorViewModel : ObservableObject
{
    private readonly MailboxGrantEditorServices _services;
    private readonly StringTable _text = MailboxGrantStrings.Table;
    private readonly List<Task> _work = [];
    private MailboxGrantLevelOption _level;
    private bool _isLoaded;
    private string? _message;

    /// <param name="client">要編輯哪一種用戶端的授權。</param>
    /// <param name="services">服務。</param>
    public MailboxGrantEditorViewModel(AiClientKind client, MailboxGrantEditorServices services)
    {
        ArgumentNullException.ThrowIfNull(services);
        Client = client;
        _services = services;
        Levels =
        [
            new(MailboxAccessLevel.ReadOnly, _text["Level.ReadOnly"]),
            new(MailboxAccessLevel.Organize, _text["Level.Organize"]),
            new(MailboxAccessLevel.Draft, _text["Level.Draft"]),
            new(MailboxAccessLevel.Send, _text["Level.Send"]),
        ];
        _level = Levels[0];
    }

    public AiClientKind Client { get; }

    public string Heading => _text[Client == AiClientKind.Mcp ? "Heading.Mcp" : "Heading.Assistant"];

    public string Intro => _text["Intro"];

    public string LevelLabel => _text["Level.Label"];

    public string LevelNote => _text["Level.Note"];

    public string AccountsLabel => _text["Accounts.Label"];

    public string FoldersLabel => _text["Folders.Label"];

    public string FoldersNote => _text["Folders.Note"];

    public string FoldersEmpty => _text["Folders.Empty"];

    public string MissingNotice => _text["Missing.Notice"];

    public string MissingExcludeLabel => _text["Missing.Exclude"];

    public string SaveLabel => _text["Save"];

    public string CancelLabel => _text["Cancel"];

    /// <summary>沒有任何帳號時的說明；有帳號時為 <see langword="null"/>。</summary>
    public string? AccountsEmpty => _isLoaded && Accounts.Count == 0 ? _text["Accounts.Empty"] : null;

    /// <summary>四個等級，由低到高；較高的等級包含較低的。</summary>
    public IReadOnlyList<MailboxGrantLevelOption> Levels { get; }

    public MailboxGrantLevelOption SelectedLevel
    {
        get => _level;
        set => SetProperty(ref _level, value ?? Levels[0]);
    }

    /// <summary>所有帳號，依導覽的順序；勾選的才在授權中。</summary>
    public ObservableCollection<MailboxGrantAccountViewModel> Accounts { get; } = [];

    /// <summary>讀取或保存失敗的說明；沒有時為 <see langword="null"/>。</summary>
    public string? Message
    {
        get => _message;
        private set => SetProperty(ref _message, value);
    }

    /// <summary>已讀取完成；之前不應保存。</summary>
    public bool IsLoaded
    {
        get => _isLoaded;
        private set
        {
            if (SetProperty(ref _isLoaded, value))
            {
                OnPropertyChanged(nameof(AccountsEmpty));
            }
        }
    }

    /// <summary>進行中的預設排除讀取（帳號剛加入授權時）；供呼叫端與測試等待，這個工作本身不會失敗。</summary>
    public Task CurrentWork => Task.WhenAll([.. _work]);

    /// <summary>讀取帳號、資料夾樹與目前的授權。讀取失敗時以 <see cref="Message"/> 說明，<see cref="IsLoaded"/> 維持否。</summary>
    public async Task LoadAsync(CancellationToken cancellationToken)
    {
        try
        {
            MailboxDirectory directory = await _services.Directory.GetAsync(cancellationToken).ConfigureAwait(true);
            MailboxGrant grant = _services.Access.GetGrant(Client);
            SelectedLevel = Levels.FirstOrDefault(option => option.Level == grant.Level) ?? Levels[0];
            Accounts.Clear();
            foreach (AccountFolders entry in directory.Accounts)
            {
                AccountGrant? granted = grant.Accounts.FirstOrDefault(account => account.Account == entry.Account.Id);
                HashSet<FolderId> excluded = [.. granted?.ExcludedFolders ?? []];
                List<MailboxGrantFolderViewModel> folders = [.. Flatten(entry.Folders, 0).Select(item => new MailboxGrantFolderViewModel(item.Folder, item.Depth, excluded.Contains(item.Folder.Id)))];
                FolderId[] unknown = [.. excluded.Where(id => !folders.Exists(folder => folder.Id == id))];
                var account = new MailboxGrantAccountViewModel(entry.Account, folders, granted is not null, unknown, OnGranted);
                if (granted is not null)
                {
                    AccountGrant defaults = await _services.Defaults.CreateAccountGrantAsync(entry.Account.Id, cancellationToken).ConfigureAwait(true);
                    account.MissingExclusions = [.. defaults.ExcludedFolders.Where(id => !excluded.Contains(id) && folders.Exists(folder => folder.Id == id))];
                }

                Accounts.Add(account);
            }

            Message = null;
            IsLoaded = true;
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
            throw;
        }
#pragma warning disable CA1031 // 讀取失敗就地說明，不讓例外離開介面
        catch (Exception exception)
#pragma warning restore CA1031
        {
            _services.ReportFailure?.Invoke(exception);
            Message = _text["LoadFailed"];
        }
    }

    /// <summary>以編輯中的內容組成授權：勾選的帳號與它們的排除清單。</summary>
    public MailboxGrant BuildGrant() => new(
        SelectedLevel.Level,
        [.. Accounts.Where(account => account.IsGranted).Select(account => new AccountGrant(account.Id, account.ExcludedFolders))]);

    /// <summary>保存編輯中的授權；立即生效（下一次工具呼叫與下一個問題）。尚未讀取完成或保存失敗時傳回否並說明。</summary>
    public bool Save()
    {
        if (!IsLoaded)
        {
            return false;
        }

        try
        {
            _services.Access.SetGrant(Client, BuildGrant());
            Message = null;
            return true;
        }
#pragma warning disable CA1031 // 保存失敗就地說明，授權維持原狀
        catch (Exception exception)
#pragma warning restore CA1031
        {
            _services.ReportFailure?.Invoke(exception);
            Message = _text["SaveFailed"];
            return false;
        }
    }

    private void OnGranted(MailboxGrantAccountViewModel account)
    {
        Task work = ApplyDefaultsAsync(account);
        _work.Add(work);
        OnPropertyChanged(nameof(CurrentWork));
    }

    private async Task ApplyDefaultsAsync(MailboxGrantAccountViewModel account)
    {
        try
        {
            AccountGrant defaults = await _services.Defaults.CreateAccountGrantAsync(account.Id, CancellationToken.None).ConfigureAwait(true);
            account.Exclude(defaults.ExcludedFolders);
            account.MissingExclusions = [];
        }
#pragma warning disable CA1031 // 取得預設失敗時不排除任何資料夾，使用者仍可以自行勾選；原因記在日誌
        catch (Exception exception)
#pragma warning restore CA1031
        {
            _services.ReportFailure?.Invoke(exception);
        }
    }

    private static IEnumerable<(MailFolder Folder, int Depth)> Flatten(IReadOnlyList<MailFolder> folders, int depth)
    {
        foreach (MailFolder folder in folders)
        {
            yield return (folder, depth);
            foreach ((MailFolder Folder, int Depth) child in Flatten(folder.Children, depth + 1))
            {
                yield return child;
            }
        }
    }
}
