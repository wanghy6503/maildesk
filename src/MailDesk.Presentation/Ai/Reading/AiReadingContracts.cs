using System.ComponentModel;
using MailDesk.Core.Ai;
using MailDesk.Core.Ai.Custom;
using MailDesk.Core.Ai.Reading;
using MailDesk.Core.Compose.Identities;
using MailDesk.Core.Mailbox;
using MailDesk.Presentation.Reading;
using MailDesk.Presentation.Reading.Links;

namespace MailDesk.Presentation.Ai.Reading;

/// <summary>一次閱讀動作的進度，依任務的狀態加上建構輸入的期間。</summary>
public enum AiReadingStatus
{
    /// <summary>正在讀取郵件、等待缺少的內文並建構輸入。</summary>
    Preparing,

    Queued,
    Running,
    Completed,
    Incomplete,
    Failed,
    Cancelled,
}

/// <summary>
/// 閱讀助手的來源：閱讀區目前顯示的討論串。面板與精簡卡片只顯示與它相符的結果。
/// </summary>
public interface IAiReadingSource
{
    /// <summary>目前顯示的討論串；沒有顯示任何討論串（空狀態或多選）時為 <see langword="null"/>。</summary>
    ThreadId? Thread { get; }

    /// <summary>閱讀區中有鍵盤焦點的郵件；沒有時為 <see langword="null"/>。</summary>
    MessageId? FocusedMessage { get; }

    /// <summary>最後一封顯示的郵件；沒有時為 <see langword="null"/>。「此郵件」的範圍在沒有焦點時使用它。</summary>
    MessageId? LastMessage { get; }

    /// <summary>顯示的討論串換了、清除了，或同一個討論串重新讀取（例如有新郵件）。在介面執行緒上引發。</summary>
    event EventHandler? Changed;

    /// <summary>在閱讀區選到那封郵件（展開並捲到它）；不在目前的討論串時不做任何事。</summary>
    void Reveal(MessageId message);
}

/// <summary>
/// 閱讀助手把結果交給其他功能的使用者動作。實作在 AI 的介面之外（它使用草稿、撰寫與稍後處理），
/// 只由使用者在面板上按下按鈕時呼叫；模型的輸出不會自己觸發任何一個。
/// </summary>
public interface IAiReadingHandoff
{
    /// <summary>可以把建議回覆放進回覆草稿（有草稿與撰寫的服務）。</summary>
    bool CanReply { get; }

    /// <summary>
    /// 開啟這封郵件的回覆並放入文字，等同使用者貼上：新建立的回覆草稿把文字放在開頭（簽名與引文之前）；
    /// 已有回覆草稿時不改動它，開啟它並把文字放到剪貼簿，由使用者貼到想要的位置。失敗時以短暫通知說明。
    /// </summary>
    Task ReplyWithTextAsync(MessageId message, string text, CancellationToken cancellationToken);

    /// <summary>可以稍後處理（有稍後處理的服務與時間選擇器）。</summary>
    bool CanSnooze { get; }

    /// <summary>
    /// 為討論串開啟既有的稍後處理時間選擇器：<paramref name="due"/> 有值、而且那天早上的喚回時間還沒有過去時，預先填入自訂的日期與時間；
    /// 沒有明確日期時由使用者選。使用者在選擇器中確認之後才經由稍後處理的命令執行，取消就不做任何事。
    /// </summary>
    void OpenSnoozePicker(ThreadId thread, DateOnly? due);
}

/// <summary>閱讀助手需要的服務。</summary>
/// <param name="Assistant">閱讀助手的服務（準備、執行、解析與快取的查詢）。</param>
/// <param name="Availability">AI 的可用性（「尚未設定 AI」與「設定 AI」）。</param>
/// <param name="Settings">AI 的設定（模型清單、精簡卡片與翻譯提示的開關、不再提示的語言）。</param>
/// <param name="Threads">討論串的讀取（來源清單的寄件者與時間、翻譯提示的語言偵測）。</param>
/// <param name="Identities">寄件身分（自己寄出的郵件不提示翻譯）。</param>
/// <param name="Clipboard">剪貼簿（複製結果）。</param>
/// <param name="Time">現在的時間與本機時區。</param>
/// <param name="Ui">介面執行緒的同步內容；任務的通知轉到這裡。</param>
public sealed record AiReadingServices(
    IAiReadingAssistant Assistant,
    IAiAvailability Availability,
    IAiSettingsService Settings,
    IThreadReader Threads,
    IIdentityDirectory Identities,
    ITextClipboard Clipboard,
    TimeProvider Time,
    SynchronizationContext Ui)
{
    /// <summary>放進回覆草稿與稍後處理；沒有時那兩個按鈕不顯示。</summary>
    public IAiReadingHandoff? Handoff { get; init; }

    /// <summary>自訂動作的執行；沒有時動作清單不列出自訂動作。</summary>
    public IAiCustomActionService? CustomActions { get; init; }

    /// <summary>非預期的失敗（記錄用）；失敗的原因另外顯示在面板上。</summary>
    public Action<Exception>? ReportFailure { get; init; }
}

/// <summary>
/// <see cref="IAiReadingSource"/> 的實作：主視窗的閱讀區（<see cref="ReadingViewModel"/>）。
/// 討論串只有在閱讀區顯示單一討論串時才有值；閱讀區換了內容或重新讀取時引發 <see cref="Changed"/>。
/// </summary>
public sealed class ReadingAiSource : IAiReadingSource, IDisposable
{
    private readonly ReadingViewModel _reading;
    private readonly Action<Exception> _reportFailure;

    /// <param name="reading">主視窗的閱讀區。</param>
    /// <param name="reportFailure">選到郵件時非預期的失敗（記錄用）。</param>
    public ReadingAiSource(ReadingViewModel reading, Action<Exception>? reportFailure = null)
    {
        ArgumentNullException.ThrowIfNull(reading);
        _reading = reading;
        _reportFailure = reportFailure ?? (_ => { });
        _reading.ThreadShown += OnChanged;
        _reading.Cleared += OnChanged;
        _reading.PropertyChanged += OnPropertyChanged;
    }

    public event EventHandler? Changed;

    public ThreadId? Thread => _reading.State == ReadingState.Thread ? _reading.Thread : null;

    public MessageId? FocusedMessage => _reading.FocusedMessage;

    public MessageId? LastMessage => _reading.LastMessage;

    public void Reveal(MessageId message) => _ = RevealAsync(message);

    public void Dispose()
    {
        _reading.ThreadShown -= OnChanged;
        _reading.Cleared -= OnChanged;
        _reading.PropertyChanged -= OnPropertyChanged;
    }

    private async Task RevealAsync(MessageId message)
    {
        try
        {
            await _reading.RevealMessageAsync(message, CancellationToken.None).ConfigureAwait(true);
        }
#pragma warning disable CA1031 // 選到郵件失敗不得讓應用程式結束；記錄後由使用者再試一次
        catch (Exception exception)
#pragma warning restore CA1031
        {
            _reportFailure(exception);
        }
    }

    private void OnChanged(object? sender, EventArgs e) => Changed?.Invoke(this, EventArgs.Empty);

    private void OnPropertyChanged(object? sender, PropertyChangedEventArgs e)
    {
        if (e.PropertyName is nameof(ReadingViewModel.State) or null or "")
        {
            Changed?.Invoke(this, EventArgs.Empty);
        }
    }
}
