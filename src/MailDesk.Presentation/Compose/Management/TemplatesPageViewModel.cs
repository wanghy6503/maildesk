using CommunityToolkit.Mvvm.Input;
using MailDesk.Core.Compose;
using MailDesk.Core.Compose.Signatures;
using MailDesk.Core.Compose.Templates;
using MailDesk.Presentation.Compose.Editor;
using MailDesk.Presentation.Feedback;
using MailDesk.Presentation.Localization;

namespace MailDesk.Presentation.Compose.Management;

/// <summary>
/// 「範本」頁：範本的清單、名稱、主旨與以撰寫編輯器編輯的內容（可以有內嵌圖片與 <c>{{名稱}}</c> 的範本變數），
/// 以及從目前的草稿建立範本。
/// </summary>
public sealed class TemplatesPageViewModel : ComposeContentPageViewModel
{
    private readonly StringTable _text = ComposeManagementStrings.Table;
    private string _subject = string.Empty;
    private Func<Task<ComposeTemplateCapture?>>? _draftSource;
    private bool _showing;

    /// <param name="services">服務。</param>
    /// <param name="confirmations">目前的確認對話框服務。</param>
    public TemplatesPageViewModel(ComposeManagementServices services, Func<ConfirmationService?> confirmations)
        : base(services, confirmations)
    {
        CreateFromDraftCommand = new AsyncRelayCommand(CreateFromDraftAsync, () => _draftSource is not null);
    }

    /// <summary>範本的主旨：插入新信而且主旨是空白時成為草稿的主旨。</summary>
    public string Subject
    {
        get => _subject;
        set
        {
            value ??= string.Empty;
            if (SetProperty(ref _subject, value) && !_showing)
            {
                IsDirty = true;
            }
        }
    }

    /// <summary>
    /// 目前的草稿（管理視窗由撰寫檢視開啟時）；設定後「從目前的草稿建立範本」可用。傳回 <see langword="null"/> 表示草稿已關閉。
    /// </summary>
    public Func<Task<ComposeTemplateCapture?>>? DraftSource
    {
        get => _draftSource;
        set
        {
            _draftSource = value;
            OnPropertyChanged();
            OnPropertyChanged(nameof(HasDraftSource));
            CreateFromDraftCommand.NotifyCanExecuteChanged();
        }
    }

    /// <summary>可以從目前的草稿建立範本。</summary>
    public bool HasDraftSource => _draftSource is not null;

    /// <summary>從目前的草稿建立一個新的範本（去掉簽名、引文與轉寄標頭；回覆與轉寄的主旨不保存），保存前可以修改。</summary>
    public IAsyncRelayCommand CreateFromDraftCommand { get; }

    public string ListLabel => _text["Templates.List"];

    public string EditorLabel => _text["Templates.Editor"];

    /// <summary>範本變數的說明：以 <c>{{名稱}}</c> 加入，列出目前介面語言的內建變數。</summary>
    public string VariablesHelp => _text.Format(
        "Templates.VariablesHelp",
        ComposeManagementStrings.VariableName(BuiltInVariable.RecipientName),
        ComposeManagementStrings.VariableName(BuiltInVariable.MyName),
        ComposeManagementStrings.VariableName(BuiltInVariable.Today));

    protected override string NewItemName => ComposeManagementStrings.Get("Templates.NewName");

    protected override async Task<IReadOnlyList<(long Id, string Name)>> ListAsync() =>
        [.. (await Services.Templates.ListAsync().ConfigureAwait(true)).Select(template => (template.Id.Value, template.Name))];

    protected override async Task<ComposeContentSnapshot?> ReadAsync(long id) =>
        await Services.Templates.GetAsync(new TemplateId(id)).ConfigureAwait(true) is { } details
            ? new ComposeContentSnapshot(details.Name, details.Document, details.Images, details.Subject)
            : null;

    protected override async Task<long?> WriteAsync(long? id, string name, ComposeEditorContent content, IReadOnlyList<ComposeImageInput> images)
    {
        var edit = new TemplateEdit(name, _subject, content.DocumentJson, content.Html, content.Text) { NewImages = images };
        if (id is not { } existing)
        {
            return (await Services.Templates.CreateAsync(edit).ConfigureAwait(true)).Value;
        }

        return await Services.Templates.UpdateAsync(new TemplateId(existing), edit).ConfigureAwait(true) ? existing : null;
    }

    protected override Task<bool> RemoveAsync(long id) => Services.Templates.DeleteAsync(new TemplateId(id));

    protected override Task<byte[]?> ReadImageAsync(long image) => Services.Templates.ReadImageAsync(image);

    protected override void OnShown(ComposeContentSnapshot snapshot)
    {
        _showing = true;
        try
        {
            Subject = snapshot.Subject;
        }
        finally
        {
            _showing = false;
        }
    }

    private async Task CreateFromDraftAsync()
    {
        if (_draftSource is not { } source)
        {
            return;
        }

        if (await source().ConfigureAwait(true) is not { } capture)
        {
            ErrorText = ComposeManagementStrings.Get("Templates.DraftClosed");
            return;
        }

        string name = capture.Subject.Length > 0 ? capture.Subject : NewItemName;
        await StartNewAsync(name, capture.Document, capture.Images, capture.Subject).ConfigureAwait(true);
    }
}
