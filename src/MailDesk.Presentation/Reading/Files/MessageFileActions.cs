using MailDesk.Core.LocalArchive;
using MailDesk.Presentation.Feedback;
using MailDesk.Presentation.LocalArchive;
using MailDesk.Presentation.Localization;
using MailDesk.Presentation.RawMessage;
using MailDesk.Presentation.Reading.Links;

namespace MailDesk.Presentation.Reading.Files;

/// <summary>
/// 郵件檔視窗的動作：匯入到本機封存（第一次匯入時建立它）、另存（完整原始內容，不改變任何位元組）、檢視原始內容。
/// 結果以短暫通知說明。
/// </summary>
/// <remarks>只能在介面執行緒上呼叫。</remarks>
public sealed class MessageFileActions
{
    private readonly MessageFile _file;
    private readonly ILocalArchive? _archive;
    private readonly IAttachmentFiles _files;
    private readonly IRawMessageWindows _rawWindows;
    private readonly ToastService _toasts;
    private readonly ITextClipboard? _clipboard;
    private readonly Action<Exception> _onFailure;
    private readonly StringTable _text = MessageFileStrings.Table;

    /// <param name="file">郵件檔。</param>
    /// <param name="archive">本機封存；沒有時（以範例資料啟動）不能匯入。</param>
    /// <param name="files">另存的檔案對話框與寫入（與附件的另存相同）。</param>
    /// <param name="rawWindows">原始內容的視窗。</param>
    /// <param name="toasts">結果的短暫通知。</param>
    /// <param name="clipboard">原始內容視窗的全部複製。</param>
    /// <param name="onFailure">非預期的失敗。</param>
    public MessageFileActions(
        MessageFile file,
        ILocalArchive? archive,
        IAttachmentFiles files,
        IRawMessageWindows rawWindows,
        ToastService toasts,
        ITextClipboard? clipboard,
        Action<Exception> onFailure)
    {
        ArgumentNullException.ThrowIfNull(file);
        ArgumentNullException.ThrowIfNull(files);
        ArgumentNullException.ThrowIfNull(rawWindows);
        ArgumentNullException.ThrowIfNull(toasts);
        ArgumentNullException.ThrowIfNull(onFailure);
        _file = file;
        _archive = archive;
        _files = files;
        _rawWindows = rawWindows;
        _toasts = toasts;
        _clipboard = clipboard;
        _onFailure = onFailure;
    }

    public string ImportLabel => _text["Action.Import"];

    public string SaveAsLabel => _text["Action.SaveAs"];

    public string ViewRawLabel => _text["Action.ViewRaw"];

    /// <summary>可以匯入（有本機封存的服務）。</summary>
    public bool CanImport => _archive is not null;

    /// <summary>
    /// 匯入到本機封存的預設資料夾（本機封存還不存在時建立它）；已經匯入過時說明它在哪個資料夾。
    /// </summary>
    public async Task ImportAsync()
    {
        if (_archive is not { } archive)
        {
            return;
        }

        try
        {
            ArchiveImportResult result = await archive.ImportAsync(
                [ArchiveImportItem.FromContent(_file.Name, _file.Raw)],
                destination: null,
                LocalArchiveStrings.Names).ConfigureAwait(true);
            ArchiveImportItemResult item = result.Items[0];
            _toasts.Show(new Toast(item.Outcome switch
            {
                ArchiveImportOutcome.Imported => _text["Import.Done"],
                ArchiveImportOutcome.Duplicate => _text.Format("Import.Duplicate", item.ExistingFolder ?? string.Empty),
                _ => _text["Import.Failed"],
            }));
        }
#pragma warning disable CA1031 // 匯入失敗不得讓視窗關閉；說明之後交給呼叫端記錄
        catch (Exception exception)
#pragma warning restore CA1031
        {
            _toasts.Show(new Toast(_text["Import.Failed"]));
            _onFailure(exception);
        }
    }

    /// <summary>以存檔對話框另存完整原始內容；使用者取消時不做任何事。</summary>
    public async Task SaveAsAsync()
    {
        if (_files.ChooseSaveFile(_file.Name) is not { } path)
        {
            return;
        }

        try
        {
            ReadOnlyMemory<byte> raw = _file.Raw;
            await _files.WriteToAsync(path, (stream, token) => stream.WriteAsync(raw, token).AsTask(), CancellationToken.None).ConfigureAwait(true);
            _toasts.Show(new Toast(_text["Saved"]));
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
        {
            _toasts.Show(new Toast(_text["SaveFailed"]));
        }
    }

    /// <summary>以原始郵件視窗顯示檔案的完整原始內容。</summary>
    public void ViewRaw() =>
        _rawWindows.Show(RawMessageViewModel.ForContent(_file.Thread.Subject, _file.Raw, _clipboard));
}
