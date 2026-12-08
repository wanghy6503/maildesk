using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using MailDesk.Core.Accounts;
using MailDesk.Core.Conversion;
using MailDesk.Core.Mailbox;
using MailDesk.Core.Sync;
using MailDesk.Presentation.Folders;
using MailDesk.Presentation.Maintenance;
using MailDesk.Presentation.Restore;
using MailDesk.Presentation.Settings.Center;
using MailDesk.Presentation.Status;

namespace MailDesk.Presentation.Accounts.Settings;

/// <summary>識別色的一個選項。</summary>
/// <param name="Index">識別色的索引，1 到 8。</param>
/// <param name="Name">輔助技術讀出的名稱。</param>
public sealed record IdentityColorChoice(int Index, string Name)
{
    public override string ToString() => Name;
}

/// <summary>中文顯示的帳號覆寫的一個選項。</summary>
/// <param name="Mode">覆寫的模式；<see langword="null"/> 是沿用全域設定。</param>
/// <param name="Label">顯示的文字。</param>
public sealed record ChineseDisplayChoice(ChineseConversionMode? Mode, string Label)
{
    public override string ToString() => Label;
}

/// <summary>指定了用途的一個資料夾。</summary>
/// <param name="Folder">資料夾。</param>
/// <param name="RoleName">用途的名稱。</param>
/// <param name="FolderName">資料夾在資料夾窗格中的路徑。</param>
/// <param name="ChangeCommand">為這個資料夾開啟「指定用途」。</param>
public sealed record FolderRoleRow(FolderId Folder, string RoleName, string FolderName, IRelayCommand ChangeCommand)
{
    /// <summary>輔助技術讀出的名稱：用途與資料夾。</summary>
    public string AutomationName => AccountsSettingsStrings.Format("FolderRoles.RowName", RoleName, FolderName);

    /// <summary>「變更」按鈕讀出的名稱。</summary>
    public string ChangeName => AccountsSettingsStrings.Format("FolderRoles.ChangeName", FolderName);

    public override string ToString() => AutomationName;
}

/// <summary>可以指定用途的一個資料夾。</summary>
/// <param name="Folder">資料夾。</param>
/// <param name="Name">資料夾在資料夾窗格中的路徑。</param>
public sealed record FolderChoice(FolderId Folder, string Name)
{
    public override string ToString() => Name;
}

/// <summary>
/// 一個帳號的詳細設定。有伺服器的帳號：顯示名稱、識別色、新郵件通知、中文顯示的覆寫、智慧整理、寄件暫停、資料夾用途、寄件身分、
/// 停用與啟用、連線設定（重新設定）、重新登入、不受信任的憑證、狀態的說明、通訊錄與行事曆的同步，以及移除。本機封存：只有名稱與資料夾（它的移除在資料夾窗格的右鍵選單）。
/// </summary>
/// <remarks>
/// <para>
/// 每個欄位經由它的擁有者服務寫入，寫入之後立即生效；其他入口的變更由頁面轉來的通知反映。寫入失敗時就地說明
/// （<see cref="Message"/>），欄位回到寫入之前的值。
/// </para>
/// <para>只能在介面執行緒上使用。</para>
/// </remarks>
public sealed class AccountDetailViewModel : ObservableObject, IDisposable
{
    private static readonly FolderRole[] AssignableRoles = [FolderRole.Sent, FolderRole.Drafts, FolderRole.Archive, FolderRole.Junk, FolderRole.Trash];

    private readonly AccountsSettingsServices _services;
    private readonly SettingsCenterPageContext _context;
    private readonly Action<string?> _report;
    private readonly AccountStatusViewModel? _status;
    private AccountProfile _profile;
    private string _nameText;
    private string? _message;
    private bool _enabled;
    private bool _sendingPaused;
    private bool _isSignInOpen;
    private bool _isCertificateOpen;
    private bool _isHelpOpen;
    private string? _certificateMessage;
    private ServerCheckViewModel? _certificate;
    private FolderChoice? _selectedFolder;

