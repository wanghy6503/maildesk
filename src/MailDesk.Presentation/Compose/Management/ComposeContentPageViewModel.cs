using System.Collections.ObjectModel;
using System.Security.Cryptography;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using MailDesk.Core.Compose.Signatures;
using MailDesk.Core.Compose.Templates;
using MailDesk.Presentation.Compose.Editor;
using MailDesk.Presentation.Feedback;

namespace MailDesk.Presentation.Compose.Management;

/// <summary>簽名或範本清單的一項；還沒保存的新項目沒有識別碼。</summary>
public sealed class ComposeContentItem : ObservableObject
{
    private long? _id;
    private string _name;

    /// <param name="id">識別碼；新項目為 <see langword="null"/>。</param>
    /// <param name="name">名稱。</param>
    public ComposeContentItem(long? id, string name)
    {
        _id = id;
        _name = name;
    }

    /// <summary>識別碼；還沒保存的新項目為 <see langword="null"/>。</summary>
    public long? Id
    {
        get => _id;
        internal set
        {
            if (SetProperty(ref _id, value))
            {
                OnPropertyChanged(nameof(IsNew));
            }
        }
    }

    /// <summary>名稱（清單顯示的文字）。</summary>
    public string Name
    {
        get => _name;
        internal set => SetProperty(ref _name, value);
    }

    /// <summary>還沒保存。</summary>
    public bool IsNew => _id is null;

    /// <summary>名稱；清單項目的輔助介面名稱取自它。</summary>
    public override string ToString() => _name;
}

/// <summary>載入一份簽名或範本時，頁面需要的內容。</summary>
/// <param name="Name">名稱。</param>
/// <param name="Document">文件模型。</param>
/// <param name="Images">已保存的圖片。</param>
/// <param name="Subject">範本的主旨；簽名為空字串。</param>
public sealed record ComposeContentSnapshot(string Name, string Document, IReadOnlyList<ComposeImage> Images, string Subject);

/// <summary>
/// 簽名與範本頁共同的部分：清單、選取、名稱、以撰寫編輯器編輯內容（同一個信任區，可以貼上圖片）、保存與刪除。
/// </summary>
/// <remarks>
/// <para>
/// <b>編輯器</b>：承載檢視以 <see cref="AttachEditor"/> 接上一個撰寫編輯器（HTML 格式）；編輯器就緒時送出目前項目的文件與圖片。
/// 貼上或插入的圖片先放在記憶體中（以亂數的 Content-ID 插入），保存時才寫入；文件不再參照的圖片在保存時刪除。
/// </para>
/// <para>
/// <b>未保存的修改</b>：名稱、主旨與編輯器回報的使用者編輯使項目成為已修改；選擇其他項目、新增或關閉前，
/// 有未保存的修改時先確認放棄。所有成員只能在介面執行緒上使用。
/// </para>
/// </remarks>
public abstract class ComposeContentPageViewModel : ObservableObject
{
    private const string EmptyDocument = """{"type":"doc","content":[{"type":"paragraph"}]}""";

    private readonly Dictionary<string, ComposeEditorImage> _images = new(StringComparer.Ordinal);
    private readonly Dictionary<string, ComposeImageInput> _pending = new(StringComparer.Ordinal);
    private ComposeContentItem? _selected;
    private IComposeEditor? _editor;
    private bool _editorHasDocument;
    private string _document = EmptyDocument;
    private string _name = string.Empty;
    private string? _error;
    private bool _isDirty;
    private bool _loading;
    private bool _busy;

    /// <param name="services">服務。</param>
    /// <param name="confirmations">目前的確認對話框服務；沒有時刪除與放棄修改視為已確認。</param>
    protected ComposeContentPageViewModel(ComposeManagementServices services, Func<ConfirmationService?> confirmations)
    {
        ArgumentNullException.ThrowIfNull(services);
        ArgumentNullException.ThrowIfNull(confirmations);
        Services = services;
        Confirmations = confirmations;
        NewCommand = new AsyncRelayCommand(NewAsync);
        SaveCommand = new AsyncRelayCommand(SaveAsync, () => _selected is not null);
        DeleteCommand = new AsyncRelayCommand(DeleteAsync, () => _selected is not null);
    }

    /// <summary>清單，依名稱。</summary>
    public ObservableCollection<ComposeContentItem> Items { get; } = [];

    /// <summary>
    /// 選取的項目。改變時有未保存的修改先確認放棄；不放棄時選取恢復原狀（屬性變更通知在確認之後引發）。
    /// </summary>
    public ComposeContentItem? SelectedItem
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

