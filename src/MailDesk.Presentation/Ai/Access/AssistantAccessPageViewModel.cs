using CommunityToolkit.Mvvm.Input;
using MailDesk.Core.Ai;
using MailDesk.Core.Ai.Access;

namespace MailDesk.Presentation.Ai.Access;

/// <summary>
/// AI 管理視窗的「助手的信箱存取」分頁：以共用的授權編輯元件編輯「詢問信箱」助手的授權，「儲存存取範圍」才保存；
/// 有未儲存的變更時，關閉視窗前詢問。助手工作區中的「存取範圍」對話框編輯的是同一份授權。
/// </summary>
public sealed class AssistantAccessPageViewModel : AiSettingsPage
{
    /// <param name="services">AI 管理視窗的服務（確認對話框、失敗的記錄）。</param>
    /// <param name="access">授權編輯需要的服務。</param>
    /// <param name="context">視窗提供的環境。</param>
    public AssistantAccessPageViewModel(AiSettingsServices services, MailboxGrantEditorServices access, AiSettingsPageContext context)
        : base(services, context)
    {
        ArgumentNullException.ThrowIfNull(access);
        Access = new MailboxGrantSection(AiClientKind.Assistant, access);
        SaveCommand = new RelayCommand(Save);
        RevertCommand = new AsyncRelayCommand(() => RunAsync(() => Access.LoadAsync(Context.Lifetime)));
    }

    public override string Id => AiSettingsPageIds.MailboxAccess;

    public override string Title => AiAccessStrings.Get("Assistant.Title");

    public string Description { get; } = AiAccessStrings.Get("Assistant.Description");

    public string SaveLabel { get; } = AiAccessStrings.Get("Grant.Save");

    public string RevertLabel { get; } = AiAccessStrings.Get("Grant.Revert");

    /// <summary>授權的編輯（控制項的資料內容是 <see cref="MailboxGrantSection.Editor"/>）。</summary>
    public MailboxGrantSection Access { get; }

    /// <summary>保存編輯中的授權；下一個問題起生效。</summary>
    public IRelayCommand SaveCommand { get; }

    /// <summary>捨棄變更：重新讀取目前的授權。</summary>
    public IAsyncRelayCommand RevertCommand { get; }

    public override Task LoadAsync() => RunAsync(() => Access.LoadAsync(Context.Lifetime));

    public override Task<bool> ConfirmLeaveAsync() => Access.ConfirmLeaveAsync(Context.Confirmations, AiAccessStrings.Get("Unsaved.Message.Assistant"));

    protected override void Refresh(AiSettings settings)
    {
        // 授權不在 AI 的設定中，設定的改變不影響這一頁
    }

    private void Save()
    {
        Message = Access.Save() ? AiAccessStrings.Get("Grant.Saved") : null;
    }
}
