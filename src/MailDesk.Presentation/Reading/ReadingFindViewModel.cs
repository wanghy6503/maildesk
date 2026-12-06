using System.Globalization;
using CommunityToolkit.Mvvm.ComponentModel;
using MailDesk.Core.Mailbox;
using MailDesk.Presentation.Feedback;
using MailDesk.Presentation.Localization;

namespace MailDesk.Presentation.Reading;

/// <summary>要送給閱讀頁的信內尋找動作。</summary>
public enum ReadingFindRequestKind
{
    /// <summary>以新的查詢尋找；<see cref="ReadingFindRequest.Values"/> 至少有一個值。</summary>
    Find,

    /// <summary>移到下一個命中（最後一個之後回到第一個）。</summary>
    Next,

    /// <summary>移到上一個命中（第一個之前回到最後一個）。</summary>
    Previous,

    /// <summary>結束尋找並移除所有標示。</summary>
    Clear,
}

/// <summary>一個要送給閱讀頁的信內尋找動作。</summary>
/// <param name="Kind">動作。</param>
/// <param name="Generation">查詢世代（<see cref="ReadingFindRequestKind.Find"/>）；頁面的結果原樣帶回，舊世代的結果被丟棄。</param>
/// <param name="Values">查詢的值（<see cref="ReadingFindRequestKind.Find"/>）：1 ～ 4 個、各 1 ～ 256 個字元、不全是空白；其他動作是空的。</param>
/// <param name="ShowCurrent">設定並捲到目前的命中（尋找列）；<see langword="false"/> 時只標示命中（搜尋結果開啟的討論串）。</param>
public sealed record ReadingFindRequest(ReadingFindRequestKind Kind, long Generation, IReadOnlyList<string> Values, bool ShowCurrent);

/// <summary>閱讀頁回報的一次尋找結果。</summary>
/// <param name="Generation">結果所屬的查詢世代。</param>
/// <param name="Total">命中數，最多 999。</param>
/// <param name="Current">目前的命中是第幾個（從 1 起算）；沒有目前的命中時為 <see langword="null"/>。</param>
/// <param name="LimitReached">命中超過 999 個，只標示了前 999 個。</param>
public sealed record ReadingFindResult(long Generation, int Total, int? Current, bool LimitReached);

/// <summary>
/// 閱讀區的信內尋找：尋找列的狀態（開啟、文字、「第 x 個，共 y 個」）與送給閱讀頁的動作。
/// 尋找在閱讀頁中進行，這裡只送出查詢與移動、接收計數與目前的位置；內文不經過這裡。
/// </summary>
/// <remarks>
/// <para>
/// 外觀層訂閱 <see cref="Requested"/>，把每個動作送給閱讀頁，並把頁面的結果交給 <see cref="ApplyResult"/>；
/// 頁面重新載入之後呼叫 <see cref="PageReloaded"/>。尋找列的文字框把輸入法的組字狀態寫進 <see cref="IsComposing"/>，
/// 並在 <see cref="FocusRequested"/> 時取得焦點、選取全部文字。
/// </para>
/// <para>
/// 開啟（<see cref="OpenAsync"/>）時摺疊的郵件全部展開；輸入時即時尋找（一個字元起，組字期間不尋找）；換討論串或閱讀頁重新載入時關閉並清除。
/// 搜尋結果開啟的討論串以 <see cref="HighlightTerms"/> 標示搜尋的文字，不開啟尋找列；開啟尋找列時改為尋找列的文字。
/// </para>
/// <para>所有成員都必須在介面執行緒上呼叫。</para>
/// </remarks>
public sealed class ReadingFindViewModel : ObservableObject, IDisposable
{
    /// <summary>一次查詢最多的值數與每個值的長度上限，與閱讀頁的協定相同。</summary>
    public const int MaxValues = 4;

    /// <inheritdoc cref="MaxValues"/>
    public const int MaxValueLength = 256;

    /// <summary>閱讀頁最多標示的命中數。</summary>
    public const int MatchLimit = 999;

