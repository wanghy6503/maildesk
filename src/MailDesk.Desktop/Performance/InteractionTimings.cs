using System.ComponentModel;
using System.Diagnostics;
using System.Globalization;
using System.Windows.Threading;
using MailDesk.Presentation.Mailbox;
using MailDesk.Presentation.Reading;
using MailDesk.Presentation.Workspace;

namespace MailDesk.Desktop.Performance;

/// <summary>
/// 在行程內量互動的耗時，量測工具經控制通道讀取，不必從外面反覆查詢輔助技術的樹
/// （那些查詢由介面執行緒回答，查詢本身就會拖慢、甚至造成要量的停頓）：
/// <list type="bullet">
///   <item><c>open</c>：選取改變到閱讀區顯示選取的討論串（閱讀模型載入完成、標頭與卡片送給閱讀頁），
///   再等介面執行緒做完這一輪的版面配置與繪製。閱讀頁內郵件框架的載入不在其中。</item>
///   <item><c>search</c>：切換到搜尋的檢視到清單載入結果的第一頁，再等這一輪的版面配置與繪製。</item>
///   <item><c>view</c>：任何檢視的切換（包含搜尋）到清單載入第一頁並繪製；量測工具以它等待回到一般檢視，不必查詢輔助技術的樹。</item>
/// </list>
/// 另外記下啟動的兩個時間點（從程序啟動起算）：主視窗顯示之後介面執行緒第一次能處理輸入
/// （比輸入優先的工作——版面配置、繪製、資料繫結——都做完了），以及清單的第一頁載入並繪製完成。
/// 只有毫秒數，沒有任何郵件內容。所有事件都在介面執行緒上送達，量測的狀態只在介面執行緒上改變；讀取另外加鎖。
/// </summary>
internal sealed class InteractionTimings : IDisposable
{
    public const string Open = "open";
    public const string Search = "search";
    public const string View = "view";

    private const int MaxSamples = 500;

    private readonly WorkspaceContext _workspace;
    private readonly ReadingViewModel _reading;
    private readonly ThreadListViewModel _list;
    private readonly Dispatcher _dispatcher;
    private readonly Lock _gate = new();
    private readonly List<double> _opens = [];
    private readonly List<double> _searches = [];
    private readonly List<double> _views = [];
    private long? _openStarted;
    private long? _viewStarted;
    private bool _viewIsSearch;
    private bool _viewSawLoading;
    private readonly DateTime _processStarted;
    private double _inputReady = -1;
    private double _firstPage = -1;
    private bool _firstPageScheduled;

    public InteractionTimings(WorkspaceContext workspace, ReadingViewModel reading, ThreadListViewModel list, Dispatcher dispatcher)
    {
        _workspace = workspace;
        _reading = reading;
        _list = list;
        _dispatcher = dispatcher;
        _workspace.SelectionChanged += OnSelectionChanged;
        _workspace.ViewChanged += OnViewChanged;
        _reading.ThreadShown += OnThreadShown;
        _list.PropertyChanged += OnListChanged;
        using (Process process = Process.GetCurrentProcess())
        {
            _processStarted = process.StartTime;
        }

        _dispatcher.BeginInvoke(DispatcherPriority.Input, WhenInputReady);
    }

    /// <summary><c>ok inputReadyMs=… firstPageMs=…</c>：啟動的兩個時間點，還沒到的是 -1。</summary>
    public string StartupReport()
    {
        lock (_gate)
        {
            return string.Create(CultureInfo.InvariantCulture, $"ok inputReadyMs={_inputReady:0.0} firstPageMs={_firstPage:0.0}");
        }
    }

    /// <summary><c>ok count=… lastMs=…</c>：至今量到幾次與最後一次的毫秒數；不認得的種類回傳錯誤。</summary>
    public string Report(string kind)
    {
        List<double>? samples = kind switch
        {
            Open => _opens,
            Search => _searches,
            View => _views,
            _ => null,
        };
        if (samples is null)
        {
            return "error unknown timing";
        }

        lock (_gate)
        {
            double last = samples.Count == 0 ? -1 : samples[^1];
            return string.Create(CultureInfo.InvariantCulture, $"ok count={samples.Count} lastMs={last:0.0}");
        }
    }

    public void Dispose()
    {
        _workspace.SelectionChanged -= OnSelectionChanged;
        _workspace.ViewChanged -= OnViewChanged;
        _reading.ThreadShown -= OnThreadShown;
        _list.PropertyChanged -= OnListChanged;
    }

    private void OnSelectionChanged(object? sender, EventArgs e) => _openStarted = Stopwatch.GetTimestamp();

    private void OnThreadShown(object? sender, EventArgs e)
    {
        // 閱讀區顯示的必須是選取的那個討論串：重新整理卡片也會再顯示一次，那不算一次開信
        if (_openStarted is not { } started || _reading.Thread is not { } thread || _workspace.ReadingTarget.Thread != thread)
        {
            return;
        }

        _openStarted = null;
        AfterRender(started, _opens);
    }

    private void OnViewChanged(object? sender, EventArgs e)
    {
        _viewStarted = Stopwatch.GetTimestamp();
        _viewIsSearch = _workspace.CurrentView.IsSearch;
        _viewSawLoading = _list.IsLoading;
    }

    private void OnListChanged(object? sender, PropertyChangedEventArgs e)
    {
        if (e.PropertyName != nameof(ThreadListViewModel.IsLoading))
        {
            return;
        }

        if (!_list.IsLoading && !_firstPageScheduled)
        {
            _firstPageScheduled = true;
            _dispatcher.InvokeAsync(() => SetStartup(ref _firstPage), DispatcherPriority.Loaded);
        }

        if (_viewStarted is not { } started)
        {
            return;
        }

        if (_list.IsLoading)
        {
            _viewSawLoading = true;
            return;
        }

        // 清單在第一頁加入之後才結束載入
        if (_viewSawLoading)
        {
            _viewStarted = null;
            AfterRender(started, _views);
            if (_viewIsSearch)
            {
                AfterRender(started, _searches);
            }
        }
    }

    /// <summary>
    /// 輸入優先的工作第一次執行：主視窗已經顯示時就是可以操作的時間點；還沒顯示（啟動途中有東西先處理了訊息）時再排一次。
    /// </summary>
    private void WhenInputReady()
    {
        if (System.Windows.Application.Current?.MainWindow is not { IsVisible: true })
        {
            _dispatcher.BeginInvoke(DispatcherPriority.Input, WhenInputReady);
            return;
        }

        SetStartup(ref _inputReady);
    }

    private void SetStartup(ref double field)
    {
        double elapsed = (DateTime.Now - _processStarted).TotalMilliseconds;
        lock (_gate)
        {
            field = elapsed;
        }
    }

    /// <summary>以比繪製低的優先序排入：執行時這一輪的版面配置與繪製已經做完，記下從開始到這時的毫秒數。</summary>
    private void AfterRender(long started, List<double> samples) =>
        _dispatcher.InvokeAsync(
            () =>
            {
                double elapsed = Stopwatch.GetElapsedTime(started).TotalMilliseconds;
                lock (_gate)
                {
                    if (samples.Count == MaxSamples)
                    {
                        samples.RemoveAt(0);
                    }

                    samples.Add(elapsed);
                }
            },
            DispatcherPriority.Loaded);
}