    /// <param name="services">頁面的服務。</param>
    /// <param name="context">設定中心的環境：確認對話框、切換頁面與關閉時的取消。</param>
    /// <param name="profile">帳號的設定資料。</param>
    /// <param name="folders">帳號的資料夾樹。</param>
    /// <param name="report">移除帳號之後的結果文字（帳號已不在清單中，所以由頁面顯示）。</param>
    internal AccountDetailViewModel(
        AccountsSettingsServices services,
        SettingsCenterPageContext context,
        AccountProfile profile,
        IReadOnlyList<MailFolder> folders,
        Action<string?> report)
    {
        _services = services;
        _context = context;
        _report = report;
        _profile = profile;
        _nameText = profile.DisplayName;
        _enabled = profile.Enabled;
        _sendingPaused = profile.SendingPaused;
        _status = profile.IsLocalArchive ? null : services.Status.For(profile.Id);
        ColorChoices = [.. Enumerable.Range(1, 8).Select(index => new IdentityColorChoice(index, AccountsSettingsStrings.Format("Color.Name", index)))];
        SaveNameCommand = new AsyncRelayCommand(SaveNameAsync);
        AssignRoleCommand = new RelayCommand(() => AssignRole(_selectedFolder?.Folder), () => _selectedFolder is not null);
        OpenIdentitiesCommand = new RelayCommand(() => _services.Navigation.OpenIdentities(Id));
        ReconfigureCommand = new AsyncRelayCommand(() => Observe(_services.Navigation.ReconfigureAsync(Id)));
        OpenSignInCommand = new RelayCommand(() => IsSignInOpen = !IsSignInOpen);
        OpenHelpCommand = new RelayCommand(() => IsHelpOpen = !IsHelpOpen);
        OpenCertificateCommand = new RelayCommand(() => IsCertificateOpen = !IsCertificateOpen, () => _certificate is not null);
        OpenRestoreReviewCommand = new RelayCommand(() => _context.ShowPage(RestoreReviewPageViewModel.PageId));
        RemoveCommand = new AsyncRelayCommand(RemoveAsync, () => IsServerAccount);
        SignIn = new AccountSignInViewModel(services, profile.Id, context.Lifetime);
        Folders = [];
        RoleFolders = [];
        ArchiveFolders = [];
        SetFolders(folders);
        RefreshStatus();
        if (IsServerAccount)
        {
            ContactSync = services.ContactSync is { } contactSync ? new ContactSyncSectionViewModel(services, context, profile.Id, contactSync) : null;
            CalendarSync = services.CalendarSync is { } calendarSync ? new CalendarSyncSectionViewModel(services, context, profile.Id, calendarSync) : null;
            _ = ContactSync?.LoadAsync();
            _ = CalendarSync?.LoadAsync();
        }
    }

    public AccountId Id => _profile.Id;

    public bool IsLocalArchive => _profile.IsLocalArchive;

    public bool IsServerAccount => !_profile.IsLocalArchive;

    /// <summary>標題：顯示名稱，沒有時是位址。</summary>
    public string Title => AccountRowViewModel.DisplayNameOf(_profile);

    /// <summary>位址；本機封存是「只在這台電腦上」的說明。</summary>
    public string Address => _profile.IsLocalArchive ? AccountsSettingsStrings.Get("LocalArchive.Address") : _profile.Address;

    /// <summary>上一個動作的結果或失敗的說明；沒有時為 <see langword="null"/>。</summary>
    public string? Message
    {
        get => _message;
        private set => SetProperty(ref _message, value);
    }

    /// <summary>最近一次寫入；供呼叫端等待。</summary>
    public Task CurrentWork { get; private set; } = Task.CompletedTask;

    // ---- 名稱 ----

    /// <summary>編輯中的名稱；按下「重新命名」（或 Enter）才保存。</summary>
    public string NameText
    {
        get => _nameText;
        set => SetProperty(ref _nameText, value ?? string.Empty);
    }

    /// <summary>保存名稱：有伺服器的帳號經由帳號用例（可以是空的，改以位址顯示），本機封存經由本機封存的改名（不能是空的）。</summary>
    public IAsyncRelayCommand SaveNameCommand { get; }

    // ---- 識別色 ----

    public IReadOnlyList<IdentityColorChoice> ColorChoices { get; }

