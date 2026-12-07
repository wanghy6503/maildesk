using System.Globalization;
using System.Text;
using CommunityToolkit.Mvvm.ComponentModel;
using MailDesk.Core.Content;
using MailDesk.Core.Mailbox;
using MailDesk.Presentation.Localization;
using MailDesk.Presentation.Reading.Links;

namespace MailDesk.Presentation.RawMessage;

/// <summary>原始郵件視窗的內容狀態。</summary>
public enum RawMessageState
{
    /// <summary>正在取得完整原始內容（可能需要下載）。</summary>
    Loading,

    /// <summary>顯示的是完整原始內容。</summary>
    Complete,

    /// <summary>無法取得完整原始內容（例如離線）：顯示這台電腦上已有的標頭與說明。</summary>
    HeadersOnly,

    /// <summary>郵件已經不存在。</summary>
    NotFound,
}

/// <summary>把原始郵件視窗放到畫面上，由介面層實作。只能在介面執行緒上呼叫。</summary>
public interface IRawMessageWindows
{
    /// <summary>開啟一個新的原始郵件視窗並開始載入內容（<see cref="RawMessageViewModel.LoadAsync"/>）。</summary>
    void Show(RawMessageViewModel viewModel);
}

/// <summary>
/// 原始郵件視窗：以等寬的純文字顯示郵件的完整原始內容，永遠不轉譯（不當成 HTML、不解碼 MIME、不載入任何資源），
/// 可以在其中尋找與全部複製。完整原始內容還沒有下載時先下載；無法下載（例如離線）時顯示這台電腦上已有的標頭並說明。
/// </summary>
/// <remarks>
/// 位元組以 UTF-8 解讀；不是合法的 UTF-8 時逐位元組以 Latin-1 解讀，所以任何內容都原樣呈現、不會被替換字元取代。
/// 只能在介面執行緒上使用。
/// </remarks>
public sealed class RawMessageViewModel : ObservableObject
{
    private static readonly UTF8Encoding StrictUtf8 = new(encoderShouldEmitUTF8Identifier: false, throwOnInvalidBytes: true);

    private readonly Func<CancellationToken, Task<RawMessageContent>> _load;
    private readonly ITextClipboard? _clipboard;
    private readonly StringTable _text = StringTable.For<RawMessageStrings>();
    private RawMessageState _state = RawMessageState.Loading;
    private string _content = string.Empty;
    private string? _notice;
    private string _findText = string.Empty;
    private List<int> _matches = [];
    private int _current = -1;

    private RawMessageViewModel(string? subject, Func<CancellationToken, Task<RawMessageContent>> load, ITextClipboard? clipboard)
    {
        Title = string.IsNullOrEmpty(subject) ? _text["TitleNoSubject"] : _text.Format("Title", subject);
        _load = load;
        _clipboard = clipboard;
        _notice = _text["Loading"];
    }

    /// <summary>視窗的標題。</summary>
    public string Title { get; }

    /// <summary>內容的狀態。</summary>
    public RawMessageState State
    {
        get => _state;
        private set => SetProperty(ref _state, value);
    }

    /// <summary>顯示的文字：完整原始內容，或只有標頭。</summary>
    public string Text
    {
        get => _content;
        private set => SetProperty(ref _content, value);
    }

    /// <summary>內容上方的說明（載入中、離線時只有標頭的原因）；顯示完整原始內容時為 <see langword="null"/>。</summary>
    public string? Notice
    {
        get => _notice;
        private set => SetProperty(ref _notice, value);
    }

    public string FindLabel => _text["Find"];

    public string FindNextLabel => _text["FindNext"];

    public string FindPreviousLabel => _text["FindPrevious"];

    public string CopyLabel => _text["Copy"];

    /// <summary>尋找的文字；不分大小寫。改變時重新尋找，目前的結果回到第一個。</summary>
    public string FindText
    {
        get => _findText;
        set
        {
            if (SetProperty(ref _findText, value ?? string.Empty))
            {
                Search();
            }
        }
    }

    /// <summary>符合的數量。</summary>
    public int MatchCount => _matches.Count;

    /// <summary>目前的結果在文字中的位置與長度；沒有結果時為 <see langword="null"/>。</summary>
    public (int Start, int Length)? CurrentMatch => _current >= 0 ? (_matches[_current], _findText.Length) : null;

    /// <summary>尋找的狀態文字（第幾個、共幾個，或找不到）；沒有尋找時為 <see langword="null"/>。</summary>
    public string? MatchText => _findText.Length == 0
        ? null
        : _matches.Count == 0 ? _text["NoMatch"] : _text.Format("MatchPosition", _current + 1, _matches.Count);

    /// <summary>完整原始內容在這裡讀取（尚未下載時先下載）；無法取得時改為這台電腦上已有的標頭。</summary>
    /// <param name="thread">郵件所在的討論串；只有標頭時從它取得。</param>
    /// <param name="message">郵件。</param>
    /// <param name="subject">主旨（視窗的標題）。</param>
    /// <param name="content">內容服務：完整原始內容的取得與下載。</param>
    /// <param name="threads">討論串的讀取：無法取得完整原始內容時的標頭。</param>
    /// <param name="clipboard">全部複製；沒有時不能複製。</param>
    public static RawMessageViewModel ForMessage(
        ThreadId thread,
        MessageId message,
        string? subject,
        IMessageContentService content,
        IThreadReader threads,
        ITextClipboard? clipboard)
    {
        ArgumentNullException.ThrowIfNull(content);
        ArgumentNullException.ThrowIfNull(threads);
        return new RawMessageViewModel(subject, token => LoadMessageAsync(thread, message, content, threads, token), clipboard);
    }

