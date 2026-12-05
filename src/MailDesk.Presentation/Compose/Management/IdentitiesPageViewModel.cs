using System.Collections.ObjectModel;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using MailDesk.Core.Compose;
using MailDesk.Core.Compose.Identities;
using MailDesk.Core.Compose.Signatures;
using MailDesk.Core.Mailbox;
using MailDesk.Presentation.Feedback;

namespace MailDesk.Presentation.Compose.Management;

/// <summary>寄件身分清單的一項；還沒保存的新別名沒有身分。</summary>
public sealed class IdentityItem : ObservableObject
{
    private SendingIdentity? _identity;

    /// <param name="account">所屬帳號。</param>
    /// <param name="accountText">分組顯示的帳號文字。</param>
    /// <param name="identity">身分；新別名為 <see langword="null"/>。</param>
    public IdentityItem(AccountId account, string accountText, SendingIdentity? identity)
    {
        Account = account;
        AccountText = accountText;
        _identity = identity;
    }

    public AccountId Account { get; }

    /// <summary>分組的標題：帳號的位址（停用中的帳號另外標示）。</summary>
    public string AccountText { get; }

    /// <summary>身分；還沒保存的新別名為 <see langword="null"/>。</summary>
    public SendingIdentity? Identity
    {
        get => _identity;
        internal set
        {
            if (SetProperty(ref _identity, value))
            {
                OnPropertyChanged(nameof(Text));
                OnPropertyChanged(nameof(IsNew));
                OnPropertyChanged(nameof(IsAccountIdentity));
            }
        }
    }

    /// <summary>清單顯示的文字：有顯示名稱時是「名稱 &lt;位址&gt;」，否則是位址；新別名是「新別名」。</summary>
    public string Text => _identity is null ? ComposeManagementStrings.Get("Identities.NewAlias")
        : _identity.DisplayName.Length > 0 ? $"{_identity.DisplayName} <{_identity.Address}>"
        : _identity.Address;

    public bool IsNew => _identity is null;

    /// <summary>是帳號身分（不能刪除、位址不能修改）。</summary>
    public bool IsAccountIdentity => _identity?.IsAccountIdentity == true;

    /// <summary>清單顯示的文字；清單項目的輔助介面名稱取自它。</summary>
    public override string ToString() => Text;
}

/// <summary>預設簽名選擇器的一項。</summary>
/// <param name="Signature">簽名；「沒有預設簽名」為 <see langword="null"/>。</param>
/// <param name="Text">顯示的文字。</param>
public sealed record SignatureOption(SignatureId? Signature, string Text)
{
    /// <summary>顯示的文字；清單項目的輔助介面名稱取自它，所以不能是紀錄型別預設的欄位列舉。</summary>
    public override string ToString() => Text;
}

/// <summary>
/// 「寄件身分」頁：每個帳號的身分清單（依帳號分組），選取的身分的位址、顯示名稱、回覆地址與預設簽名的編輯，新增別名與刪除。
/// 帳號身分不能刪除、位址不能修改；問題（位址不合法、重複等）就地說明。所有成員只能在介面執行緒上使用。
/// </summary>
public sealed class IdentitiesPageViewModel : ObservableObject
{
    private readonly ComposeManagementServices _services;
    private readonly Func<ConfirmationService?> _confirmations;
    private IReadOnlyList<SignatureOption> _signatures = [];
    private IdentityItem? _selected;
    private string _address = string.Empty;
    private string _displayName = string.Empty;
    private string _replyTo = string.Empty;
    private SignatureOption? _signature;
    private string? _error;
    private bool _isDirty;
    private bool _loading;

    /// <param name="services">服務。</param>
    /// <param name="confirmations">目前的確認對話框服務；沒有時刪除與放棄修改視為已確認。</param>
    public IdentitiesPageViewModel(ComposeManagementServices services, Func<ConfirmationService?> confirmations)
    {
        ArgumentNullException.ThrowIfNull(services);
        ArgumentNullException.ThrowIfNull(confirmations);
        _services = services;
        _confirmations = confirmations;
        AddAliasCommand = new AsyncRelayCommand(AddAliasAsync, () => Items.Count > 0);
        SaveCommand = new AsyncRelayCommand(SaveAsync, () => _selected is not null);
        DeleteCommand = new AsyncRelayCommand(DeleteAsync, () => _selected is { IsAccountIdentity: false });
    }