    /// <summary>目前的識別色；改變時立即保存。本機封存只有名稱與資料夾，不在這裡改變。</summary>
    public IdentityColorChoice SelectedColor
    {
        get => ColorChoices[Math.Clamp(_profile.IdentityColor, 1, 8) - 1];
        set
        {
            if (value is null || IsLocalArchive || value.Index == _profile.IdentityColor)
            {
                return;
            }

            int previous = _profile.IdentityColor;
            _profile = _profile with { IdentityColor = value.Index };
            OnPropertyChanged();
            Run(SetColorAsync(value.Index, previous));
        }
    }

    // ---- 新郵件通知 ----

    public bool HasNotifications => IsServerAccount && _services.Notifications is not null;

    /// <summary>這個帳號的新郵件通知（全域開關另外在「通知」頁）。</summary>
    public bool NotificationsEnabled
    {
        get => _services.Notifications?.Current.IsEnabledFor(Id) ?? false;
        set
        {
            if (_services.Notifications is not { } notifications || value == NotificationsEnabled)
            {
                return;
            }

            Message = null;
            try
            {
                notifications.SetAccountEnabled(Id, value);
            }
#pragma warning disable CA1031 // 設定的寫入失敗不得讓應用程式結束；設定維持原狀，記錄並就地說明
            catch (Exception exception)
#pragma warning restore CA1031
            {
                Fail(exception);
            }

            OnPropertyChanged();
        }
    }

    // ---- 中文顯示 ----

    public bool HasChineseDisplay => IsServerAccount && _services.Conversion is not null;

    /// <summary>沿用全域與三種模式；全域的選項附上目前的全域模式。</summary>
    public IReadOnlyList<ChineseDisplayChoice> ChineseDisplayChoices =>
    [
        new(null, AccountsSettingsStrings.Format("Chinese.Global", ModeName(_services.Conversion?.Current.GlobalMode ?? ChineseConversionMode.Off))),
        new(ChineseConversionMode.Off, ModeName(ChineseConversionMode.Off)),
        new(ChineseConversionMode.TaiwanCharacters, ModeName(ChineseConversionMode.TaiwanCharacters)),
        new(ChineseConversionMode.TaiwanPhrases, ModeName(ChineseConversionMode.TaiwanPhrases)),
    ];

    /// <summary>目前的覆寫；改變時經由中文顯示服務保存。</summary>
    public ChineseDisplayChoice SelectedChineseDisplay
    {
        get
        {
            ChineseConversionMode? mode = _services.Conversion?.Current.AccountModes.TryGetValue(Id, out ChineseConversionMode value) == true ? value : null;
            return ChineseDisplayChoices.First(choice => choice.Mode == mode);
        }
        set
        {
            if (value is null || _services.Conversion is not { } conversion || value.Mode == SelectedChineseDisplay.Mode)
            {
                return;
            }

            Run(SetChineseDisplayAsync(conversion, value.Mode));
        }
    }

    // ---- 智慧整理 ----

    public bool HasSmartTriage => IsServerAccount && _services.SmartTriage is not null;

    /// <summary>
    /// 這個帳號的智慧整理。關閉立即保存（保留每日上限）；開啟要先確認資料外傳，所以開啟 AI 管理視窗的「智慧整理」分頁，在那裡確認後啟用。
    /// </summary>
    public bool SmartTriageEnabled
    {
        get => _services.SmartTriage?.ForAccount(Id).Enabled ?? false;
        set
        {
            if (_services.SmartTriage is not { } triage || value == SmartTriageEnabled)
            {
                return;
            }

            Message = null;
            if (value)
            {
                _services.Navigation.OpenSmartTriageSettings();
                Message = AccountsSettingsStrings.Get("SmartTriage.EnableInAi");
            }
            else
            {
                try
                {
                    triage.Save(triage.ForAccount(Id) with { Enabled = false });
                }
#pragma warning disable CA1031 // 設定的寫入失敗不得讓應用程式結束；設定維持原狀，記錄並就地說明
                catch (Exception exception)
#pragma warning restore CA1031
                {
                    Fail(exception);
                }
            }

            OnPropertyChanged();
        }
    }

    // ---- 寄件暫停 ----

    public bool HasSendingPause => IsServerAccount && _services.Sending is not null;

