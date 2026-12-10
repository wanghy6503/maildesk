using CommunityToolkit.Mvvm.ComponentModel;
using MailDesk.Core.Content;
using MailDesk.Core.Reading;
using MailDesk.Presentation.Localization;

namespace MailDesk.Presentation.Preview;

/// <summary>預覽視窗目前顯示的內容。</summary>
public enum AttachmentPreviewState
{
    /// <summary>正在下載或讀取。</summary>
    Loading,

    /// <summary>顯示圖片（<see cref="AttachmentPreviewViewModel.Image"/>）。</summary>
    Image,

    /// <summary>顯示 PDF（<see cref="AttachmentPreviewViewModel.Pdf"/>）。</summary>
    Pdf,

    /// <summary>顯示文字（<see cref="AttachmentPreviewViewModel.Text"/>）。</summary>
    Text,

    /// <summary>不預覽：說明原因（<see cref="AttachmentPreviewViewModel.Notice"/>），可以以預設程式開啟。</summary>
    Unavailable,
}

/// <summary>
/// 附件預覽視窗：同一封郵件的附件之間可以切換，內容先下載到暫存資料夾再依類型顯示。
/// 圖片以應用程式內的解碼器顯示（解碼後超過 6,400 萬像素時不預覽）；PDF 確認內容是 PDF 之後交給 PDF 檢視器；
/// 文字依宣告的字元集解碼（沒有時依內文的偵測規則），超過 2 MB 只顯示前面的部分；HTML 顯示原始碼；
/// 其他類型（包含 Office 文件）不預覽，提供以預設程式開啟（沿用閱讀區的確認與危險副檔名的阻擋）。
/// </summary>
/// <remarks>
/// <para>暫存資料夾在切換到其他附件與 <see cref="Close"/> 時刪除。</para>
/// <para>所有成員都必須在介面執行緒上呼叫。</para>
/// </remarks>
public sealed class AttachmentPreviewViewModel : ObservableObject
{
    /// <summary>圖片解碼後的像素上限。</summary>
    public const long MaxPixels = 64_000_000;

    /// <summary>文字預覽最多讀取的位元組數。</summary>
    public const int MaxTextBytes = 2 * 1024 * 1024;

    private readonly AttachmentPreviewRequest _request;
    private readonly IPreviewFiles _files;
    private readonly IPreviewImageDecoder _images;
    private readonly IAttachmentTextReader _textReader;
    private readonly StringTable _strings = PreviewStrings.Table;
    private CancellationTokenSource? _load;
    private string? _folder;
    private int _index;
    private bool _closed;

    private AttachmentPreviewState _state = AttachmentPreviewState.Loading;
    private double? _progress;
    private object? _image;
    private byte[]? _pdf;
    private string? _text;
    private string? _notice;

    /// <param name="request">要預覽的附件與取得內容的方式。</param>
    /// <param name="files">暫存資料夾。</param>
    /// <param name="images">圖片解碼器。</param>
    /// <param name="text">文字的字元集與解碼。</param>
    /// <exception cref="ArgumentException">沒有附件，或一開始的索引超出範圍。</exception>
    public AttachmentPreviewViewModel(AttachmentPreviewRequest request, IPreviewFiles files, IPreviewImageDecoder images, IAttachmentTextReader text)
    {
        ArgumentNullException.ThrowIfNull(request);
        ArgumentNullException.ThrowIfNull(files);
        ArgumentNullException.ThrowIfNull(images);
        ArgumentNullException.ThrowIfNull(text);
        if (request.Items.Count == 0 || request.Index < 0 || request.Index >= request.Items.Count)
        {
            throw new ArgumentException("A preview needs at least one attachment and a valid starting index.", nameof(request));
        }

        _request = request;
        _files = files;
        _images = images;
        _textReader = text;
        _index = request.Index;
    }

    /// <summary>目前顯示的內容。</summary>
    public AttachmentPreviewState State
    {
        get => _state;
        private set => SetProperty(ref _state, value);
    }

    /// <summary>下載的進度（0 到 100）；不知道總大小或不在下載時為 <see langword="null"/>。</summary>
    public double? Progress
    {
        get => _progress;
        private set => SetProperty(ref _progress, value);
    }

    /// <summary>解碼後的圖片（介面層的影像物件）；不是圖片時為 <see langword="null"/>。</summary>
    public object? Image
    {
        get => _image;
        private set => SetProperty(ref _image, value);
    }

    /// <summary>已確認是 PDF 的內容；不是 PDF 時為 <see langword="null"/>。</summary>
    public byte[]? Pdf
    {
        get => _pdf;
        private set => SetProperty(ref _pdf, value);
    }

    /// <summary>解碼後的文字（HTML 是原始碼）；不是文字時為 <see langword="null"/>。</summary>
    public string? Text
    {
        get => _text;
        private set => SetProperty(ref _text, value);
    }

    /// <summary>說明：不預覽的原因，或文字被截斷、HTML 以原始碼顯示；沒有時為 <see langword="null"/>。</summary>
    public string? Notice
    {
        get => _notice;
        private set => SetProperty(ref _notice, value);
    }

