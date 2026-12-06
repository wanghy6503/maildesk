using CommunityToolkit.Mvvm.ComponentModel;
using MailDesk.Core.Ai.Access;
using MailDesk.Presentation.Feedback;

namespace MailDesk.Presentation.Ai.Access;

/// <summary>
/// 分頁中的授權編輯：以 <see cref="MailboxGrantEditorViewModel"/> 讀取與保存一種用戶端的授權，記住保存時的內容以判斷未儲存的變更，
/// 捨棄變更時重新讀取（換成新的編輯器）。只能在介面執行緒上使用。
/// </summary>
public sealed class MailboxGrantSection : ObservableObject
{
    private readonly AiClientKind _client;
    private readonly MailboxGrantEditorServices _services;
    private MailboxGrantEditorViewModel _editor;
    private string? _saved;

    public MailboxGrantSection(AiClientKind client, MailboxGrantEditorServices services)
    {
        ArgumentNullException.ThrowIfNull(services);
        _client = client;
        _services = services;
        _editor = new MailboxGrantEditorViewModel(client, services);
    }

    /// <summary>目前的編輯器（控制項的資料內容）；讀取與捨棄變更時換成新的。</summary>
    public MailboxGrantEditorViewModel Editor
    {
        get => _editor;
        private set => SetProperty(ref _editor, value);
    }

    /// <summary>已讀取完成，而且編輯中的內容與保存的授權不同。</summary>
    public bool IsDirty => _saved is not null && _editor.IsLoaded && Key(_editor.BuildGrant()) != _saved;

    /// <summary>讀取目前的授權（捨棄編輯中的內容）。讀取失敗時由編輯器就地說明。</summary>
    public async Task LoadAsync(CancellationToken cancellationToken)
    {
        var editor = new MailboxGrantEditorViewModel(_client, _services);
        await editor.LoadAsync(cancellationToken);
        _saved = editor.IsLoaded ? Key(editor.BuildGrant()) : null;
        Editor = editor;
    }

    /// <summary>保存編輯中的授權；失敗時由編輯器說明並傳回否。</summary>
    public bool Save()
    {
        if (!_editor.Save())
        {
            return false;
        }

        _saved = Key(_editor.BuildGrant());
        return true;
    }

    /// <summary>離開之前：有未儲存的變更時詢問儲存、不要儲存或取消。</summary>
    /// <returns>可以離開（已儲存、選擇不要儲存，或沒有變更）。</returns>
    public async Task<bool> ConfirmLeaveAsync(ConfirmationService? confirmations, string message)
    {
        if (!IsDirty || confirmations is null)
        {
            return true;
        }

        ConfirmationResult result = await confirmations.ConfirmAsync(
            new ConfirmationRequest(AiAccessStrings.Get("Unsaved.Title"), message, AiAccessStrings.Get("Unsaved.Save"))
            {
                SecondaryText = AiAccessStrings.Get("Unsaved.Discard"),
            });
        return result.Choice switch
        {
            ConfirmationChoice.Primary => Save(),
            ConfirmationChoice.Secondary => true,
            _ => false,
        };
    }

    /// <summary>授權內容的比較鍵：等級、帳號與排除的資料夾，不受順序影響。</summary>
    private static string Key(MailboxGrant grant) =>
        $"{grant.Level}|" + string.Join(
            ';',
            grant.Accounts
                .OrderBy(account => account.Account.Value)
                .Select(account => $"{account.Account.Value}:{string.Join(',', account.ExcludedFolders.Select(folder => folder.Value).Order())}"));
}
