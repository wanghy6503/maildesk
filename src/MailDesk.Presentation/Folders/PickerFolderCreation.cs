using MailDesk.Core.Mailbox;
using MailDesk.Core.Operations;
using MailDesk.Core.Sync;
using MailDesk.Presentation.Localization;
using MailDesk.Presentation.Mailbox;
using MailDesk.Presentation.Status;

namespace MailDesk.Presentation.Folders;

/// <summary>選擇器最後一列「建立並移動」、「建立並套用」的狀態。</summary>
/// <param name="Text">列的文字，說明會做什麼（例如「建立『收據』並移動」）。</param>
/// <param name="IsEnabled">此刻可以建立。</param>
/// <param name="DisabledReason">停用的原因；可以建立時為 <see langword="null"/>。</param>
public sealed record PickerCreateRow(string Text, bool IsEnabled, string? DisabledReason);

/// <summary>建立的結果：成功時是新集合，失敗時是就地顯示在選擇器中的原因。</summary>
/// <param name="Created">新集合；失敗時為 <see langword="null"/>。</param>
/// <param name="Error">失敗的原因；成功時為 <see langword="null"/>。</param>
public sealed record PickerCreation(FolderId? Created, string? Error);

/// <summary>
/// 移動與標籤選擇器在帳號的最上層建立資料夾或標籤（需要連線）。選擇器只依這個介面決定建立列是否可用與建立，
/// 不認識資料夾與標籤管理的其他部分。
/// </summary>
/// <remarks>只能在介面執行緒上呼叫。</remarks>
public interface IPickerFolderCreation
{
    /// <summary>選擇器開啟時呼叫：讀取帳號最上層的名稱規則（分隔字元），之後檢查名稱用它。</summary>
    Task PrepareAsync(AccountId account, CancellationToken cancellationToken);

    /// <summary>
    /// 以這個名稱在最上層建立此刻停用的原因：帳號停用或沒有連線，或名稱不合規則（空白、含分隔字元）；
    /// 可以建立時為 <see langword="null"/>。同名的項目由選擇器自己判斷（有同名的項目時不顯示建立列）。
    /// </summary>
    string? UnavailableReason(AccountId account, string name);

    /// <summary>在帳號的最上層建立；伺服器回應已經存在時視同成功。</summary>
    Task<PickerCreation> CreateAsync(AccountId account, string name, CancellationToken cancellationToken);
}

/// <summary>以 <see cref="IFolderManagement"/> 與帳號的同步狀態實作選擇器的建立列。</summary>
public sealed class PickerFolderCreation : IPickerFolderCreation
{
    private readonly IFolderManagement _management;
    private readonly SyncStatusViewModel _status;
    private readonly StringTable _text = FolderManagementStrings.Table;
    private readonly Dictionary<AccountId, FolderNamingRules> _rules = [];

    public PickerFolderCreation(IFolderManagement management, SyncStatusViewModel status)
    {
        ArgumentNullException.ThrowIfNull(management);
        ArgumentNullException.ThrowIfNull(status);
        _management = management;
        _status = status;
    }

    /// <inheritdoc/>
    public async Task PrepareAsync(AccountId account, CancellationToken cancellationToken)
    {
        if (await _management.GetNamingRulesAsync(account, null, cancellationToken) is { } rules)
        {
            _rules[account] = rules;
        }
    }

    /// <inheritdoc/>
    public string? UnavailableReason(AccountId account, string name)
    {
        ArgumentNullException.ThrowIfNull(name);
        AccountStatusViewModel status = _status.For(account);
        switch (status.State)
        {
            case AccountSyncState.Disabled:
                return _text["Unavailable.AccountUnavailable"];
            case not (AccountSyncState.Syncing or AccountSyncState.Synced):
                return status.Message is { Length: > 0 } message ? message : _text["Unavailable.AccountNotConnected"];
        }

        char? separator = _rules.GetValueOrDefault(account)?.Separator;
        return FolderNames.Check(name, separator, []) is { } problem ? FolderText.NameProblem(problem, separator) : null;
    }

    /// <inheritdoc/>
    public async Task<PickerCreation> CreateAsync(AccountId account, string name, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(name);
        FolderCommandResult result;
        try
        {
            result = await _management.CreateAsync(account, null, name, cancellationToken);
        }
        catch (ArgumentException)
        {
            // 規則在開啟之後改變了（例如最上層剛出現同名的項目）
            return new PickerCreation(null, _text["Name.Duplicate"]);
        }

        return result.Failure is { } failure
            ? new PickerCreation(null, FolderText.Failure(failure, _status.For(account)))
            : new PickerCreation(result.Collection, null);
    }
}

/// <summary>移動與標籤選擇器共用的建立列判斷。</summary>
internal static class FolderCreateRows
{
    /// <summary>帳號中有沒有項目的名稱（伺服器上的名稱或顯示名稱）與輸入的相同，不分大小寫。</summary>
    public static bool NameExists(IReadOnlyList<MailFolder> collections, string name) =>
        Flatten(collections).Any(folder =>
            string.Equals(folder.Name.Trim(), name, StringComparison.OrdinalIgnoreCase)
            || string.Equals(FolderNodeViewModel.DisplayName(folder), name, StringComparison.OrdinalIgnoreCase));

    /// <summary>建立列的文字與此刻是否可用。</summary>
    /// <param name="creation">建立的入口。</param>
    /// <param name="account">作用對象所屬的帳號。</param>
    /// <param name="name">輸入的名稱（已修剪）。</param>
    /// <param name="textKey">列的文字在資源檔中的索引鍵，例如「建立『名稱』並移動」。</param>
    public static PickerCreateRow Row(IPickerFolderCreation creation, AccountId account, string name, string textKey)
    {
        string? reason = creation.UnavailableReason(account, name);
        return new PickerCreateRow(FolderManagementStrings.Table.Format(textKey, name), reason is null, reason);
    }

    private static IEnumerable<MailFolder> Flatten(IEnumerable<MailFolder> folders) =>
        folders.SelectMany(folder => Flatten(folder.Children).Prepend(folder));
}