    /// <summary>目前的附件。</summary>
    public AttachmentPreviewItem Current => _request.Items[_index];

    /// <summary>目前附件的預覽方式。</summary>
    public AttachmentPreviewKind Kind => AttachmentPreviewKinds.Classify(Current.FileName, Current.ContentType);

    /// <summary>視窗標題：目前附件的檔名。</summary>
    public string Title => Current.FileName;

    /// <summary>位置，例如「2 / 3」；只有一個附件時是空字串。</summary>
    public string Position => _request.Items.Count > 1 ? _strings.Format("Position", _index + 1, _request.Items.Count) : string.Empty;

    public bool CanGoPrevious => _index > 0;

    public bool CanGoNext => _index < _request.Items.Count - 1;

    /// <summary>PDF 中連結的確認是否提供「這個網域不再詢問」（郵件在垃圾郵件中時不提供）。</summary>
    public bool ShowsJunkMail => _request.ShowsJunkMail;

    /// <summary>最近一次載入；供呼叫端等待或觀察失敗。</summary>
    public Task CurrentLoad { get; private set; } = Task.CompletedTask;

    /// <summary>載入目前的附件。</summary>
    public Task LoadAsync()
    {
        CurrentLoad = LoadCurrentAsync();
        return CurrentLoad;
    }

    /// <summary>切換到上一個附件；已經是第一個時不做任何事。</summary>
    public Task PreviousAsync() => CanGoPrevious ? MoveAsync(_index - 1) : Task.CompletedTask;

    /// <summary>切換到下一個附件；已經是最後一個時不做任何事。</summary>
    public Task NextAsync() => CanGoNext ? MoveAsync(_index + 1) : Task.CompletedTask;

    /// <summary>以預設程式開啟目前的附件（沿用閱讀區的「開啟」：危險副檔名先確認）。</summary>
    public Task OpenExternallyAsync() => _request.OpenExternally(Current.Section);

    /// <summary>預覽視窗關閉：取消進行中的下載並刪除暫存資料夾。之後的呼叫不做任何事。</summary>
    public void Close()
    {
        _closed = true;
        CancelLoad();
        ReleaseFolder();
        Image = null;
        Pdf = null;
        Text = null;
    }

    private Task MoveAsync(int index)
    {
        if (_closed)
        {
            return Task.CompletedTask;
        }

        _index = index;
        OnPropertyChanged(nameof(Current));
        OnPropertyChanged(nameof(Kind));
        OnPropertyChanged(nameof(Title));
        OnPropertyChanged(nameof(Position));
        OnPropertyChanged(nameof(CanGoPrevious));
        OnPropertyChanged(nameof(CanGoNext));
        return LoadAsync();
    }

    /// <summary>取消進行中的載入；它自己在結束時釋放取消來源並清理暫存檔。</summary>
    private void CancelLoad()
    {
        _load?.Cancel();
        _load = null;
    }

    private void ReleaseFolder()
    {
        if (_folder is { } folder)
        {
            _folder = null;
            _files.Delete(folder);
        }
    }

