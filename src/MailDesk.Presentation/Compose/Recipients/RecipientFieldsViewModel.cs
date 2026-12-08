using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using MailDesk.Core.Compose;
using MailDesk.Core.Compose.Recipients;
using MailDesk.Core.Contacts;
using MailDesk.Core.Mailbox;
using MailDesk.Presentation.Localization;

namespace MailDesk.Presentation.Compose.Recipients;

/// <summary>
/// 撰寫檢視的收件者、副本與密件副本三個欄位：位址在三個欄位之間唯一、標記的拖曳移動、副本與密件副本的顯示與收起，
/// 以及三個欄位共用的自動完成來源。撰寫檢視以 <see cref="Addresses"/> 與 <see cref="SetAddresses"/> 讀寫草稿，
/// 以 <see cref="Changed"/> 得知使用者的修改。
/// </summary>
/// <remarks>
/// <para>
/// 副本與密件副本有值時一定顯示；沒有值時以 <see cref="ShowCcCommand"/>、<see cref="ShowBccCommand"/> 展開。
/// 展開後的欄位在清空之後按 Backspace 才收起（焦點回到上一個顯示的欄位），清空本身不收起，避免正在輸入的欄位消失。
/// </para>
/// <para>
/// 撰寫檢視以 Esc 關閉彈出層時，先以 <see cref="HasOpenSuggestions"/> 判斷、以 <see cref="CloseSuggestions"/> 關閉自動完成清單；
/// 以鍵盤寄送（不經過失去焦點）之前呼叫 <see cref="CommitInput"/>，把輸入中的文字轉為標記。
/// </para>
/// </remarks>
public sealed class RecipientFieldsViewModel : ObservableObject
{
    private readonly StringTable _text = RecipientStrings.Table;
    private readonly Action<Exception> _onSuggestionFailure;
    private IReadOnlyList<AccountId> _suggestionAccounts = [];
    private bool _ccExpanded;
    private bool _bccExpanded;

    /// <param name="suggestions">自動完成的來源。</param>
    /// <param name="onSuggestionFailure">自動完成的查詢失敗時呼叫（清單只是不顯示，輸入不受影響）；預設忽略。</param>
    public RecipientFieldsViewModel(IRecipientSuggestions suggestions, Action<Exception>? onSuggestionFailure = null)
    {
        ArgumentNullException.ThrowIfNull(suggestions);
        Action<Exception> onFailure = onSuggestionFailure ?? (_ => { });
        _onSuggestionFailure = onFailure;
        To = CreateField(RecipientFieldKind.To, suggestions, onFailure);
        Cc = CreateField(RecipientFieldKind.Cc, suggestions, onFailure);
        Bcc = CreateField(RecipientFieldKind.Bcc, suggestions, onFailure);
        ShowCcCommand = new RelayCommand(ShowCc);
        ShowBccCommand = new RelayCommand(ShowBcc);
    }

    /// <summary>任何一個欄位的內容改變；<see cref="RecipientsChangedEventArgs.Source"/> 是使用者時草稿成為已修改。</summary>
    public event EventHandler<RecipientsChangedEventArgs>? Changed;

    /// <summary>群組展開為成員之後引發，帶著群組的名稱、加入的人數與一次復原整組的動作（例如以短暫通知提供「復原」）。</summary>
    public event EventHandler<RecipientGroupAddedEventArgs>? GroupAdded;

    /// <summary>要求把鍵盤焦點移到某個欄位的文字輸入：展開副本或密件副本、收起欄位之後。只因使用者的動作發出。</summary>
    public event EventHandler<RecipientFieldKind>? FocusRequested;

    public RecipientFieldViewModel To { get; }

    public RecipientFieldViewModel Cc { get; }

    public RecipientFieldViewModel Bcc { get; }

    /// <summary>展開副本欄位並把焦點移到它。</summary>
    public IRelayCommand ShowCcCommand { get; }

    /// <summary>展開密件副本欄位並把焦點移到它。</summary>
    public IRelayCommand ShowBccCommand { get; }

    /// <summary>展開副本的連結文字。</summary>
    public string ShowCcText => _text["Show.Cc"];

    /// <summary>展開密件副本的連結文字。</summary>
    public string ShowBccText => _text["Show.Bcc"];

    /// <summary>展開副本的連結的輔助說明。</summary>
    public string ShowCcHelp => _text["Show.Cc.Help"];

    /// <summary>展開密件副本的連結的輔助說明。</summary>
    public string ShowBccHelp => _text["Show.Bcc.Help"];

    /// <summary>副本欄位是否顯示：有值，或使用者展開後還沒有收起。</summary>
    public bool IsCcVisible => _ccExpanded || Cc.Tokens.Count > 0 || Cc.InputText.Length > 0;

    /// <summary>密件副本欄位是否顯示：有值，或使用者展開後還沒有收起。</summary>
    public bool IsBccVisible => _bccExpanded || Bcc.Tokens.Count > 0 || Bcc.InputText.Length > 0;