    /// <summary>所有帳號的身分，依帳號再依身分的排序；未保存的新別名在它的帳號最後。</summary>
    public ObservableCollection<IdentityItem> Items { get; } = [];

    /// <summary>預設簽名的選項：「沒有預設簽名」與所有簽名。</summary>
    public IReadOnlyList<SignatureOption> SignatureOptions
    {
        get => _signatures;
        private set => SetProperty(ref _signatures, value);
    }

    /// <summary>選取的身分。改變時有未保存的修改先確認放棄；不放棄時選取恢復原狀。</summary>
    public IdentityItem? SelectedItem
    {
        get => _selected;
        set
        {
            if (!ReferenceEquals(value, _selected))
            {
                Observe(SelectAsync(value));
            }
        }
    }

    public bool HasSelection => _selected is not null;

    /// <summary>位址；帳號身分唯讀。</summary>
    public string Address
    {
        get => _address;
        set => SetField(ref _address, value);
    }

    /// <summary>位址可以修改：別名（帳號身分的位址就是登入的信箱）。</summary>
    public bool IsAddressEditable => _selected is { IsAccountIdentity: false };

    public string DisplayName
    {
        get => _displayName;
        set => SetField(ref _displayName, value);
    }

    /// <summary>回覆地址；空白表示沒有。</summary>
    public string ReplyTo
    {
        get => _replyTo;
        set => SetField(ref _replyTo, value);
    }

    /// <summary>預設簽名：新信、回覆與轉寄插入它，切換到這個身分時替換草稿中舊身分的預設簽名。</summary>
    public SignatureOption? DefaultSignature
    {
        get => _signature;
        set
        {
            if (SetProperty(ref _signature, value) && !_loading)
            {
                IsDirty = true;
            }
        }
    }

    public bool IsDirty
    {
        get => _isDirty;
        private set => SetProperty(ref _isDirty, value);
    }

    /// <summary>最後一次保存或刪除的問題；沒有時為 <see langword="null"/>。</summary>
    public string? ErrorText
    {
        get => _error;
        private set
        {
            if (SetProperty(ref _error, value))
            {
                OnPropertyChanged(nameof(HasError));
            }
        }
    }

    public bool HasError => _error is not null;

    /// <summary>為選取的身分所屬的帳號（沒有選取時第一個帳號）新增一個別名。</summary>
    public IAsyncRelayCommand AddAliasCommand { get; }

    public IAsyncRelayCommand SaveCommand { get; }

    /// <summary>刪除選取的別名（先確認）；使用它的草稿改用帳號身分。帳號身分不能刪除。</summary>
    public IAsyncRelayCommand DeleteCommand { get; }

    /// <summary>讀取身分與簽名，選取第一個身分（或指定帳號的第一個身分）。</summary>
    public async Task LoadAsync(AccountId? account = null)
    {
        await RefreshSignaturesAsync().ConfigureAwait(true);
        await RefreshAsync().ConfigureAwait(true);
        IdentityItem? first = account is { } target ? Items.FirstOrDefault(item => item.Account == target) : null;
        if (first is not null || _selected is null)
        {
            await SelectAsync(first ?? Items.FirstOrDefault()).ConfigureAwait(true);
        }
    }

    /// <summary>選取指定帳號的第一個身分（從帳號的右鍵選單開啟管理時）。</summary>
    public async Task ShowAccountAsync(AccountId account)
    {
        if (Items.FirstOrDefault(item => item.Account == account) is { } item)
        {
            await SelectAsync(item).ConfigureAwait(true);
        }
    }

