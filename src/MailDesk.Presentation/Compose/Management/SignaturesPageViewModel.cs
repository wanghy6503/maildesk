using MailDesk.Core.Compose;
using MailDesk.Core.Compose.Signatures;
using MailDesk.Presentation.Compose.Editor;
using MailDesk.Presentation.Feedback;
using MailDesk.Presentation.Localization;

namespace MailDesk.Presentation.Compose.Management;

/// <summary>
/// 「簽名」頁：簽名的清單、名稱與以撰寫編輯器編輯的內容（可以有內嵌圖片）。預設簽名在「寄件身分」頁為每個身分指定。
/// </summary>
public sealed class SignaturesPageViewModel : ComposeContentPageViewModel
{
    private readonly StringTable _text = ComposeManagementStrings.Table;

    /// <param name="services">服務。</param>
    /// <param name="confirmations">目前的確認對話框服務。</param>
    public SignaturesPageViewModel(ComposeManagementServices services, Func<ConfirmationService?> confirmations)
        : base(services, confirmations)
    {
    }

    public string ListLabel => _text["Signatures.List"];

    public string EditorLabel => _text["Signatures.Editor"];

    protected override string NewItemName => ComposeManagementStrings.Get("Signatures.NewName");

    protected override async Task<IReadOnlyList<(long Id, string Name)>> ListAsync() =>
        [.. (await Services.Signatures.ListAsync().ConfigureAwait(true)).Select(signature => (signature.Id.Value, signature.Name))];

    protected override async Task<ComposeContentSnapshot?> ReadAsync(long id) =>
        await Services.Signatures.GetAsync(new SignatureId(id)).ConfigureAwait(true) is { } details
            ? new ComposeContentSnapshot(details.Name, details.Document, details.Images, string.Empty)
            : null;

    protected override async Task<long?> WriteAsync(long? id, string name, ComposeEditorContent content, IReadOnlyList<ComposeImageInput> images)
    {
        var edit = new SignatureEdit(name, content.DocumentJson, content.Html, content.Text) { NewImages = images };
        if (id is not { } existing)
        {
            return (await Services.Signatures.CreateAsync(edit).ConfigureAwait(true)).Value;
        }

        return await Services.Signatures.UpdateAsync(new SignatureId(existing), edit).ConfigureAwait(true) ? existing : null;
    }

    protected override Task<bool> RemoveAsync(long id) => Services.Signatures.DeleteAsync(new SignatureId(id));

    protected override Task<byte[]?> ReadImageAsync(long image) => Services.Signatures.ReadImageAsync(image);
}