    private readonly ReadingViewModel _reading;
    private readonly IAnnouncer _announcer;
    private readonly Func<string, IReadOnlyList<string>> _queryValues;
    private readonly StringTable _text = ReadingFindStrings.Table;
    private readonly CancellationTokenSource _closing = new();

    private bool _isOpen;
    private string _query = string.Empty;
    private bool _isComposing;
    private bool _changedWhileComposing;
    private string _resultText = string.Empty;
    private int _total;
    private int? _current;
    private long _generation;
    private IReadOnlyList<string> _sentValues = [];
    private bool _announcePending;
    private bool _active;
    private (ThreadId Thread, IReadOnlyList<string> Values)? _highlight;
    private bool _highlightApplied;
    private bool _disposed;

    /// <param name="reading">閱讀區；換討論串時關閉尋找列，開啟時展開摺疊的郵件。</param>
    /// <param name="announcer">以朗讀者宣告結果的數字。</param>
    /// <param name="queryValues">
    /// 由尋找列的文字產生查詢的值（例如再加上簡繁通用的正規化值）；省略時只有去掉頭尾空白的原文。
    /// 結果中空白、重複與超過上限的值會被去掉，最多取 <see cref="MaxValues"/> 個。
    /// </param>
    public ReadingFindViewModel(ReadingViewModel reading, IAnnouncer announcer, Func<string, IReadOnlyList<string>>? queryValues = null)
    {
        ArgumentNullException.ThrowIfNull(reading);
        ArgumentNullException.ThrowIfNull(announcer);
        _reading = reading;
        _announcer = announcer;
        _queryValues = queryValues ?? (text => [text]);
        _reading.Cleared += OnThreadCleared;
        _reading.ThreadShown += OnThreadShown;
    }

    /// <summary>要送給閱讀頁的動作，依發生的順序。</summary>
    public event EventHandler<ReadingFindRequest>? Requested;

    /// <summary>尋找列要取得鍵盤焦點並選取全部文字（開啟時，或已開啟時再次要求尋找）。</summary>
    public event EventHandler? FocusRequested;

    /// <summary>尋找列開啟中。</summary>
    public bool IsOpen
    {
        get => _isOpen;
        private set => SetProperty(ref _isOpen, value);
    }

    /// <summary>尋找列的文字；尋找列開啟而且不在組字中時，每次改變都立即尋找。</summary>
    public string Text
    {
        get => _query;
        set
        {
            if (!SetProperty(ref _query, value ?? string.Empty))
            {
                return;
            }

            if (IsComposing)
            {
                _changedWhileComposing = true;
            }
            else
            {
                Search();
            }
        }
    }

    /// <summary>輸入法正在組字。組字期間不尋找；組字結束（設回否）時，文字在組字期間有改變的話以最後的文字尋找。</summary>
    public bool IsComposing
    {
        get => _isComposing;
        set
        {
            if (SetProperty(ref _isComposing, value) && !value && _changedWhileComposing)
            {
                _changedWhileComposing = false;
                Search();
            }
        }
    }

    /// <summary>「第 x 個，共 y 個」、「沒有符合的結果」；沒有文字或還沒有結果時是空字串。</summary>
    public string ResultText
    {
        get => _resultText;
        private set => SetProperty(ref _resultText, value);
    }

    /// <summary>最近一次結果的命中數（最多 999）。</summary>
    public int Total
    {
        get => _total;
        private set
        {
            if (SetProperty(ref _total, value))
            {
                OnPropertyChanged(nameof(CanMove));
            }
        }
    }

    /// <summary>目前的命中是第幾個（從 1 起算）；沒有時為 <see langword="null"/>。</summary>
    public int? Current
    {
        get => _current;
        private set => SetProperty(ref _current, value);
    }

    /// <summary>有命中，可以移到上一個或下一個。</summary>
    public bool CanMove => IsOpen && Total > 0;