    /// <summary>重新讀取簽名的選項（簽名頁新增、改名或刪除簽名之後）。</summary>
    public async Task RefreshSignaturesAsync()
    {
        IReadOnlyList<SignatureSummary> signatures = await _services.Signatures.ListAsync().ConfigureAwait(true);
        SignatureId? current = _signature?.Signature;
        SignatureOptions = [new SignatureOption(null, ComposeManagementStrings.Get("Identities.NoSignature")), .. signatures.Select(s => new SignatureOption(s.Id, s.Name))];
        _loading = true;
        try
        {
            DefaultSignature = SignatureOptions.FirstOrDefault(option => option.Signature == current) ?? SignatureOptions[0];
        }
        finally
        {
            _loading = false;
        }
    }

    /// <summary>重新讀取身分（保留選取與未保存的新別名）。</summary>
    public async Task RefreshAsync()
    {
        IReadOnlyList<IdentityAccount> accounts = await _services.Identities.ListAsync().ConfigureAwait(true);
        IdentityId? selectedId = _selected?.Identity?.Id;
        IdentityItem? unsaved = Items.FirstOrDefault(item => item.IsNew);
        Items.Clear();
        foreach (IdentityAccount account in accounts)
        {
            string accountText = account.IsEnabled ? account.Address : ComposeManagementStrings.Format("Identities.AccountDisabled", account.Address);
            foreach (SendingIdentity identity in account.Identities)
            {
                Items.Add(new IdentityItem(account.Account, accountText, identity));
            }

            if (unsaved is not null && unsaved.Account == account.Account)
            {
                Items.Add(unsaved);
            }
        }

        AddAliasCommand.NotifyCanExecuteChanged();
        IdentityItem? reselected = selectedId is { } id ? Items.FirstOrDefault(item => item.Identity?.Id == id)
            : _selected is { IsNew: true } && Items.Contains(_selected) ? _selected
            : null;
        if (!ReferenceEquals(reselected, _selected))
        {
            _selected = reselected;
            ShowSelected();
        }
        else if (_selected is not null)
        {
            // 同一個身分的物件已換成新讀到的那一個
            OnPropertyChanged(nameof(SelectedItem));
        }
    }

    /// <summary>有未保存的修改時確認放棄（關閉視窗前呼叫）；傳回可以繼續。</summary>
    public async Task<bool> ConfirmDiscardAsync()
    {
        if (!_isDirty || _confirmations() is not { } confirmations)
        {
            return true;
        }

        ConfirmationResult result = await confirmations.ConfirmAsync(new ConfirmationRequest(
            ComposeManagementStrings.Get("Discard.Title"),
            ComposeManagementStrings.Get("Discard.Message"),
            ComposeManagementStrings.Get("Discard.Primary"))
        {
            IsDestructive = true,
        }).ConfigureAwait(true);
        if (result.Choice != ConfirmationChoice.Primary)
        {
            return false;
        }

        IsDirty = false;
        return true;
    }

    /// <summary>選取一個身分；有未保存的修改而且不放棄時傳回 <see langword="false"/>。</summary>
    public async Task<bool> SelectAsync(IdentityItem? item)
    {
        if (ReferenceEquals(item, _selected))
        {
            return true;
        }

        if (!await ConfirmDiscardAsync().ConfigureAwait(true))
        {
            OnPropertyChanged(nameof(SelectedItem));
            return false;
        }

        if (_selected is { IsNew: true } unsaved && !ReferenceEquals(unsaved, item))
        {
            Items.Remove(unsaved);
        }

        _selected = item;
        ShowSelected();
        return true;
    }

    private void SetField(ref string field, string? value, [System.Runtime.CompilerServices.CallerMemberName] string? propertyName = null)
    {
        if (SetProperty(ref field, value ?? string.Empty, propertyName) && !_loading)
        {
            IsDirty = true;
        }
    }