    private async Task LoadCurrentAsync()
    {
        if (_closed)
        {
            return;
        }

        CancelLoad();
        ReleaseFolder();
        Image = null;
        Pdf = null;
        Text = null;
        Notice = null;
        Progress = null;
        State = AttachmentPreviewState.Loading;

        AttachmentPreviewItem item = Current;
        AttachmentPreviewKind kind = Kind;
        if (kind == AttachmentPreviewKind.External)
        {
            Unavailable("Unsupported");
            return;
        }

        using var load = new CancellationTokenSource();
        _load = load;
        string? folder = null;
        try
        {
            folder = _files.CreateFolder();
            _folder = folder;
            string path = Path.Combine(folder, "attachment");
            ContentOutcome outcome = await DownloadAsync(item, path, load.Token).ConfigureAwait(true);
            if (load.IsCancellationRequested)
            {
                return;
            }

            if (outcome != ContentOutcome.Completed)
            {
                Unavailable(outcome == ContentOutcome.NeedsConnection ? "Offline" : "DownloadFailed");
                return;
            }

            await ShowAsync(kind, item, path, load.Token).ConfigureAwait(true);
        }
        catch (OperationCanceledException) when (load.IsCancellationRequested)
        {
            // 切換到其他附件或視窗已經關閉
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
        {
            if (!load.IsCancellationRequested)
            {
                Unavailable("DownloadFailed");
            }
        }
        finally
        {
            if (ReferenceEquals(_load, load))
            {
                _load = null;
            }

            // 被取消的下載在這裡才關閉了暫存檔，再刪一次它的資料夾（取消當時檔案可能還開著而刪不掉）
            if (load.IsCancellationRequested && folder is not null)
            {
                _files.Delete(folder);
                if (_folder == folder)
                {
                    _folder = null;
                }
            }
        }
    }

    private async Task<ContentOutcome> DownloadAsync(AttachmentPreviewItem item, string path, CancellationToken cancellationToken)
    {
        var progress = new Progress<ContentDownloadProgress>(value =>
        {
            if (!cancellationToken.IsCancellationRequested)
            {
                Progress = value.EstimatedTotal is > 0 ? Math.Min(100, 100.0 * value.BytesReceived / value.EstimatedTotal.Value) : null;
            }
        });
        FileStream file = new(path, FileMode.CreateNew, FileAccess.Write, FileShare.None);
        await using (file.ConfigureAwait(true))
        {
            return await _request.Download(item.Section, file, progress, cancellationToken).ConfigureAwait(true);
        }
    }

    private async Task ShowAsync(AttachmentPreviewKind kind, AttachmentPreviewItem item, string path, CancellationToken cancellationToken)
    {
        switch (kind)
        {
            case AttachmentPreviewKind.Image:
                PreviewImage image = await Task.Run(() => _images.Decode(path, MaxPixels), cancellationToken).ConfigureAwait(true);
                cancellationToken.ThrowIfCancellationRequested();
                if (image.Failure is not null || image.Image is null)
                {
                    Unavailable(image.Failure == PreviewImageFailure.TooLarge ? "ImageTooLarge" : "ImageUnreadable");
                    return;
                }

                Image = image.Image;
                State = AttachmentPreviewState.Image;
                break;

            case AttachmentPreviewKind.Pdf:
                byte[] pdf = await File.ReadAllBytesAsync(path, cancellationToken).ConfigureAwait(true);
                if (!pdf.AsSpan().StartsWith("%PDF-"u8))
                {
                    Unavailable("NotPdf");
                    return;
                }

                Pdf = pdf;
                State = AttachmentPreviewState.Pdf;
                break;

            default:
                (byte[] bytes, bool truncated) = await ReadTextBytesAsync(path, cancellationToken).ConfigureAwait(true);
                string? charset = item.Charset
                    ?? await _textReader.GetDeclaredCharsetAsync(_request.Message, item.Section, cancellationToken).ConfigureAwait(true);
                Text = _textReader.Decode(bytes, charset, _request.Message, item.Section);
                Notice = (kind == AttachmentPreviewKind.HtmlSource, truncated) switch
                {
                    (true, true) => _strings["HtmlSource"] + " " + _strings["TextTruncated"],
                    (true, false) => _strings["HtmlSource"],
                    (false, true) => _strings["TextTruncated"],
                    _ => null,
                };
                State = AttachmentPreviewState.Text;
                break;
        }
    }

    /// <summary>
    /// 讀取最多 <see cref="MaxTextBytes"/> 個位元組；有更多內容時截斷在字元的邊界（UTF-16 取偶數長度，其他編碼去掉結尾不完整的
    /// UTF-8 序列），否則 UTF-8 的判斷會因為最後半個字元而失敗、整段被當成其他編碼解碼。
    /// </summary>
    private static async Task<(byte[] Bytes, bool Truncated)> ReadTextBytesAsync(string path, CancellationToken cancellationToken)
    {
        FileStream file = new(path, FileMode.Open, FileAccess.Read, FileShare.Read);
        await using (file.ConfigureAwait(true))
        {
            var buffer = new byte[MaxTextBytes + 1];
            int total = 0;
            int read;
            while (total < buffer.Length && (read = await file.ReadAsync(buffer.AsMemory(total), cancellationToken).ConfigureAwait(true)) > 0)
            {
                total += read;
            }

            if (total <= MaxTextBytes)
            {
                return (buffer[..total], false);
            }

            return (buffer[..TextBoundary(buffer.AsSpan(0, MaxTextBytes))], true);
        }
    }

    /// <summary>
    /// 截斷的文字在字元邊界的長度：有 UTF-16 位元組順序記號時取偶數長度，否則去掉結尾不完整的 UTF-8 序列（其他編碼最多少掉結尾的幾個位元組）。
    /// </summary>
    /// <param name="content">截斷之後的位元組。</param>
    public static int TextBoundary(ReadOnlySpan<byte> content)
    {
        if (content.StartsWith((ReadOnlySpan<byte>)[0xFF, 0xFE]) || content.StartsWith((ReadOnlySpan<byte>)[0xFE, 0xFF]))
        {
            return content.Length & ~1;
        }

        // 從結尾往前找最後一個不是延續位元組的位元組；它開始的序列不完整時，從它之前截斷
        int end = content.Length;
        int start = end - 1;
        while (start >= 0 && end - start <= 4 && (content[start] & 0xC0) == 0x80)
        {
            start--;
        }

        if (start < 0 || end - start > 4)
        {
            return end;
        }

        byte lead = content[start];
        int length = lead switch
        {
            < 0x80 => 1,
            >= 0xF0 and < 0xF8 => 4,
            >= 0xE0 => 3,
            >= 0xC0 => 2,
            _ => 1,
        };
        return end - start < length ? start : end;
    }

    private void Unavailable(string reason)
    {
        Notice = _strings["Unavailable." + reason];
        State = AttachmentPreviewState.Unavailable;
    }
}
