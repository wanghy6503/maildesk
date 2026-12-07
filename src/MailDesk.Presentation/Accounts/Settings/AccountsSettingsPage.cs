using System.Collections.ObjectModel;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using MailDesk.Core.Accounts;
using MailDesk.Core.Conversion;
using MailDesk.Core.Mailbox;
using MailDesk.Presentation.Settings.Center;

namespace MailDesk.Presentation.Accounts.Settings;

/// <summary>
/// 設定中心「帳號與寄件身分」分類的帳號頁：所有帳號（含本機封存）與它們的狀態、排列順序、新增帳號，以及選取的帳號的詳細設定
/// （<see cref="AccountDetailViewModel"/>）。資料夾窗格、帳號的右鍵選單與其他入口的變更經由擁有者服務的通知立即反映。
/// </summary>
/// <remarks>
/// <para>
/// 深連結：<see cref="AccountSettingsLink.Show"/> 記下要選取的帳號，頁面建立時（<see cref="LoadAsync"/>）或已開啟時取走它、選取帳號並展開指定的部分；
/// 設定中心同時捲動到 <see cref="ItemFor"/> 標示的清單項目。直接以 <see cref="ISettingsCenterLauncher.Open"/> 開啟時只會捲動，
/// 要選取帳號請經由 <see cref="AccountSettingsLink"/> 或 <see cref="Show"/>。
/// </para>
/// <para>只能在介面執行緒上使用。</para>
/// </remarks>
public sealed class AccountsSettingsPage : ObservableObject, ISettingsCenterPage
{
    /// <summary>頁面識別碼。</summary>
    public const string PageId = "accounts";

    /// <summary>可以搜尋的項目：帳號清單與排列順序。</summary>
    public const string ListItem = "accountList";

    /// <summary>可以搜尋的項目：新增帳號。</summary>
    public const string AddItem = "addAccount";

    /// <summary>可以搜尋的項目：帳號的顯示名稱。</summary>
    public const string NameItem = "name";

    /// <summary>可以搜尋的項目：識別色。</summary>
    public const string ColorItem = "color";

    /// <summary>可以搜尋的項目：帳號的新郵件通知。</summary>
    public const string NotificationsItem = "notifications";

    /// <summary>可以搜尋的項目：中文顯示的帳號覆寫。</summary>
    public const string ChineseDisplayItem = "chineseDisplay";

    /// <summary>可以搜尋的項目：智慧整理。</summary>
    public const string SmartTriageItem = "smartTriage";

    /// <summary>可以搜尋的項目：寄件暫停。</summary>
    public const string SendingPausedItem = "sendingPaused";

    /// <summary>可以搜尋的項目：資料夾用途（本機封存是資料夾清單）。</summary>
    public const string FoldersItem = "folders";

    /// <summary>可以搜尋的項目：寄件身分。</summary>
    public const string IdentitiesItem = "identities";

    /// <summary>可以搜尋的項目：停用與啟用。</summary>
    public const string EnabledItem = "enabled";

    /// <summary>可以搜尋的項目：狀態、連線設定、重新登入、憑證與說明。</summary>
    public const string ConnectionItem = "connection";

    /// <summary>可以搜尋的項目：移除帳號。</summary>
    public const string RemoveItem = "remove";

    private static readonly (string Id, string Key)[] Entries =
    [
        (ListItem, "List"),
        (AddItem, "Add"),
        (NameItem, "Name"),
        (ColorItem, "Color"),
        (NotificationsItem, "Notifications"),
        (ChineseDisplayItem, "Chinese"),
        (SmartTriageItem, "SmartTriage"),
        (SendingPausedItem, "SendingPaused"),
        (FoldersItem, "Folders"),
        (IdentitiesItem, "Identities"),
        (EnabledItem, "Enabled"),
        (ConnectionItem, "Connection"),
        (RemoveItem, "Remove"),
    ];

    private readonly AccountsSettingsServices _services;
    private readonly SettingsCenterPageContext _context;
    private AccountRowViewModel? _selected;
    private AccountDetailViewModel? _detail;
    private MailboxDirectory? _directory;
    private string? _message;
    private bool _loadFailed;
    private bool _loaded;
    private bool _disposed;
    private int _version;

    /// <param name="services">帳號頁的服務。</param>
    /// <param name="context">設定中心的環境。</param>
    public AccountsSettingsPage(AccountsSettingsServices services, SettingsCenterPageContext context)
    {
        ArgumentNullException.ThrowIfNull(services);
        ArgumentNullException.ThrowIfNull(context);
        _services = services;
        _context = context;
        AddAccountCommand = new RelayCommand(() => _services.Navigation.AddAccount());
        RetryCommand = new AsyncRelayCommand(ReloadAsync);
    }