    /// <summary>
    /// 自動完成查詢的帳號：草稿有寄件身分時是它的帳號；身分為空時是所有帳號（結果跨帳號合併）。由撰寫檢視在身分改變時設定。
    /// </summary>
    public IReadOnlyList<AccountId> SuggestionAccounts
    {
        get => _suggestionAccounts;
        set => SetProperty(ref _suggestionAccounts, value ?? []);
    }

    /// <summary>通訊錄的群組：自動完成列出符合的群組，選擇時展開為成員；沒有時不列出群組。由撰寫檢視設定。</summary>
    public IContactGroupDirectory? Groups { get; set; }

    /// <summary>三個欄位目前的位址。</summary>
    public DraftAddresses Addresses => new(To.Addresses, Cc.Addresses, Bcc.Addresses);

    /// <summary>任何一個欄位的自動完成清單開啟中。</summary>
    public bool HasOpenSuggestions => Fields.Any(candidate => candidate.Suggestions.IsOpen);

    private IEnumerable<RecipientFieldViewModel> Fields => [To, Cc, Bcc];

    /// <summary>取得一個欄位。</summary>
    public RecipientFieldViewModel Field(RecipientFieldKind kind) => kind switch
    {
        RecipientFieldKind.To => To,
        RecipientFieldKind.Cc => Cc,
        RecipientFieldKind.Bcc => Bcc,
        _ => throw new ArgumentOutOfRangeException(nameof(kind), kind, "Unknown recipient field."),
    };

    /// <summary>標記所在的欄位；不在任何欄位時為 <see langword="null"/>。</summary>
    public RecipientFieldViewModel? FieldOf(RecipientToken token)
    {
        ArgumentNullException.ThrowIfNull(token);
        return Fields.FirstOrDefault(candidate => candidate.Tokens.Contains(token));
    }

    /// <summary>
    /// 以程式設定三個欄位（開啟草稿、回覆與全部回覆互轉）。同一個位址依收件者、副本、密件副本的順序只保留第一次出現的；
    /// 副本與密件副本是否顯示重新依有沒有值決定。發出的變動是程式設定。
    /// </summary>
    public void SetAddresses(DraftAddresses addresses)
    {
        ArgumentNullException.ThrowIfNull(addresses);
        HashSet<string> seen = new(StringComparer.OrdinalIgnoreCase);
        To.SetAll(Unique(addresses.To, seen));
        Cc.SetAll(Unique(addresses.Cc, seen));
        Bcc.SetAll(Unique(addresses.Bcc, seen));
        _ccExpanded = Cc.Tokens.Count > 0;
        _bccExpanded = Bcc.Tokens.Count > 0;
        OnVisibilityChanged();
    }

    /// <summary>
    /// 把標記拖曳到另一個欄位：從原來的欄位移除，加到目標欄位的最後（移動，不是複製）。
    /// 目標就是原來的欄位、或標記已不在任何欄位時不做任何事。
    /// </summary>
    public void Move(RecipientToken token, RecipientFieldKind target)
    {
        ArgumentNullException.ThrowIfNull(token);
        RecipientFieldViewModel? source = FieldOf(token);
        if (source is null || source.Kind == target)
        {
            return;
        }

        source.Remove(token, RecipientChangeSource.User);
        Field(target).InsertMoved(token);
    }

    /// <summary>展開副本欄位並要求焦點移到它。</summary>
    public void ShowCc()
    {
        _ccExpanded = true;
        OnVisibilityChanged();
        FocusRequested?.Invoke(this, RecipientFieldKind.Cc);
    }

    /// <summary>展開密件副本欄位並要求焦點移到它。</summary>
    public void ShowBcc()
    {
        _bccExpanded = true;
        OnVisibilityChanged();
        FocusRequested?.Invoke(this, RecipientFieldKind.Bcc);
    }

    /// <summary>關閉所有欄位的自動完成清單。</summary>
    public void CloseSuggestions()
    {
        foreach (RecipientFieldViewModel field in Fields)
        {
            field.Suggestions.Close();
        }
    }

    /// <summary>把三個欄位輸入中的文字都轉為標記（寄送與保存之前）。</summary>
    public void CommitInput()
    {
        foreach (RecipientFieldViewModel field in Fields)
        {
            field.CommitInput();
        }
    }

    /// <summary>空的副本或密件副本欄位按 Backspace：收起它，焦點移到上一個顯示的欄位。收件者欄位不收起。</summary>
    internal bool TryCollapse(RecipientFieldKind kind)
    {
        RecipientFieldViewModel field = Field(kind);
        if (kind == RecipientFieldKind.To || field.Tokens.Count > 0 || field.InputText.Length > 0)
        {
            return false;
        }

        if (kind == RecipientFieldKind.Cc)
        {
            _ccExpanded = false;
        }
        else
        {
            _bccExpanded = false;
        }

        field.Suggestions.Close();
        OnVisibilityChanged();
        FocusRequested?.Invoke(this, kind == RecipientFieldKind.Bcc && IsCcVisible ? RecipientFieldKind.Cc : RecipientFieldKind.To);
        return true;
    }