    /// <summary>暫停寄件：待送出的郵件留在待寄匣，不開始寄送；取消暫停後繼續。</summary>
    public bool SendingPaused
    {
        get => _sendingPaused;
        set
        {
            if (_services.Sending is not { } sending || value == _sendingPaused)
            {
                return;
            }

            _sendingPaused = value;
            OnPropertyChanged();
            Run(SetSendingPausedAsync(sending, value));
        }
    }

    // ---- 停用與啟用 ----

    /// <summary>帳號啟用；停用時不同步、不收發郵件，郵件、設定與機密都保留。</summary>
    public bool Enabled
    {
        get => _enabled;
        set
        {
            if (IsLocalArchive || value == _enabled)
            {
                return;
            }

            _enabled = value;
            OnPropertyChanged();
            Run(SetEnabledAsync(value));
        }
    }

    // ---- 資料夾 ----

    /// <summary>指定了用途的資料夾（寄件備份、草稿、封存、垃圾郵件、垃圾桶）。</summary>
    public IReadOnlyList<FolderRoleRow> RoleFolders { get; private set; }

    /// <summary>可以指定用途的資料夾。</summary>
    public IReadOnlyList<FolderChoice> Folders { get; private set; }

    public FolderChoice? SelectedFolder
    {
        get => _selectedFolder;
        set
        {
            if (SetProperty(ref _selectedFolder, value))
            {
                AssignRoleCommand.NotifyCanExecuteChanged();
            }
        }
    }

    /// <summary>為選擇的資料夾開啟主視窗的「指定用途」。</summary>
    public IRelayCommand AssignRoleCommand { get; }

    /// <summary>本機封存的資料夾名稱（只顯示；資料夾的新增、改名與刪除在資料夾窗格的右鍵選單）。</summary>
    public IReadOnlyList<string> ArchiveFolders { get; private set; }

    // ---- 寄件身分 ----

    /// <summary>開啟寄件身分的管理視窗並選取這個帳號。</summary>
    public IRelayCommand OpenIdentitiesCommand { get; }

    // ---- 狀態、連線設定、重新登入、憑證與說明 ----

    /// <summary>帳號狀態的說明。</summary>
    public string StatusText { get; private set; } = string.Empty;

    /// <summary>設定檔由備份還原、同步暫停中：說明並提供「前往還原核對」。重新登入照常可以做。</summary>
    public bool IsRestoreHeld => _status?.State == AccountSyncState.RestoreHeld;

    public IRelayCommand OpenRestoreReviewCommand { get; }

    /// <summary>在主視窗開啟精靈的設定步驟並帶入現有的設定。</summary>
    public IAsyncRelayCommand ReconfigureCommand { get; }

    /// <summary>重新登入。</summary>
    public AccountSignInViewModel SignIn { get; }

    public bool IsSignInOpen
    {
        get => _isSignInOpen;
        set
        {
            if (SetProperty(ref _isSignInOpen, value) && value && SignIn.Method == AccountSignInMethod.Unknown)
            {
                Run(SignIn.LoadAsync());
            }
        }
    }

    public IRelayCommand OpenSignInCommand { get; }

    /// <summary>伺服器出示的不受信任的憑證（帳號狀態需要檢視憑證時）；沒有時為 <see langword="null"/>。</summary>
    public ServerCheckViewModel? Certificate
    {
        get => _certificate;
        private set
        {
            if (SetProperty(ref _certificate, value))
            {
                OpenCertificateCommand.NotifyCanExecuteChanged();
            }
        }
    }

    public bool IsCertificateOpen
    {
        get => _isCertificateOpen;
        set => SetProperty(ref _isCertificateOpen, value);
    }

    public IRelayCommand OpenCertificateCommand { get; }

    /// <summary>放行憑證的結果；沒有時為 <see langword="null"/>。</summary>
    public string? CertificateMessage
    {
        get => _certificateMessage;
        private set => SetProperty(ref _certificateMessage, value);
    }

    /// <summary>帳號狀態的說明與建議的處理方式；沒有狀態時為 <see langword="null"/>。</summary>
    public string? HelpText { get; private set; }

    public bool IsHelpOpen
    {
        get => _isHelpOpen;
        set => SetProperty(ref _isHelpOpen, value);
    }

