using MailDesk.Presentation.Compose.Editor;

namespace MailDesk.Presentation.Tests.Compose.Editor;

/// <summary>
/// 給撰寫 ViewModel 測試用的假編輯器：記錄每一個呼叫，結果由測試設定，事件由測試以 <c>Raise…</c> 引發。
/// 與真實的實作一樣：<see cref="Start"/> 之後要等 <see cref="RaiseReady"/> 才算就緒；沒有開始草稿時要求以
/// <see cref="ComposeEditorStatus.NotStarted"/> 結束；轉換命令成功時改變 <see cref="Format"/>。
/// </summary>
internal sealed class FakeComposeEditor : IComposeEditor
{
    private bool _started;

    public event EventHandler? Ready;

    public event EventHandler<ComposeEditorPageLost>? PageLost;

    public event EventHandler<ComposeEditorChange>? Changed;

    public event EventHandler<ComposeEditorSelection>? SelectionChanged;

    public event EventHandler? CompositionChanged;

    public event EventHandler<ComposeEditorReport>? ContentReported;

    public event EventHandler<ComposePastedImage>? ImagePasted;

    public event EventHandler<ComposeDroppedFiles>? FilesDropped;

    public event EventHandler<ComposeEditorFocusDirection>? FocusLeft;

    public event EventHandler<ComposeEditorConfirmation>? ConfirmationRequested;

    public ComposeEditorFormat Format { get; private set; }

    public bool IsReady { get; private set; }

    public long Revision { get; set; }

    public bool IsComposing { get; private set; }

    public List<ComposeEditorFormat> Starts { get; } = [];

    public int SelectionRequests { get; private set; }

    /// <summary>讀出選取的結果；預設是空白文件的整份內文。</summary>
    public ComposeEditorTextRangeResult SelectionResult { get; set; } = new(ComposeEditorStatus.Applied, new ComposeEditorTextRange(0, "r1", 0, 2, string.Empty, true));

    public int EndedDrafts { get; private set; }

    public List<string> Documents { get; } = [];

    public List<string> ImportedHtml { get; } = [];

    public List<ComposeEditorCommand> Commands { get; } = [];

    public int ContentRequests { get; private set; }

    public List<(string SourceMessageId, string Html)> QuoteDisplays { get; } = [];

    public List<IReadOnlyDictionary<string, ComposeEditorImage>> ImageSources { get; } = [];

    public List<bool> Locks { get; } = [];

    public List<ComposeEditorFocusPosition> Focuses { get; } = [];

    /// <summary>要求的結果；預設一律執行。</summary>
    public Func<ComposeEditorCommand, ComposeEditorStatus> CommandResult { get; set; } = _ => ComposeEditorStatus.Applied;

    public ComposeEditorStatus DocumentResult { get; set; } = ComposeEditorStatus.Applied;

    /// <summary>讀取內容的結果；預設是空白的 HTML 文件。</summary>
    public ComposeEditorContentResult ContentResult { get; set; } = new(
        ComposeEditorStatus.Applied,
        new ComposeEditorContent(0, """{"type":"doc","content":[{"type":"paragraph"}]}""", "<div dir=\"auto\"><div><br></div></div>", string.Empty, string.Empty, 0));

    public void Start(ComposeEditorFormat format)
    {
        Starts.Add(format);
        Format = format;
        IsReady = false;
        Revision = 0;
        _started = true;
    }

    public void EndDraft()
    {
        EndedDrafts++;
        IsReady = false;
        _started = false;
    }

    public Task<ComposeEditorStatus> SetDocumentAsync(string documentJson, CancellationToken cancellationToken = default)
    {
        cancellationToken.ThrowIfCancellationRequested();
        if (!_started)
        {
            return Task.FromResult(ComposeEditorStatus.NotStarted);
        }

        Documents.Add(documentJson);
        return Task.FromResult(DocumentResult);
    }

