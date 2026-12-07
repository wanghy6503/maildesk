using System.ComponentModel;
using System.Windows.Input;
using System.Windows.Threading;
using MailDesk.DesignSystem.Theming;
using MailDesk.Presentation.RawMessage;

namespace MailDesk.Desktop.RawMessage;

/// <summary>
/// 原始郵件視窗：以等寬的純文字顯示完整原始內容，永遠不轉譯。內容在這裡載入（尚未下載時先下載），
/// 可以尋找（不分大小寫）與全部複製；尋找的結果在文字中反白，視窗失去焦點時仍然看得見。
/// </summary>
/// <remarks>不是強制回應的視窗，與主視窗在同一個介面執行緒上；關閉時取消還在進行的載入。</remarks>
internal sealed partial class RawMessageWindow : IDisposable
{
    private readonly RawMessageViewModel _viewModel;
    private readonly CancellationTokenSource _closing = new();
    private bool _disposed;

    public RawMessageWindow(RawMessageViewModel viewModel, ThemeService theme)
    {
        ArgumentNullException.ThrowIfNull(viewModel);
        ArgumentNullException.ThrowIfNull(theme);
        _viewModel = viewModel;
        InitializeComponent();
        DataContext = viewModel;
        theme.Attach(this);
        viewModel.PropertyChanged += OnViewModelChanged;
        PreviewKeyDown += OnPreviewKeyDown;
        Loaded += (_, _) => Dispatcher.BeginInvoke(DispatcherPriority.Loaded, () => FindBox.Focus());
    }

    /// <summary>開始載入內容；顯示之後呼叫一次。失敗由呼叫端觀察。</summary>
    public Task LoadAsync() => _viewModel.LoadAsync(_closing.Token);

    /// <summary>停止還在進行的載入；視窗關閉時呼叫，只作用一次。</summary>
    public void Dispose()
    {
        if (_disposed)
        {
            return;
        }

        _disposed = true;
        _viewModel.PropertyChanged -= OnViewModelChanged;
        _closing.Cancel();
        _closing.Dispose();
    }

    protected override void OnClosed(EventArgs e)
    {
        base.OnClosed(e);
        Dispose();
    }

    private void OnViewModelChanged(object? sender, PropertyChangedEventArgs e)
    {
        if (e.PropertyName is nameof(RawMessageViewModel.CurrentMatch) or null or "")
        {
            ShowCurrentMatch();
        }

        if (e.PropertyName == nameof(RawMessageViewModel.FindText))
        {
            CopyResult.Text = string.Empty;
        }
    }

    /// <summary>把目前的尋找結果反白並捲到看得見的地方；沒有結果時只取消反白。</summary>
    private void ShowCurrentMatch()
    {
        if (_viewModel.CurrentMatch is not { } match)
        {
            RawText.Select(0, 0);
            return;
        }

        RawText.Select(match.Start, match.Length);
        RawText.ScrollToLine(RawText.GetLineIndexFromCharacterIndex(match.Start));
    }

    private void OnPreviewKeyDown(object sender, KeyEventArgs e)
    {
        if (e.Key == Key.Escape)
        {
            e.Handled = true;
            Close();
        }
    }

    private void OnFindKeyDown(object sender, KeyEventArgs e)
    {
        if (e.Key != Key.Enter)
        {
            return;
        }

        e.Handled = true;
        if (e.KeyboardDevice.Modifiers == ModifierKeys.Shift)
        {
            _viewModel.FindPrevious();
        }
        else
        {
            _viewModel.FindNext();
        }
    }

    private void OnFindNextClick(object sender, System.Windows.RoutedEventArgs e) => _viewModel.FindNext();

    private void OnFindPreviousClick(object sender, System.Windows.RoutedEventArgs e) => _viewModel.FindPrevious();

    private void OnCopyClick(object sender, System.Windows.RoutedEventArgs e) => CopyResult.Text = _viewModel.Copy();
}