    /// <summary>
    /// 把群組展開為成員的主要位址並加入欄位（已在其他欄位的位址移過來，與逐一加入相同）。完成後以 <see cref="GroupAdded"/>
    /// 提供復原：三個欄位回到加入之前；加入之後欄位又有其他變動時不復原，以免蓋掉之後的修改。
    /// </summary>
    internal async Task ExpandGroupAsync(RecipientFieldViewModel field, ContactGroupSuggestion group)
    {
        if (Groups is not { } directory)
        {
            return;
        }

        IReadOnlyList<ContactGroupRecipient> members;
        try
        {
            members = await directory.ExpandGroupAsync(group.Id, CancellationToken.None);
        }
#pragma warning disable CA1031 // 展開失敗只是沒有加入，不能讓輸入中斷；失敗交給呼叫端記錄
        catch (Exception exception)
#pragma warning restore CA1031
        {
            _onSuggestionFailure(exception);
            return;
        }

        DraftAddresses before = Addresses;
        field.Add(members.Select(member => new EmailAddress(member.DisplayName, member.Address)), RecipientChangeSource.User);
        DraftAddresses after = Addresses;
        GroupAdded?.Invoke(this, new RecipientGroupAddedEventArgs(group.Name, members.Count, () =>
        {
            if (!Same(Addresses, after))
            {
                return false;
            }

            To.SetAll(before.To, RecipientChangeSource.User);
            Cc.SetAll(before.Cc, RecipientChangeSource.User);
            Bcc.SetAll(before.Bcc, RecipientChangeSource.User);
            return true;
        }));
    }

    internal void RemoveFromOtherFields(RecipientFieldViewModel adding, string address, RecipientChangeSource source)
    {
        foreach (RecipientFieldViewModel field in Fields)
        {
            if (!ReferenceEquals(field, adding))
            {
                field.RemoveForUniqueness(address, source);
            }
        }
    }

    private static bool Same(DraftAddresses left, DraftAddresses right) =>
        left.To.SequenceEqual(right.To) && left.Cc.SequenceEqual(right.Cc) && left.Bcc.SequenceEqual(right.Bcc);

    private static IEnumerable<EmailAddress> Unique(IEnumerable<EmailAddress> addresses, HashSet<string> seen) =>
        [.. addresses.Where(address => seen.Add(address.Address.Trim()))];

    private RecipientFieldViewModel CreateField(RecipientFieldKind kind, IRecipientSuggestions suggestions, Action<Exception> onFailure)
    {
        var autocomplete = new RecipientAutocompleteViewModel(suggestions, () => SuggestionAccounts, DraftAddressSet, onFailure, () => Groups);
        var field = new RecipientFieldViewModel(this, kind, autocomplete);
        field.Changed += OnFieldChanged;
        field.PropertyChanged += (_, e) =>
        {
            if (e.PropertyName == nameof(RecipientFieldViewModel.InputText))
            {
                OnVisibilityChanged();
            }
        };
        autocomplete.PropertyChanged += (_, e) =>
        {
            if (e.PropertyName == nameof(RecipientAutocompleteViewModel.IsOpen))
            {
                OnPropertyChanged(nameof(HasOpenSuggestions));
            }
        };
        return field;
    }

    private HashSet<string> DraftAddressSet() =>
        new(Fields.SelectMany(candidate => candidate.Tokens).Select(token => token.Address), StringComparer.OrdinalIgnoreCase);

    private void OnFieldChanged(object? sender, RecipientsChangedEventArgs e)
    {
        // 有值的副本與密件副本一定顯示；值後來被清空也維持顯示，直到使用者以 Backspace 收起
        if (Cc.Tokens.Count > 0)
        {
            _ccExpanded = true;
        }

        if (Bcc.Tokens.Count > 0)
        {
            _bccExpanded = true;
        }

        OnVisibilityChanged();
        Changed?.Invoke(this, e);
    }

    private void OnVisibilityChanged()
    {
        OnPropertyChanged(nameof(IsCcVisible));
        OnPropertyChanged(nameof(IsBccVisible));
    }
}

/// <summary>群組展開為成員之後的通知。</summary>
/// <param name="GroupName">群組的名稱。</param>
/// <param name="Count">群組的成員位址數（已在草稿中的位址也算）。</param>
/// <param name="Undo">一次復原整組：三個欄位回到加入之前；之後欄位又有其他變動時不復原並傳回 <see langword="false"/>。</param>
public sealed class RecipientGroupAddedEventArgs(string GroupName, int Count, Func<bool> Undo) : EventArgs
{
    public string GroupName { get; } = GroupName;

    public int Count { get; } = Count;

    public Func<bool> Undo { get; } = Undo;
}
