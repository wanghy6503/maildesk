using MailDesk.Core.Conversion;
using MailDesk.Presentation.Feedback;

namespace MailDesk.Presentation.Conversion;

/// <summary>
/// 轉換引擎無法使用時，在狀態列說明一次「台灣繁體顯示暫時無法使用」與原因的類型；這時所有文字都顯示原文。
/// </summary>
/// <remarks>
/// <para>
/// 說明在功能開啟（全域或任一帳號不是不轉換）而引擎第一次無法使用時出現，引擎恢復或功能關閉時移除。
/// 這次執行中只出現一次：之後再無法使用（例如在設定頁重試又失敗）時，診斷資訊由設定頁顯示，狀態列不再說明。
/// </para>
/// <para>這個物件不會載入引擎，只觀察它的狀態。除了建構式與 <see cref="Dispose"/>，所有成員只能在介面執行緒上使用。</para>
/// </remarks>
public sealed class ConversionUnavailableNotice : IDisposable
{
    private readonly IDisplayConversion _display;
    private readonly IChineseConverter _converter;
    private readonly StatusBarService _statusBar;
    private readonly SynchronizationContext _uiContext;
    private bool _shown;
    private bool _showing;
    private bool _disposed;

    /// <param name="display">台灣繁體顯示的設定服務：功能關閉時不說明。</param>
    /// <param name="converter">轉換引擎；只讀取狀態。</param>
    /// <param name="statusBar">狀態列。</param>
    /// <param name="uiContext">介面執行緒的同步內容；引擎在背景執行緒上通知狀態的改變。</param>
    public ConversionUnavailableNotice(IDisplayConversion display, IChineseConverter converter, StatusBarService statusBar, SynchronizationContext uiContext)
    {
        ArgumentNullException.ThrowIfNull(display);
        ArgumentNullException.ThrowIfNull(converter);
        ArgumentNullException.ThrowIfNull(statusBar);
        ArgumentNullException.ThrowIfNull(uiContext);
        _display = display;
        _converter = converter;
        _statusBar = statusBar;
        _uiContext = uiContext;
    }

    /// <summary>開始觀察引擎的狀態與設定，並依目前的狀態更新一次。只呼叫一次。</summary>
    public void Start()
    {
        _converter.StatusChanged += OnChanged;
        _display.Changed += OnChanged;
        Update();
    }

    public void Dispose()
    {
        if (_disposed)
        {
            return;
        }

        _disposed = true;
        _converter.StatusChanged -= OnChanged;
        _display.Changed -= OnChanged;
    }

    private void OnChanged(object? sender, EventArgs e) => _uiContext.Post(_ => Update(), null);

    private void Update()
    {
        if (_disposed)
        {
            return;
        }

        ChineseConverterStatus status = _converter.Status;
        bool unavailable = status.State == ChineseConverterState.Unavailable && _display.Current.IsEnabled;
        if (unavailable && !_shown)
        {
            _shown = true;
            _showing = true;
            _statusBar.Notice = ChineseDisplayStrings.Table.Format("Status.Unavailable", ChineseDisplayStrings.FailureName(status.Failure));
        }
        else if (!unavailable && _showing)
        {
            _showing = false;
            _statusBar.Notice = null;
        }
    }
}