    public Task<ComposeEditorStatus> ImportHtmlAsync(string html, CancellationToken cancellationToken = default)
    {
        cancellationToken.ThrowIfCancellationRequested();
        if (!_started)
        {
            return Task.FromResult(ComposeEditorStatus.NotStarted);
        }

        ImportedHtml.Add(html);
        return Task.FromResult(DocumentResult);
    }

    public Task<ComposeEditorStatus> RunCommandAsync(ComposeEditorCommand command, CancellationToken cancellationToken = default)
    {
        cancellationToken.ThrowIfCancellationRequested();
        if (!_started)
        {
            return Task.FromResult(ComposeEditorStatus.NotStarted);
        }

        Commands.Add(command);
        ComposeEditorStatus status = CommandResult(command);
        if (status == ComposeEditorStatus.Applied && command == ComposeEditorCommand.ConvertToPlain)
        {
            Format = ComposeEditorFormat.Plain;
        }
        else if (status == ComposeEditorStatus.Applied && command == ComposeEditorCommand.ConvertToHtml)
        {
            Format = ComposeEditorFormat.Html;
        }

        return Task.FromResult(status);
    }

    public Task<ComposeEditorContentResult> RequestContentAsync(CancellationToken cancellationToken = default)
    {
        cancellationToken.ThrowIfCancellationRequested();
        if (!_started)
        {
            return Task.FromResult(new ComposeEditorContentResult(ComposeEditorStatus.NotStarted, null));
        }

        ContentRequests++;
        return Task.FromResult(ContentResult);
    }

    public Task<ComposeEditorTextRangeResult> RequestSelectionAsync(CancellationToken cancellationToken = default)
    {
        cancellationToken.ThrowIfCancellationRequested();
        if (!_started)
        {
            return Task.FromResult(new ComposeEditorTextRangeResult(ComposeEditorStatus.NotStarted, null));
        }

        SelectionRequests++;
        return Task.FromResult(SelectionResult);
    }

    /// <summary>輸入法組字開始或結束：改變 <see cref="IsComposing"/> 並引發 <see cref="CompositionChanged"/>。</summary>
    public void RaiseComposition(bool composing)
    {
        IsComposing = composing;
        CompositionChanged?.Invoke(this, EventArgs.Empty);
    }

    public void SetQuoteDisplay(string sourceMessageId, string html) => QuoteDisplays.Add((sourceMessageId, html));

    public void SetImageSources(IReadOnlyDictionary<string, ComposeEditorImage> images) => ImageSources.Add(images);

    public void SetLocked(bool locked) => Locks.Add(locked);

    public void Focus(ComposeEditorFocusPosition position) => Focuses.Add(position);

    public void RaiseReady()
    {
        IsReady = true;
        Ready?.Invoke(this, EventArgs.Empty);
    }

    public void RaisePageLost(ComposeEditorPageLossReason reason)
    {
        IsReady = false;
        PageLost?.Invoke(this, new ComposeEditorPageLost(reason));
    }

    /// <summary>文件改變：修訂加一並引發 <see cref="Changed"/>。</summary>
    public void RaiseChanged(ComposeEditorChangeOrigin origin = ComposeEditorChangeOrigin.User)
    {
        Revision++;
        Changed?.Invoke(this, new ComposeEditorChange(Revision, origin));
    }

    public void RaiseSelection(ComposeEditorSelection selection) => SelectionChanged?.Invoke(this, selection);

    public void RaiseReport(ComposeEditorReport report) => ContentReported?.Invoke(this, report);

    public void RaiseImagePasted(ComposePastedImage image) => ImagePasted?.Invoke(this, image);

    public void RaiseFilesDropped(params string[] paths) => FilesDropped?.Invoke(this, new ComposeDroppedFiles(paths));

    public void RaiseFocusLeft(ComposeEditorFocusDirection direction) => FocusLeft?.Invoke(this, direction);

    public void RaiseConfirmation(ComposeEditorConfirmation action) => ConfirmationRequested?.Invoke(this, action);
}