    public IRelayCommand OpenHelpCommand { get; }

    // ---- 通訊錄與行事曆 ----

    /// <summary>「通訊錄」區段；本機封存或沒有通訊錄同步時為 <see langword="null"/>。</summary>
    public ContactSyncSectionViewModel? ContactSync { get; }

    /// <summary>「行事曆」區段；本機封存或沒有行事曆同步時為 <see langword="null"/>。</summary>
    public CalendarSyncSectionViewModel? CalendarSync { get; }

    // ---- 移除 ----

    /// <summary>確認之後移除帳號與它在這台電腦上的所有資料。本機封存只有名稱與資料夾，在資料夾窗格的右鍵選單移除。</summary>
    public IAsyncRelayCommand RemoveCommand { get; }

    /// <summary>展開深連結指定的部分。</summary>
    public void Focus(AccountSettingsFocus focus)
    {
        switch (focus)
        {
            case AccountSettingsFocus.SignIn when IsServerAccount:
                IsSignInOpen = true;
                break;
            case AccountSettingsFocus.Certificate when IsServerAccount:
                IsCertificateOpen = true;
                break;
            case AccountSettingsFocus.Help when IsServerAccount:
                IsHelpOpen = true;
                break;
        }
    }

    public void Dispose()
    {
        SignIn.Dispose();
        ContactSync?.Dispose();
        CalendarSync?.Dispose();
    }

    /// <summary>帳號的資料改變了（這裡或其他入口）：更新顯示的值；編輯中的名稱只在沒有修改時跟著改變。</summary>
    internal void Update(AccountProfile profile, IReadOnlyList<MailFolder> folders)
    {
        AccountProfile previous = _profile;
        _profile = profile;
        if (_nameText == previous.DisplayName)
        {
            _nameText = profile.DisplayName;
        }

        _enabled = profile.Enabled;
        _sendingPaused = profile.SendingPaused;
        SetFolders(folders);
        OnPropertyChanged(nameof(NameText));
        OnPropertyChanged(nameof(Title));
        OnPropertyChanged(nameof(SelectedColor));
        OnPropertyChanged(nameof(Enabled));
        OnPropertyChanged(nameof(SendingPaused));
    }

    /// <summary>擁有者服務的設定改變了（通知、中文顯示、智慧整理）。</summary>
    internal void RefreshSwitches()
    {
        OnPropertyChanged(nameof(NotificationsEnabled));
        OnPropertyChanged(nameof(ChineseDisplayChoices));
        OnPropertyChanged(nameof(SelectedChineseDisplay));
        OnPropertyChanged(nameof(SmartTriageEnabled));
    }

    /// <summary>帳號狀態改變了：狀態的說明、憑證與說明文字。</summary>
    internal void RefreshStatus()
    {
        StatusText = AccountRowViewModel.StatusOf(_profile, _status);
        HelpText = _status?.Status is { } status
            ? string.Join(Environment.NewLine, new[] { _status.Message, status.Reason is { } reason ? AccountWizardText.ErrorAdvice(reason) : null }.Where(text => !string.IsNullOrEmpty(text)))
            : null;
        ServerCertificateInfo? certificate = _status?.Status?.Certificate;
        if (certificate is null)
        {
            Certificate = null;
        }
        else if (Certificate?.Certificate?.Sha256 != certificate.Sha256)
        {
            // 同步執行者的連線只到收信伺服器，所以帳號狀態中的憑證一律是收信伺服器的
            var check = new ServerCheckViewModel(MailService.Incoming, AccountWizardText.Get("IncomingServer"), _services.Time.LocalTimeZone, TrustAsync, () => true);
            check.Apply(new ServerSignInCheck(MailService.Incoming, new MailError(MailErrorReason.CertificateUntrusted) { Certificate = certificate }));
            Certificate = check;
        }

        OnPropertyChanged(nameof(StatusText));
        OnPropertyChanged(nameof(HelpText));
        OnPropertyChanged(nameof(IsRestoreHeld));
    }

    private static string ModeName(ChineseConversionMode mode) => AccountsSettingsStrings.Get("Chinese." + mode);

