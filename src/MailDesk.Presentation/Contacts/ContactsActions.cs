using System.Globalization;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using MailDesk.Core.Contacts;

namespace MailDesk.Presentation.Contacts;

/// <summary>聯絡人的動作；命令列、右鍵選單與命令面板都對應到這些動作。</summary>
public enum ContactsAction
{
    New,
    Edit,
    Delete,
    AddToGroup,
    RemoveFromGroup,
    NewGroup,
    RenameGroup,
    DeleteGroup,
    MergeDuplicates,
    Import,
    ExportAll,
    ExportSelected,
    SyncNow,
    CopyToThisComputer,

    /// <summary>把往來擷取的位址加入聯絡人（開啟新增的表單）。</summary>
    AddToContacts,
    Hide,
    Unhide,
    ShowAllMail,
}

/// <summary>
/// 一個動作此刻的狀態：能力不允許時不提供（<see cref="IsOffered"/> 為否，命令列與右鍵選單不顯示它），
/// 其他不能執行的原因（例如還沒有選取）讓它停用並說明。
/// </summary>
public sealed class ContactsActionViewModel : ObservableObject
{
    private bool _isOffered = true;
    private string? _reason;
    private string _label;

    internal ContactsActionViewModel(ContactsAction action, string label, Func<Task> execute)
    {
        Action = action;
        _label = label;
        AutomationId = "MailDesk.Contacts." + action;
        Command = new AsyncRelayCommand(execute, () => _reason is null);
    }

    public ContactsAction Action { get; }

    /// <summary>介面自動化的識別碼。</summary>
    public string AutomationId { get; }

    public string Label
    {
        get => _label;
        internal set => SetProperty(ref _label, value);
    }

    /// <summary>能力允許這個動作：否時不顯示入口。</summary>
    public bool IsOffered
    {
        get => _isOffered;
        private set => SetProperty(ref _isOffered, value);
    }

    /// <summary>不能執行的原因；可以執行時為 <see langword="null"/>。</summary>
    public string? Reason
    {
        get => _reason;
        private set => SetProperty(ref _reason, value);
    }

    public IAsyncRelayCommand Command { get; }

    public override string ToString() => Label;

    internal void Update(bool offered, string? reason)
    {
        IsOffered = offered;
        if (_reason != reason)
        {
            Reason = reason;
            Command.NotifyCanExecuteChanged();
        }
    }
}

/// <summary>通訊錄同步的狀態與失敗原因的說明，聯絡人檢視與帳號設定共用。</summary>
public static class ContactSyncText
{
    /// <summary>失敗原因的一句說明。</summary>
    public static string Failure(ContactSyncFailure failure) => ContactsStrings.Get("SyncFailure." + failure);

    /// <summary>
    /// 狀態的一句說明：同步中、最近一次完成的時間、暫時的錯誤、需要重新登入、無法同步與原因、帳號已停用、還原後的暫停。
    /// 沒有狀態時以 <paramref name="lastSynced"/> 說明最近一次完成的時間；都沒有時為 <see langword="null"/>。
    /// </summary>
    public static string? Status(ContactSyncStatus? status, DateTimeOffset? lastSynced, TimeZoneInfo zone)
    {
        ArgumentNullException.ThrowIfNull(zone);
        DateTimeOffset? completed = status?.LastCompletedAt ?? lastSynced;
        string? last = completed is { } at ? ContactsStrings.Format("Sync.Last", TimeZoneInfo.ConvertTime(at, zone).ToString("g", CultureInfo.CurrentCulture)) : null;
        return status?.State switch
        {
            ContactSyncState.Syncing => ContactsStrings.Get("Sync.Syncing"),
            ContactSyncState.Retrying when status.NeedsAttention => ContactsStrings.Format("Sync.Failed", Failure(status.Failure)),
            ContactSyncState.Retrying => ContactsStrings.Format("Sync.Retrying", Failure(status.Failure)),
            ContactSyncState.NeedsSignIn => ContactsStrings.Get("Sync.NeedsSignIn"),
            ContactSyncState.Failed => ContactsStrings.Format("Sync.Failed", Failure(status.Failure)),
            ContactSyncState.AccountDisabled => ContactsStrings.Get("Sync.AccountDisabled"),
            ContactSyncState.RestoreHeld => ContactsStrings.Get("Sync.RestoreHeld"),
            _ => last,
        };
    }
}