    /// <summary>已經在記憶體中的完整原始內容（例如開啟的郵件檔）。</summary>
    public static RawMessageViewModel ForContent(string? subject, ReadOnlyMemory<byte> raw, ITextClipboard? clipboard) =>
        new(subject, _ => Task.FromResult(new RawMessageContent(RawMessageState.Complete, Decode(raw.Span), null)), clipboard);

    /// <summary>位元組轉成顯示的文字：合法的 UTF-8 以 UTF-8 解讀，否則逐位元組以 Latin-1 解讀。不做任何其他轉換。</summary>
    public static string Decode(ReadOnlySpan<byte> raw)
    {
        try
        {
            return StrictUtf8.GetString(raw);
        }
        catch (DecoderFallbackException)
        {
            return Encoding.Latin1.GetString(raw);
        }
    }

    /// <summary>取得內容；只呼叫一次。</summary>
    public async Task LoadAsync(CancellationToken cancellationToken)
    {
        RawMessageContent loaded = await _load(cancellationToken).ConfigureAwait(true);
        Text = loaded.Text;
        Notice = loaded.State switch
        {
            RawMessageState.Complete => null,
            RawMessageState.NotFound => _text["NotFound"],
            _ => loaded.Reason == ContentOutcome.NeedsConnection ? _text["Offline"] : _text["Unavailable"],
        };
        State = loaded.State;
        Search();
    }

    /// <summary>移到下一個結果（最後一個之後回到第一個）。</summary>
    public void FindNext() => Move(1);

    /// <summary>移到上一個結果（第一個之前回到最後一個）。</summary>
    public void FindPrevious() => Move(-1);

    /// <summary>把顯示的全部文字放進剪貼簿。</summary>
    /// <returns>結果的說明（已複製，或剪貼簿正被使用）。</returns>
    public string Copy() =>
        _clipboard is { } clipboard && clipboard.TrySetText(Text) ? _text["Copied"] : _text["CopyFailed"];

    private static async Task<RawMessageContent> LoadMessageAsync(
        ThreadId thread,
        MessageId message,
        IMessageContentService content,
        IThreadReader threads,
        CancellationToken cancellationToken)
    {
        using var buffer = new MemoryStream();
        RawExportResult result = await content.ExportRawAsync(message, buffer, progress: null, cancellationToken).ConfigureAwait(true);
        if (result.Outcome == ContentOutcome.Completed)
        {
            return new RawMessageContent(RawMessageState.Complete, Decode(buffer.GetBuffer().AsSpan(0, (int)buffer.Length)), null);
        }

        ThreadContent? known = await threads.GetThreadAsync(thread, cancellationToken).ConfigureAwait(true);
        ThreadMessage? header = known?.Messages.FirstOrDefault(candidate => candidate.Id == message);
        return header is null
            ? new RawMessageContent(RawMessageState.NotFound, string.Empty, result.Outcome)
            : new RawMessageContent(RawMessageState.HeadersOnly, Headers(known!.Subject, header), result.Outcome);
    }

    /// <summary>這台電腦上已有的標頭，以郵件標頭的格式排列（不是原文，只是已知的欄位）。</summary>
    private static string Headers(string subject, ThreadMessage message)
    {
        var lines = new List<string> { "From: " + Address(message.From) };
        Add(lines, "To", message.To);
        Add(lines, "Cc", message.Cc);
        Add(lines, "Reply-To", message.ReplyTo);
        lines.Add("Subject: " + subject);
        DateTimeOffset date = message.Date;
        lines.Add(string.Create(
            CultureInfo.InvariantCulture,
            $"Date: {date.ToString("ddd, dd MMM yyyy HH:mm:ss", CultureInfo.InvariantCulture)} {(date.Offset < TimeSpan.Zero ? '-' : '+')}{date.Offset.Duration():hhmm}"));
        if (message.MessageIdHeader is { } id)
        {
            lines.Add("Message-ID: " + id);
        }

        if (message.InReplyTo is { } inReplyTo)
        {
            lines.Add("In-Reply-To: " + inReplyTo);
        }

        return string.Join("\r\n", lines) + "\r\n";
    }

    private static void Add(List<string> lines, string name, IReadOnlyList<EmailAddress> addresses)
    {
        if (addresses.Count > 0)
        {
            lines.Add(name + ": " + string.Join(", ", addresses.Select(Address)));
        }
    }

    private static string Address(EmailAddress address) =>
        string.IsNullOrEmpty(address.DisplayName) ? address.Address : $"{address.DisplayName} <{address.Address}>";

    private void Search()
    {
        var matches = new List<int>();
        if (_findText.Length > 0)
        {
            int index = 0;
            while ((index = _content.IndexOf(_findText, index, StringComparison.OrdinalIgnoreCase)) >= 0)
            {
                matches.Add(index);
                index += _findText.Length;
            }
        }

        _matches = matches;
        _current = matches.Count > 0 ? 0 : -1;
        RaiseFind();
    }

    private void Move(int step)
    {
        if (_matches.Count == 0)
        {
            return;
        }

        _current = ((_current + step) % _matches.Count + _matches.Count) % _matches.Count;
        RaiseFind();
    }

    private void RaiseFind()
    {
        OnPropertyChanged(nameof(MatchCount));
        OnPropertyChanged(nameof(CurrentMatch));
        OnPropertyChanged(nameof(MatchText));
    }

    private sealed record RawMessageContent(RawMessageState State, string Text, ContentOutcome? Reason);
}