    private static IEnumerable<(MailFolder Folder, string Path)> Flatten(IEnumerable<MailFolder> folders, string? parent) =>
        folders.SelectMany(folder =>
        {
            string path = parent is null ? folder.Name : parent + " / " + folder.Name;
            return Flatten(folder.Children, path).Prepend((folder, path));
        });

    private void SetFolders(IReadOnlyList<MailFolder> folders)
    {
        (MailFolder Folder, string Path)[] all = [.. Flatten(folders, null)];
        ArchiveFolders = IsLocalArchive ? [.. all.Select(entry => entry.Path)] : [];
        RoleFolders = IsLocalArchive
            ? []
            : [
                .. AssignableRoles.SelectMany(role => all.Where(entry => entry.Folder.Role == role && !entry.Folder.IsLabel))
                    .Select(entry => new FolderRoleRow(
                        entry.Folder.Id,
                        FolderText.RoleName(entry.Folder.Role),
                        entry.Path,
                        new RelayCommand(() => AssignRole(entry.Folder.Id)))),
            ];
        Folders = IsLocalArchive
            ? []
            : [.. all.Where(entry => !entry.Folder.IsLabel && entry.Folder.Role != FolderRole.Inbox).Select(entry => new FolderChoice(entry.Folder.Id, entry.Path))];
        if (_selectedFolder is { } selected)
        {
            _selectedFolder = Folders.FirstOrDefault(folder => folder.Folder == selected.Folder);
            AssignRoleCommand.NotifyCanExecuteChanged();
        }

        OnPropertyChanged(nameof(RoleFolders));
        OnPropertyChanged(nameof(Folders));
        OnPropertyChanged(nameof(ArchiveFolders));
        OnPropertyChanged(nameof(SelectedFolder));
    }

    private void AssignRole(FolderId? folder)
    {
        if (folder is { } id)
        {
            _services.Navigation.AssignFolderRole(Id, id);
        }
    }

    private void Run(Task work) => CurrentWork = work;

    private async Task Observe(Task work)
    {
        try
        {
            await work;
        }
        catch (OperationCanceledException)
        {
            // 設定中心關閉中
        }
#pragma warning disable CA1031 // 動作的非預期失敗不得讓應用程式結束；記錄並就地說明
        catch (Exception exception)
#pragma warning restore CA1031
        {
            Fail(exception);
        }
    }

    private void Fail(Exception exception)
    {
        _services.ReportFailure?.Invoke(exception);
        Message = AccountsSettingsStrings.Get("Save.Failed");
    }

    private async Task SaveNameAsync()
    {
        string name = _nameText.Trim();
        if (name == _profile.DisplayName)
        {
            return;
        }

        Message = null;
        if (IsLocalArchive && name.Length == 0)
        {
            NameText = _profile.DisplayName;
            Message = AccountsSettingsStrings.Get("Name.Required");
            return;
        }

        string previous = _profile.DisplayName;
        _profile = _profile with { DisplayName = name };
        _nameText = name;
        OnPropertyChanged(nameof(NameText));
        OnPropertyChanged(nameof(Title));
        try
        {
            bool saved = true;
            if (IsLocalArchive)
            {
                if (_services.LocalArchive is not { } archive)
                {
                    throw new InvalidOperationException("Renaming the local archive needs the local archive service.");
                }

                await archive.RenameAsync(Id, name, _context.Lifetime);
            }
            else
            {
                saved = await _services.Accounts.RenameAsync(Id, name, _context.Lifetime);
            }

            Message = saved ? AccountsSettingsStrings.Get("Name.Saved") : AccountsSettingsStrings.Get("Account.NotFound");
        }
        catch (OperationCanceledException)
        {
            // 設定中心關閉中
        }
#pragma warning disable CA1031 // 寫入失敗不得讓應用程式結束；名稱回到原本的值，記錄並就地說明
        catch (Exception exception)
#pragma warning restore CA1031
        {
            _profile = _profile with { DisplayName = previous };
            NameText = previous;
            OnPropertyChanged(nameof(Title));
            Fail(exception);
        }
    }