    /// <summary>
    /// 開啟尋找列（尋找命令）：尋找列取得焦點、摺疊的郵件全部展開；已有文字時立即以它尋找。
    /// 已經開啟時只把焦點交回尋找列。沒有顯示討論串時不做任何事。
    /// </summary>
    /// <returns>展開郵件（讀取它們的內文）的工作；呼叫端觀察它的失敗。尋找列在傳回之前就已開啟。</returns>
    public Task OpenAsync()
    {
        if (_disposed || _reading.Thread is null)
        {
            return Task.CompletedTask;
        }

        Task expanding = Task.CompletedTask;
        if (!IsOpen)
        {
            IsOpen = true;
            OnPropertyChanged(nameof(CanMove));

            // 搜尋結果的標示改為尋找列的文字；尋找列沒有文字時移除標示
            _sentValues = [];
            Search();
            if (_reading.CanExpandAll)
            {
                expanding = IgnoreCancellationAsync(_reading.ExpandAllAsync(_closing.Token));
            }
        }

        FocusRequested?.Invoke(this, EventArgs.Empty);
        return expanding;
    }

    /// <summary>關閉尋找列並移除所有標示；文字保留，下次開啟時再以它尋找。</summary>
    public void Close()
    {
        if (!IsOpen)
        {
            return;
        }

        IsOpen = false;
        IsComposing = false;
        _changedWhileComposing = false;
        OnPropertyChanged(nameof(CanMove));
        ClearPage();
    }

    /// <summary>移到下一個命中（Enter）；沒有命中時不做任何事。</summary>
    public void Next() => Step(ReadingFindRequestKind.Next);

    /// <summary>移到上一個命中（Shift+Enter）；沒有命中時不做任何事。</summary>
    public void Previous() => Step(ReadingFindRequestKind.Previous);

    /// <summary>
    /// 在指定的討論串中標示這些文字而不開啟尋找列（搜尋結果開啟的討論串）。討論串目前顯示中時立即標示；
    /// 還沒顯示時在它顯示後標示；換到其他討論串時移除標示。尋找列開啟中時以尋找列的文字為準，這次的要求不生效。
    /// 傳入空的清單取消標示。
    /// </summary>
    /// <param name="thread">要標示的討論串。</param>
    /// <param name="terms">搜尋的文字詞項；空白、重複與超過上限的會被去掉。</param>
    public void HighlightTerms(ThreadId thread, IReadOnlyList<string> terms)
    {
        ArgumentNullException.ThrowIfNull(terms);
        List<string> values = Clean(terms);
        _highlight = values.Count == 0 ? null : (thread, values);
        _highlightApplied = false;
        if (IsOpen)
        {
            return;
        }

        if (_highlight is null)
        {
            if (_active)
            {
                ClearPage();
            }

            return;
        }

        ApplyHighlight();
    }

    /// <summary>閱讀頁送來的結果；不是目前查詢世代的結果被忽略。</summary>
    public void ApplyResult(ReadingFindResult result)
    {
        ArgumentNullException.ThrowIfNull(result);
        if (!_active || result.Generation != _generation)
        {
            return;
        }

        Total = Math.Clamp(result.Total, 0, MatchLimit);
        Current = result.Current is { } current && current >= 1 && current <= Total ? current : null;
        if (!IsOpen)
        {
            return;
        }

        ResultText = Describe(Total, Current, result.LimitReached);
        if (_announcePending)
        {
            _announcePending = false;
            _announcer.Announce(ResultText);
        }
    }

    /// <summary>閱讀頁重新載入（頁面的標示都已消失）：關閉尋找列；搜尋結果的標示在目前的討論串中重新套用。</summary>
    public void PageReloaded()
    {
        _active = false;
        _sentValues = [];
        if (IsOpen)
        {
            IsOpen = false;
            IsComposing = false;
            _changedWhileComposing = false;
            OnPropertyChanged(nameof(CanMove));
            ResetResults();
        }

        _highlightApplied = false;
        ApplyHighlight();
    }