    /// <summary>登錄時的資料：分類「帳號與寄件身分」、順序 100、標題與可以搜尋的項目。</summary>
    public static SettingsCenterPageDescriptor Descriptor { get; } = new(
        PageId,
        SettingsCategory.AccountsAndIdentities,
        100,
        () => AccountsSettingsStrings.Get("Page.Title"),
        () =>
        [
            .. Entries.Select(entry => new SettingsSearchEntry(
                entry.Id,
                AccountsSettingsStrings.Get("Item." + entry.Key + ".Title"),
                AccountsSettingsStrings.Get("Item." + entry.Key + ".Description"),
                AccountsSettingsStrings.Get("Item." + entry.Key + ".Keywords").Split(';', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries))),
        ]);

    public string Id => PageId;

    /// <summary>
    /// 指向一個帳號的項目識別碼（<c>account-</c> 加上帳號識別碼的十進位）：清單中那個帳號的列以它標示。
    /// 健康檢查與需要處理中心的帳號動作以 <c>ISettingsCenterLauncher.Open(PageId, ItemFor(account))</c> 捲動到它；
    /// 要同時選取帳號，經由 <see cref="AccountSettingsLink.Show"/>。
    /// </summary>
    public static string ItemFor(AccountId account) => AccountItemIds.For(account);

    /// <summary>所有帳號，依排列順序（與資料夾窗格相同）。</summary>
    public ObservableCollection<AccountRowViewModel> Accounts { get; } = [];

    /// <summary>選取的帳號；它的詳細設定是 <see cref="Detail"/>。</summary>
    public AccountRowViewModel? Selected
    {
        get => _selected;
        set
        {
            if (SetProperty(ref _selected, value))
            {
                CreateDetail();
            }
        }
    }

    /// <summary>選取的帳號的詳細設定；沒有選取時為 <see langword="null"/>。</summary>
    public AccountDetailViewModel? Detail
    {
        get => _detail;
        private set => SetProperty(ref _detail, value);
    }

    /// <summary>沒有任何帳號時的說明。</summary>
    public string? EmptyText => _loaded && Accounts.Count == 0 && !_loadFailed ? AccountsSettingsStrings.Get("List.Empty") : null;

    /// <summary>讀取失敗：說明並提供重試。</summary>
    public bool LoadFailed
    {
        get => _loadFailed;
        private set => SetProperty(ref _loadFailed, value);
    }

    /// <summary>頁面層級的結果（例如移除帳號、排列順序的失敗）；沒有時為 <see langword="null"/>。</summary>
    public string? Message
    {
        get => _message;
        private set => SetProperty(ref _message, value);
    }

    /// <summary>在主視窗開啟帳號新增精靈。</summary>
    public IRelayCommand AddAccountCommand { get; }

    /// <summary>讀取失敗後重試。</summary>
    public IAsyncRelayCommand RetryCommand { get; }

    /// <summary>最近一次讀取或排列；供呼叫端等待。</summary>
    public Task CurrentWork { get; private set; } = Task.CompletedTask;

    public async Task LoadAsync()
    {
        _services.Directory.Changed += OnDirectoryChanged;
        _services.Status.StatusChanged += OnStatusChanged;
        _services.Link.Requested += OnLinkRequested;
        if (_services.SendingReader is { } sending)
        {
            sending.Changed += OnDirectoryChanged;
        }

        if (_services.Notifications is { } notifications)
        {
            notifications.Changed += OnSwitchesChanged;
        }

        if (_services.SmartTriage is { } triage)
        {
            triage.Changed += OnSwitchesChanged;
        }

        if (_services.Conversion is { } conversion)
        {
            conversion.Changed += OnConversionChanged;
        }

        await ReloadAsync();
        ApplyLink();
    }

    public Task<bool> ConfirmLeaveAsync() => Task.FromResult(true);

    /// <summary>選取帳號並展開指定的部分；帳號不在清單中時不做任何事。</summary>
    public void Show(AccountId account, AccountSettingsFocus focus = AccountSettingsFocus.Details)
    {
        if (Accounts.FirstOrDefault(row => row.Id == account) is not { } row)
        {
            return;
        }

        Selected = row;
        Detail?.Focus(focus);
    }

    public void Dispose()
    {
        if (_disposed)
        {
            return;
        }

        _disposed = true;
        _services.Directory.Changed -= OnDirectoryChanged;
        _services.Status.StatusChanged -= OnStatusChanged;
        _services.Link.Requested -= OnLinkRequested;
        if (_services.SendingReader is { } sending)
        {
            sending.Changed -= OnDirectoryChanged;
        }

        if (_services.Notifications is { } notifications)
        {
            notifications.Changed -= OnSwitchesChanged;
        }

        if (_services.SmartTriage is { } triage)
        {
            triage.Changed -= OnSwitchesChanged;
        }

        if (_services.Conversion is { } conversion)
        {
            conversion.Changed -= OnConversionChanged;
        }

        _detail?.Dispose();
    }

    private static IReadOnlyList<MailFolder> FoldersOf(MailboxDirectory? directory, AccountId account) =>
        directory?.Accounts.FirstOrDefault(entry => entry.Account.Id == account)?.Folders ?? [];