    private async Task SetColorAsync(int color, int previous)
    {
        Message = null;
        try
        {
            if (!await _services.Accounts.SetIdentityColorAsync(Id, color, _context.Lifetime))
            {
                Message = AccountsSettingsStrings.Get("Account.NotFound");
            }
        }
        catch (OperationCanceledException)
        {
            // 設定中心關閉中
        }
#pragma warning disable CA1031 // 寫入失敗不得讓應用程式結束；回到原本的顏色，記錄並就地說明
        catch (Exception exception)
#pragma warning restore CA1031
        {
            _profile = _profile with { IdentityColor = previous };
            OnPropertyChanged(nameof(SelectedColor));
            Fail(exception);
        }
    }

    private async Task SetChineseDisplayAsync(IDisplayConversion conversion, ChineseConversionMode? mode)
    {
        Message = null;
        try
        {
            await conversion.SetAccountModeAsync(Id, mode, _context.Lifetime);
        }
        catch (OperationCanceledException)
        {
            // 設定中心關閉中
        }
#pragma warning disable CA1031 // 寫入失敗不得讓應用程式結束；設定維持原狀，記錄並就地說明
        catch (Exception exception)
#pragma warning restore CA1031
        {
            Fail(exception);
        }

        OnPropertyChanged(nameof(SelectedChineseDisplay));
    }

    private async Task SetSendingPausedAsync(Core.Sending.ISubmissionCommands sending, bool paused)
    {
        Message = null;
        try
        {
            if (!await sending.SetSendingPausedAsync(Id, paused, _context.Lifetime))
            {
                Message = AccountsSettingsStrings.Get("Account.NotFound");
            }
        }
        catch (OperationCanceledException)
        {
            // 設定中心關閉中
        }
#pragma warning disable CA1031 // 寫入失敗不得讓應用程式結束；回到原本的值，記錄並就地說明
        catch (Exception exception)
#pragma warning restore CA1031
        {
            _sendingPaused = !paused;
            OnPropertyChanged(nameof(SendingPaused));
            Fail(exception);
        }
    }

    private async Task SetEnabledAsync(bool enabled)
    {
        Message = null;
        try
        {
            if (!await _services.Accounts.SetEnabledAsync(Id, enabled, _context.Lifetime))
            {
                Message = AccountsSettingsStrings.Get("Account.NotFound");
            }
        }
        catch (OperationCanceledException)
        {
            // 設定中心關閉中
        }
#pragma warning disable CA1031 // 寫入失敗不得讓應用程式結束；回到原本的值，記錄並就地說明
        catch (Exception exception)
#pragma warning restore CA1031
        {
            _enabled = !enabled;
            OnPropertyChanged(nameof(Enabled));
            Fail(exception);
        }
    }

    /// <summary>信任帳號狀態中的憑證：以它的指紋重新檢查，伺服器出示的確實是這個憑證時才寫入並重新連線。</summary>
    private async Task TrustAsync(ServerCheckViewModel check)
    {
        if (check.Certificate is not { } certificate)
        {
            return;
        }

        CertificateMessage = null;
        try
        {
            CertificateTrustResult result = await _services.Accounts.TrustCertificateAsync(Id, check.Service, certificate.Sha256, _context.Lifetime);
            if (result.Outcome == CertificateTrustOutcome.NotAccepted && result.Check is { } recheck)
            {
                check.Apply(recheck.For(check.Service));
            }

            CertificateMessage = AccountsSettingsStrings.Get("Certificate." + result.Outcome);
        }
        catch (OperationCanceledException)
        {
            // 設定中心關閉中
        }
#pragma warning disable CA1031 // 放行的非預期失敗不得讓應用程式結束；記錄並就地說明
        catch (Exception exception)
#pragma warning restore CA1031
        {
            _services.ReportFailure?.Invoke(exception);
            CertificateMessage = AccountsSettingsStrings.Get("Save.Failed");
        }
    }

    private async Task RemoveAsync()
    {
        Message = null;
        (AccountRemovalOutcome outcome, string name) = await _services.Removal.RunAsync(Id, _context.Confirmations, _context.Lifetime);
        if (AccountRemovalFlow.ResultText(outcome, name) is { } text)
        {
            if (outcome == AccountRemovalOutcome.Removed)
            {
                _report(text);
            }
            else
            {
                Message = text;
            }
        }
    }
}