    /// <summary>有選取的項目（編輯區顯示中）。</summary>
    public bool HasSelection => _selected is not null;

    /// <summary>名稱。</summary>
    public string Name
    {
        get => _name;
        set
        {
            value ??= string.Empty;
            if (SetProperty(ref _name, value) && !_loading)
            {
                IsDirty = true;
            }
        }
    }

    /// <summary>有未保存的修改。</summary>
    public bool IsDirty
    {
        get => _isDirty;
        protected set => SetProperty(ref _isDirty, value);
    }

    /// <summary>最後一次動作的問題（沒有名稱、項目已被刪除）；沒有時為 <see langword="null"/>。</summary>
    public string? ErrorText
    {
        get => _error;
        protected set
        {
            if (SetProperty(ref _error, value))
            {
                OnPropertyChanged(nameof(HasError));
            }
        }
    }

    public bool HasError => _error is not null;

    /// <summary>格式工具列的狀態，依編輯器回報的選取更新。</summary>
    public ComposeToolbarViewModel Toolbar { get; } = new();

    /// <summary>目前接上的編輯器；沒有時為 <see langword="null"/>。</summary>
    public IComposeEditor? Editor => _editor;

    public IAsyncRelayCommand NewCommand { get; }

    public IAsyncRelayCommand SaveCommand { get; }

    public IAsyncRelayCommand DeleteCommand { get; }

    /// <summary>目前編輯中的文件（最後載入或保存的；編輯器中的修改要保存後才反映）。</summary>
    public string Document => _document;

    protected ComposeManagementServices Services { get; }

    protected Func<ConfirmationService?> Confirmations { get; }

    /// <summary>新項目的預設名稱。</summary>
    protected abstract string NewItemName { get; }

    /// <summary>讀取清單並選取第一項（沒有時不選取）。</summary>
    public async Task LoadAsync()
    {
        await RefreshListAsync().ConfigureAwait(true);
        if (_selected is null && Items.Count > 0)
        {
            await SelectAsync(Items[0]).ConfigureAwait(true);
        }
    }

    /// <summary>選取一個已保存的項目（例如管理視窗開啟時指定的項目）；不在清單中時不改變。</summary>
    public async Task SelectAsync(long id)
    {
        if (Items.FirstOrDefault(item => item.Id == id) is { } item)
        {
            await SelectAsync(item).ConfigureAwait(true);
        }
    }

    /// <summary>
    /// 選取一個項目並載入它的內容。有未保存的修改時先確認放棄；不放棄時傳回 <see langword="false"/>，選取不變。
    /// </summary>
    public async Task<bool> SelectAsync(ComposeContentItem? item)
    {
        if (ReferenceEquals(item, _selected))
        {
            return true;
        }

        if (!await ConfirmDiscardAsync().ConfigureAwait(true))
        {
            // 繫結的清單已經顯示新的選取：通知它恢復原狀
            OnPropertyChanged(nameof(SelectedItem));
            return false;
        }

        if (_selected is { IsNew: true } unsaved && !ReferenceEquals(unsaved, item))
        {
            Items.Remove(unsaved);
        }

        _selected = item;
        OnPropertyChanged(nameof(SelectedItem));
        OnPropertyChanged(nameof(HasSelection));
        SaveCommand.NotifyCanExecuteChanged();
        DeleteCommand.NotifyCanExecuteChanged();
        ComposeContentSnapshot? snapshot = item?.Id is { } id ? await ReadAsync(id).ConfigureAwait(true) : null;
        if (item is { IsNew: false } && snapshot is null)
        {
            // 在別處被刪除了
            Items.Remove(item);
            _selected = null;
            OnPropertyChanged(nameof(SelectedItem));
            OnPropertyChanged(nameof(HasSelection));
            ErrorText = ComposeManagementStrings.Get("Content.Missing");
            return true;
        }

        await ShowAsync(snapshot ?? new ComposeContentSnapshot(item?.Name ?? string.Empty, EmptyDocument, [], string.Empty)).ConfigureAwait(true);
        return true;
    }