    private void OnDirectoryChanged(object? sender, EventArgs e) => _services.Ui.Post(_ => Reload(), null);

    private void OnSwitchesChanged(object? sender, EventArgs e) => _services.Ui.Post(_ => _detail?.RefreshSwitches(), null);

    private void OnConversionChanged(object? sender, DisplayConversionChangedEventArgs e)
    {
        if ((e.Changes & (DisplayConversionChanges.GlobalMode | DisplayConversionChanges.AccountModes)) != 0)
        {
            OnSwitchesChanged(sender, e);
        }
    }

    private void OnStatusChanged(object? sender, EventArgs e)
    {
        foreach (AccountRowViewModel row in Accounts)
        {
            row.RefreshStatus();
        }

        _detail?.RefreshStatus();
    }

    private void OnLinkRequested(object? sender, EventArgs e) => ApplyLink();

    private void ApplyLink()
    {
        if (!_loaded || _services.Link.Take() is not { } request)
        {
            return;
        }

        Show(request.Account, request.Focus);
    }

    private void Reload()
    {
        if (!_disposed)
        {
            CurrentWork = ReloadAsync();
        }
    }

    /// <summary>
    /// 重新讀取帳號與資料夾：既有的列與詳細設定就地更新（編輯中的名稱保留），新的帳號加入、移除的帳號拿掉，順序與資料庫相同。
    /// 較舊的讀取在較新的之後才完成時丟棄它的結果。
    /// </summary>
    private async Task ReloadAsync()
    {
        int version = ++_version;
        IReadOnlyList<AccountProfile> profiles;
        MailboxDirectory directory;
        try
        {
            profiles = await _services.Profiles.ListAsync(_context.Lifetime);
            directory = await _services.Directory.GetAsync(_context.Lifetime);
        }
        catch (OperationCanceledException)
        {
            return;
        }
#pragma warning disable CA1031 // 讀取失敗不得讓應用程式結束；記錄並就地說明，提供重試
        catch (Exception exception)
#pragma warning restore CA1031
        {
            _services.ReportFailure?.Invoke(exception);
            if (version == _version && !_disposed)
            {
                LoadFailed = true;
                OnPropertyChanged(nameof(EmptyText));
            }

            return;
        }

        if (version != _version || _disposed)
        {
            return;
        }

        LoadFailed = false;
        _directory = directory;
        Apply(profiles);
        _loaded = true;
        OnPropertyChanged(nameof(EmptyText));
    }

    private void Apply(IReadOnlyList<AccountProfile> profiles)
    {
        var existing = Accounts.ToDictionary(row => row.Id);
        for (int index = 0; index < profiles.Count; index++)
        {
            AccountProfile profile = profiles[index];
            if (existing.Remove(profile.Id, out AccountRowViewModel? row))
            {
                row.Update(profile);
                int current = Accounts.IndexOf(row);
                if (current != index)
                {
                    Accounts.Move(current, index);
                }
            }
            else
            {
                Accounts.Insert(index, new AccountRowViewModel(profile, profile.IsLocalArchive ? null : _services.Status.For(profile.Id), MoveAsync));
            }
        }

        foreach (AccountRowViewModel gone in existing.Values)
        {
            Accounts.Remove(gone);
        }

        UpdatePositions();
        if (_selected is null || !Accounts.Contains(_selected))
        {
            Selected = Accounts.FirstOrDefault();
        }
        else if (_detail is { } detail)
        {
            detail.Update(_selected.Profile, FoldersOf(_directory, _selected.Id));
        }
    }

    private void UpdatePositions()
    {
        for (int index = 0; index < Accounts.Count; index++)
        {
            Accounts[index].SetPosition(index > 0, index < Accounts.Count - 1);
        }
    }

    private void CreateDetail()
    {
        _detail?.Dispose();
        Detail = _selected is { } row
            ? new AccountDetailViewModel(_services, _context, row.Profile, FoldersOf(_directory, row.Id), text => Message = text)
            : null;
    }

    /// <summary>上移或下移一個位置：清單立即改變，排列順序經由帳號用例保存；失敗時說明並依資料庫重新讀取。</summary>
    private async Task MoveAsync(AccountRowViewModel row, int delta)
    {
        int index = Accounts.IndexOf(row);
        int target = index + delta;
        if (index < 0 || target < 0 || target >= Accounts.Count)
        {
            return;
        }

        Message = null;
        Accounts.Move(index, target);
        UpdatePositions();
        try
        {
            await _services.Accounts.ReorderAsync([.. Accounts.Select(account => account.Id)], _context.Lifetime);
        }
        catch (OperationCanceledException)
        {
            // 設定中心關閉中
        }
#pragma warning disable CA1031 // 寫入失敗不得讓應用程式結束；記錄、就地說明並回到資料庫中的順序
        catch (Exception exception)
#pragma warning restore CA1031
        {
            _services.ReportFailure?.Invoke(exception);
            Message = AccountsSettingsStrings.Get("Order.Failed");
            await ReloadAsync();
        }
    }
}