    private void ShowSelected()
    {
        _loading = true;
        try
        {
            SendingIdentity? identity = _selected?.Identity;
            Address = identity?.Address ?? string.Empty;
            DisplayName = identity?.DisplayName ?? string.Empty;
            ReplyTo = identity?.ReplyTo ?? string.Empty;
            DefaultSignature = SignatureOptions.FirstOrDefault(option => option.Signature == identity?.DefaultSignature) ?? (SignatureOptions.Count > 0 ? SignatureOptions[0] : null);
        }
        finally
        {
            _loading = false;
        }

        IsDirty = _selected is { IsNew: true };
        ErrorText = null;
        OnPropertyChanged(nameof(SelectedItem));
        OnPropertyChanged(nameof(HasSelection));
        OnPropertyChanged(nameof(IsAddressEditable));
        SaveCommand.NotifyCanExecuteChanged();
        DeleteCommand.NotifyCanExecuteChanged();
    }

    private async Task AddAliasAsync()
    {
        IdentityItem? anchor = _selected ?? Items.FirstOrDefault();
        if (anchor is null || !await ConfirmDiscardAsync().ConfigureAwait(true))
        {
            return;
        }

        if (_selected is { IsNew: true } unsaved)
        {
            Items.Remove(unsaved);
        }

        var item = new IdentityItem(anchor.Account, anchor.AccountText, identity: null);
        int last = Items.Select((existing, index) => (existing, index)).LastOrDefault(pair => pair.existing.Account == anchor.Account).index;
        Items.Insert(Math.Min(last + 1, Items.Count), item);
        _selected = item;
        ShowSelected();
    }

    private async Task SaveAsync()
    {
        if (_selected is not { } item)
        {
            return;
        }

        var edit = new IdentityEdit(_address, _displayName, _replyTo, _signature?.Signature);
        IdentityChangeResult result = item.Identity is { } identity
            ? await _services.Identities.UpdateAsync(identity.Id, edit).ConfigureAwait(true)
            : await _services.Identities.AddAsync(item.Account, edit).ConfigureAwait(true);
        if (!result.Succeeded)
        {
            ErrorText = ComposeManagementStrings.Get("Identities.Error." + result.Status);
            return;
        }

        IsDirty = false;
        if (item.IsNew)
        {
            Items.Remove(item);
            _selected = null;
        }

        await RefreshAsync().ConfigureAwait(true);
        if (result.Identity is { } saved && Items.FirstOrDefault(candidate => candidate.Identity?.Id == saved) is { } savedItem)
        {
            _selected = savedItem;
            ShowSelected();
        }
    }

    private async Task DeleteAsync()
    {
        if (_selected is not { IsAccountIdentity: false } item)
        {
            return;
        }

        if (item.Identity is { } identity)
        {
            if (_confirmations() is { } confirmations)
            {
                ConfirmationResult confirmed = await confirmations.ConfirmAsync(new ConfirmationRequest(
                    ComposeManagementStrings.Get("Identities.Delete.Title"),
                    ComposeManagementStrings.Format("Identities.Delete.Message", identity.Address),
                    ComposeManagementStrings.Get("Delete.Primary"))
                {
                    IsDestructive = true,
                }).ConfigureAwait(true);
                if (confirmed.Choice != ConfirmationChoice.Primary)
                {
                    return;
                }
            }

            IdentityChangeResult result = await _services.Identities.DeleteAsync(identity.Id).ConfigureAwait(true);
            if (!result.Succeeded && result.Status != IdentityChangeStatus.NotFound)
            {
                ErrorText = ComposeManagementStrings.Get("Identities.Error." + result.Status);
                return;
            }
        }

        IsDirty = false;
        Items.Remove(item);
        _selected = Items.FirstOrDefault(candidate => candidate.Account == item.Account) ?? Items.FirstOrDefault();
        await RefreshAsync().ConfigureAwait(true);
        ShowSelected();
    }

    private void Observe(Task work) => _ = ObserveAsync(work);

    private async Task ObserveAsync(Task work)
    {
        try
        {
            await work.ConfigureAwait(true);
        }
        catch (OperationCanceledException)
        {
            // 視窗已經關閉
        }
#pragma warning disable CA1031 // 背景工作的失敗不得讓應用程式結束；交給記錄後繼續
        catch (Exception exception)
        {
            _services.ReportFailure?.Invoke(exception);
        }
#pragma warning restore CA1031
    }
}