    /// <summary>有未保存的修改時確認放棄（關閉視窗前呼叫）；傳回可以繼續。</summary>
    public async Task<bool> ConfirmDiscardAsync()
    {
        if (!_isDirty)
        {
            return true;
        }

        if (Confirmations() is not { } confirmations)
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

    /// <summary>接上承載檢視中的編輯器並以 HTML 格式開始；就緒時送出目前項目的文件與圖片。已接上其他編輯器時先卸下它。</summary>
    public void AttachEditor(IComposeEditor editor)
    {
        ArgumentNullException.ThrowIfNull(editor);
        DetachEditor();
        _editor = editor;
        _editorHasDocument = false;
        editor.Ready += OnEditorReady;
        editor.PageLost += OnEditorPageLost;
        editor.Changed += OnEditorChanged;
        editor.SelectionChanged += OnEditorSelectionChanged;
        editor.ImagePasted += OnEditorImagePasted;
        editor.Start(ComposeEditorFormat.Html);
        OnPropertyChanged(nameof(Editor));
    }

    /// <summary>卸下編輯器並結束它的工作階段；還沒保存的修改會遺失。</summary>
    public void DetachEditor()
    {
        if (_editor is not { } editor)
        {
            return;
        }

        editor.Ready -= OnEditorReady;
        editor.PageLost -= OnEditorPageLost;
        editor.Changed -= OnEditorChanged;
        editor.SelectionChanged -= OnEditorSelectionChanged;
        editor.ImagePasted -= OnEditorImagePasted;
        editor.EndDraft();
        _editor = null;
        _editorHasDocument = false;
        OnPropertyChanged(nameof(Editor));
    }

    /// <summary>執行一個 <c>format.*</c> 命令（連結除外，見 <see cref="SetLinkAsync"/>）；項目因此成為已修改。</summary>
    public Task RunFormatAsync(string commandId)
    {
        ArgumentNullException.ThrowIfNull(commandId);
        return ComposeToolbarViewModel.EditorCommandFor(commandId) is { } command ? RunUserCommandAsync(command) : Task.CompletedTask;
    }

    /// <summary>設定或移除文字色彩（<c>c1</c> ～ <c>c10</c>，<see langword="null"/> 為預設色彩）。</summary>
    public Task SetColorAsync(string? color) => RunUserCommandAsync(ComposeEditorCommand.SetColor(color));

    /// <summary>設定字級（<c>small</c>、<c>large</c>、<c>huge</c>，<see langword="null"/> 為標準字級）。</summary>
    public Task SetFontSizeAsync(string? size) => RunUserCommandAsync(ComposeEditorCommand.SetFontSize(size));

    /// <summary>把選取的文字設為連結。網址不是 <c>http:</c>、<c>https:</c> 或 <c>mailto:</c> 時不執行並傳回 <see langword="false"/>。</summary>
    public async Task<bool> SetLinkAsync(string href)
    {
        ComposeEditorCommand command;
        try
        {
            command = ComposeEditorCommand.SetLink(href?.Trim() ?? string.Empty);
        }
        catch (ArgumentException)
        {
            return false;
        }

        await RunUserCommandAsync(command).ConfigureAwait(true);
        return true;
    }

    /// <summary>移除游標所在的連結。</summary>
    public Task RemoveLinkAsync() => RunUserCommandAsync(ComposeEditorCommand.UnsetLink);

    /// <summary>
    /// 插入一張圖片（工具列的插入圖片，或編輯器回報的貼上）：以新的 Content-ID 在游標處插入，內容在保存時寫入。
    /// 不是 PNG、JPEG、GIF 或 WebP 時不插入並傳回 <see langword="false"/>。
    /// </summary>
    public async Task<bool> InsertImageAsync(string fileName, ReadOnlyMemory<byte> content)
    {
        if (ComposeEditorImage.SniffMimeType(content.Span) is not { } contentType || _selected is null)
        {
            return false;
        }

        string name = string.IsNullOrWhiteSpace(fileName) ? "image" : fileName;
        string contentId = NewContentId();
        _pending[contentId] = new ComposeImageInput(contentId, name, contentType, content.ToArray());
        _images[contentId] = ComposeEditorImage.FromBytes(content.ToArray());
        PushImages();
        await RunUserCommandAsync(ComposeEditorCommand.InsertImage(contentId, Path.GetFileNameWithoutExtension(name), null, null)).ConfigureAwait(true);
        return true;
    }

    /// <summary>重新讀取清單（保留選取與未保存的新項目）。</summary>
    public async Task RefreshListAsync()
    {
        IReadOnlyList<(long Id, string Name)> listed = await ListAsync().ConfigureAwait(true);
        long? selectedId = _selected?.Id;
        var keep = Items.Where(item => item.IsNew).ToList();
        Dictionary<long, ComposeContentItem> existing = Items.Where(item => item.Id is not null).GroupBy(item => item.Id!.Value).ToDictionary(group => group.Key, group => group.First());
        Items.Clear();
        foreach ((long id, string name) in listed)
        {
            ComposeContentItem item = existing.TryGetValue(id, out ComposeContentItem? known) ? known : new ComposeContentItem(id, name);
            item.Name = name;
            Items.Add(item);
        }

        foreach (ComposeContentItem item in keep)
        {
            Items.Add(item);
        }

        if (selectedId is { } id2 && Items.All(item => item.Id != id2))
        {
            _selected = null;
            OnPropertyChanged(nameof(SelectedItem));
            OnPropertyChanged(nameof(HasSelection));
        }
    }

    /// <summary>清單的項目：識別碼與名稱，依名稱。</summary>
    protected abstract Task<IReadOnlyList<(long Id, string Name)>> ListAsync();

    /// <summary>一個項目的內容；不存在時為 <see langword="null"/>。</summary>
    protected abstract Task<ComposeContentSnapshot?> ReadAsync(long id);

    /// <summary>保存（新增或取代）；傳回項目的識別碼，項目已不存在時為 <see langword="null"/>。</summary>
    protected abstract Task<long?> WriteAsync(long? id, string name, ComposeEditorContent content, IReadOnlyList<ComposeImageInput> images);

    /// <summary>刪除；項目已不存在時傳回 <see langword="false"/>。</summary>
    protected abstract Task<bool> RemoveAsync(long id);

    /// <summary>讀出一張已保存圖片的內容。</summary>
    protected abstract Task<byte[]?> ReadImageAsync(long image);

    /// <summary>載入一個項目之後（範本頁設定主旨）；在 <see cref="IsDirty"/> 清除之前呼叫，設定欄位不算修改。</summary>
    protected virtual void OnShown(ComposeContentSnapshot snapshot)
    {
    }

    /// <summary>
    /// 以新的內容取代目前的項目（從目前的草稿建立範本）：新的未保存項目、文件與圖片（圖片保存時寫入），項目成為已修改。
    /// 有未保存的修改時先確認放棄；不放棄時傳回 <see langword="false"/>。
    /// </summary>
    protected async Task<bool> StartNewAsync(string name, string document, IReadOnlyList<ComposeImageInput> images, string subject)
    {
        if (!await ConfirmDiscardAsync().ConfigureAwait(true))
        {
            return false;
        }

        var item = new ComposeContentItem(null, name);
        Items.Add(item);
        if (!await SelectAsync(item).ConfigureAwait(true))
        {
            return false;
        }

        foreach (ComposeImageInput image in images)
        {
            _pending[image.ContentId] = image;
            _images[image.ContentId] = ComposeEditorImage.FromBytes(image.Content);
        }

        await ShowAsync(new ComposeContentSnapshot(name, document, [], subject), keepPending: true).ConfigureAwait(true);
        IsDirty = true;
        return true;
    }

    /// <summary>引發背景工作並把非預期的失敗交給記錄。</summary>
    protected void Observe(Task work) => _ = ObserveAsync(work);

    private async Task NewAsync()
    {
        if (!await ConfirmDiscardAsync().ConfigureAwait(true))
        {
            return;
        }

        var item = new ComposeContentItem(null, NewItemName);
        Items.Add(item);
        await SelectAsync(item).ConfigureAwait(true);
    }

    private async Task SaveAsync()
    {
        if (_selected is not { } item || _busy)
        {
            return;
        }

        string name = _name.Trim();
        if (name.Length == 0)
        {
            ErrorText = ComposeManagementStrings.Get("Content.NameRequired");
            return;
        }

        if (_editor is not { IsReady: true } editor || !_editorHasDocument)
        {
            ErrorText = ComposeManagementStrings.Get("Content.EditorNotReady");
            return;
        }

        ComposeEditorContentResult result = await editor.RequestContentAsync().ConfigureAwait(true);
        if (result is not { Status: ComposeEditorStatus.Applied, Content: { } content })
        {
            ErrorText = ComposeManagementStrings.Get("Content.EditorNotReady");
            return;
        }

        _busy = true;
        try
        {
            HashSet<string> referenced = new(TemplateDocument.ImageContentIds(content.DocumentJson), StringComparer.OrdinalIgnoreCase);
            List<ComposeImageInput> images = [.. _pending.Values.Where(image => referenced.Contains(image.ContentId))];
            long? saved = await WriteAsync(item.Id, name, content, images).ConfigureAwait(true);
            if (saved is not { } id)
            {
                ErrorText = ComposeManagementStrings.Get("Content.Missing");
                Items.Remove(item);
                _selected = null;
                OnPropertyChanged(nameof(SelectedItem));
                OnPropertyChanged(nameof(HasSelection));
                IsDirty = false;
                return;
            }

            item.Id = id;
            item.Name = name;

            // 保存的變動通知可能已經讓清單以新的識別碼加入了另一個項目
            foreach (ComposeContentItem duplicate in Items.Where(other => other.Id == id && !ReferenceEquals(other, item)).ToList())
            {
                Items.Remove(duplicate);
            }

            ErrorText = null;
            IsDirty = false;
            await RefreshListAsync().ConfigureAwait(true);
            if (await ReadAsync(id).ConfigureAwait(true) is { } snapshot)
            {
                // 保存後的文件可能不同（範本的 {{名稱}} 轉為變數節點），圖片也已保存
                await ShowAsync(snapshot).ConfigureAwait(true);
            }
        }
        finally
        {
            _busy = false;
        }
    }

    private async Task DeleteAsync()
    {
        if (_selected is not { } item)
        {
            return;
        }

        if (item.Id is { } id)
        {
            if (Confirmations() is { } confirmations)
            {
                ConfirmationResult result = await confirmations.ConfirmAsync(new ConfirmationRequest(
                    ComposeManagementStrings.Get("Delete.Title"),
                    ComposeManagementStrings.Format("Delete.Message", item.Name),
                    ComposeManagementStrings.Get("Delete.Primary"))
                {
                    IsDestructive = true,
                }).ConfigureAwait(true);
                if (result.Choice != ConfirmationChoice.Primary)
                {
                    return;
                }
            }

            await RemoveAsync(id).ConfigureAwait(true);
        }

        IsDirty = false;
        Items.Remove(item);
        _selected = null;
        await SelectAsync(Items.FirstOrDefault()).ConfigureAwait(true);
        OnPropertyChanged(nameof(SelectedItem));
        OnPropertyChanged(nameof(HasSelection));
    }

    /// <summary>以一份內容取代編輯區：名稱、文件與圖片的顯示來源；之後不是已修改。</summary>
    private async Task ShowAsync(ComposeContentSnapshot snapshot, bool keepPending = false)
    {
        _loading = true;
        try
        {
            Name = snapshot.Name;
            OnShown(snapshot);
        }
        finally
        {
            _loading = false;
        }

        _document = snapshot.Document;
        if (!keepPending)
        {
            _pending.Clear();
            _images.Clear();
        }

        foreach (ComposeImage image in snapshot.Images)
        {
            if (await ReadImageAsync(image.Id).ConfigureAwait(true) is { } bytes)
            {
                _images[image.ContentId] = ComposeEditorImage.FromBytes(bytes);
            }
        }

        ErrorText = null;
        IsDirty = false;
        await PushDocumentAsync().ConfigureAwait(true);
    }

    private async Task PushDocumentAsync()
    {
        if (_editor is not { IsReady: true } editor)
        {
            return;
        }

        PushImages();
        _editorHasDocument = await editor.SetDocumentAsync(_document).ConfigureAwait(true) == ComposeEditorStatus.Applied;
    }

    private void PushImages() => _editor?.SetImageSources(new Dictionary<string, ComposeEditorImage>(_images, StringComparer.Ordinal));

    private string NewContentId()
    {
        Span<byte> bytes = stackalloc byte[16];
        (Services.Random ?? RandomNumberGenerator.Fill)(bytes);
        return Convert.ToHexStringLower(bytes) + "@compose.maildesk.invalid";
    }

    private async Task RunUserCommandAsync(ComposeEditorCommand command)
    {
        if (_editor is not { } editor || !_editorHasDocument || _selected is null)
        {
            return;
        }

        if (await editor.RunCommandAsync(command).ConfigureAwait(true) == ComposeEditorStatus.Applied)
        {
            IsDirty = true;
        }
    }

    private void OnEditorReady(object? sender, EventArgs e) => Observe(PushDocumentAsync());

    private void OnEditorPageLost(object? sender, ComposeEditorPageLost e) => _editorHasDocument = false;

    private void OnEditorChanged(object? sender, ComposeEditorChange e)
    {
        if (e.Origin == ComposeEditorChangeOrigin.User && _selected is not null)
        {
            IsDirty = true;
        }
    }

    private void OnEditorSelectionChanged(object? sender, ComposeEditorSelection e) => Toolbar.Update(e);

    private void OnEditorImagePasted(object? sender, ComposePastedImage e) => Observe(InsertImageAsync(e.Name, e.Data));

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
            Services.ReportFailure?.Invoke(exception);
        }
#pragma warning restore CA1031
    }
}