    public void Dispose()
    {
        if (_disposed)
        {
            return;
        }

        _disposed = true;
        _reading.Cleared -= OnThreadCleared;
        _reading.ThreadShown -= OnThreadShown;
        _closing.Cancel();
        _closing.Dispose();
    }

    private void Search()
    {
        if (!IsOpen || IsComposing)
        {
            return;
        }

        // 尋找列沒有文字時不尋找，不論查詢的值另外產生了什麼
        List<string> values = Text.Trim().Length == 0 ? [] : Clean(_queryValues(Text));
        if (values.Count == 0)
        {
            _announcePending = false;
            if (_active)
            {
                ClearPage();
            }

            _sentValues = [];
            return;
        }

        if (_active && values.SequenceEqual(_sentValues, StringComparer.Ordinal))
        {
            return;
        }

        _announcePending = true;
        Send(values, showCurrent: true);
    }

    private void Step(ReadingFindRequestKind kind)
    {
        if (!CanMove || !_active)
        {
            return;
        }

        _announcePending = true;
        Requested?.Invoke(this, new ReadingFindRequest(kind, _generation, [], ShowCurrent: true));
    }

    private void Send(IReadOnlyList<string> values, bool showCurrent)
    {
        _generation++;
        _sentValues = values;
        _active = true;
        Requested?.Invoke(this, new ReadingFindRequest(ReadingFindRequestKind.Find, _generation, values, showCurrent));
    }

    private void ClearPage()
    {
        _active = false;
        _sentValues = [];
        _announcePending = false;
        ResetResults();
        Requested?.Invoke(this, new ReadingFindRequest(ReadingFindRequestKind.Clear, _generation, [], ShowCurrent: false));
    }

    private void ResetResults()
    {
        Total = 0;
        Current = null;
        ResultText = string.Empty;
    }

    /// <summary>搜尋結果的標示：討論串正在顯示、尋找列沒有開啟、這次顯示還沒套用過時套用。</summary>
    private void ApplyHighlight()
    {
        if (IsOpen || _highlightApplied || _highlight is not { } highlight || _reading.Thread != highlight.Thread)
        {
            return;
        }

        _highlightApplied = true;
        Send(highlight.Values, showCurrent: false);
    }

    private void OnThreadCleared(object? sender, EventArgs e)
    {
        // 討論串換掉了：尋找列關閉、標示移除；搜尋結果的標示等指定的討論串顯示時再套用
        if (IsOpen)
        {
            Close();
        }
        else if (_active)
        {
            ClearPage();
        }

        _highlightApplied = false;
    }

    private void OnThreadShown(object? sender, EventArgs e) => ApplyHighlight();

    private string Describe(int total, int? current, bool limitReached)
    {
        if (total == 0)
        {
            return _text["NoResults"];
        }

        string count = limitReached
            ? _text.Format("OverLimit", total)
            : total.ToString(CultureInfo.CurrentCulture);
        return current is { } position ? _text.Format("Position", position, count) : _text.Format("Total", count);
    }

    /// <summary>去掉頭尾空白、空的與重複的值，太長的截斷，最多取上限的個數。</summary>
    private static List<string> Clean(IEnumerable<string> values)
    {
        var result = new List<string>(MaxValues);
        foreach (string value in values)
        {
            string trimmed = value?.Trim() ?? string.Empty;
            if (trimmed.Length > MaxValueLength)
            {
                trimmed = trimmed[..MaxValueLength];
                if (char.IsHighSurrogate(trimmed[^1]))
                {
                    trimmed = trimmed[..^1];
                }
            }

            if (trimmed.Length > 0 && !result.Contains(trimmed, StringComparer.Ordinal))
            {
                result.Add(trimmed);
                if (result.Count == MaxValues)
                {
                    break;
                }
            }
        }

        return result;
    }

    private static async Task IgnoreCancellationAsync(Task work)
    {
        try
        {
            await work;
        }
        catch (OperationCanceledException)
        {
            // 討論串已經換掉，或閱讀區已經處置
        }
    }
}
