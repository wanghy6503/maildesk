using System.ComponentModel;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Input;
using MailDesk.DesignSystem.Theming;
using MailDesk.DesignSystem.Web;
using MailDesk.Desktop.Shell;
using MailDesk.Presentation.Feedback;
using MailDesk.Presentation.Preview;
using MailDesk.Presentation.Reading.Links;
using Microsoft.Extensions.Logging;

namespace MailDesk.Desktop.Preview;

/// <summary>
/// 附件預覽視窗：圖片、PDF、文字或「不預覽」的說明。Esc 關閉；左右鍵（焦點不在文字中時）與兩個按鈕在同一封郵件的附件之間切換。
/// PDF 的網頁區第一次需要時才建立（閱讀區的瀏覽器環境）；確認對話框（包含 PDF 中連結的確認）顯示在這個視窗上。
/// 關閉時取消進行中的下載並刪除暫存檔。
/// </summary>
/// <remarks>不是強制回應的視窗，與主視窗在同一個介面執行緒上。由 <see cref="WpfAttachmentPreviews"/> 建立；公開是為了以控制項測試驗證。</remarks>
public sealed partial class AttachmentPreviewWindow : IConfirmationPresenter
{
    private readonly AttachmentPreviewViewModel _viewModel;
    private readonly Func<IConfirmationPresenter, LinkConfirmation> _createLinks;
    private readonly WebRegionEnvironmentOptions _environment;
    private readonly ILogger _logger;
    private PdfPreviewPage? _pdf;

    /// <param name="viewModel">預覽的內容。</param>
    /// <param name="theme">主題。</param>
    /// <param name="environment">閱讀區的瀏覽器環境（PDF 用）。</param>
    /// <param name="createLinks">以這個視窗的確認建立連結確認（PDF 中的連結）。</param>
    /// <param name="logger">只記錄種類。</param>
    public AttachmentPreviewWindow(
        AttachmentPreviewViewModel viewModel,
        ThemeService theme,
        WebRegionEnvironmentOptions environment,
        Func<IConfirmationPresenter, LinkConfirmation> createLinks,
        ILogger logger)
    {
        ArgumentNullException.ThrowIfNull(viewModel);
        ArgumentNullException.ThrowIfNull(theme);
        ArgumentNullException.ThrowIfNull(environment);
        ArgumentNullException.ThrowIfNull(createLinks);
        ArgumentNullException.ThrowIfNull(logger);
        _viewModel = viewModel;
        _environment = environment;
        _createLinks = createLinks;
        _logger = logger;
        InitializeComponent();
        DataContext = viewModel;
        theme.Attach(this);

        string previous = PreviewStrings.Get("Previous");
        string next = PreviewStrings.Get("Next");
        PreviousButton.ToolTip = previous;
        AutomationProperties.SetName(PreviousButton, previous);
        NextButton.ToolTip = next;
        AutomationProperties.SetName(NextButton, next);
        OpenButton.Content = PreviewStrings.Get("OpenExternally");
        LoadingText.Text = PreviewStrings.Get("Loading");

        viewModel.PropertyChanged += OnViewModelChanged;
        PreviewKeyDown += OnPreviewKeyDown;
        UpdateState();
    }

    /// <inheritdoc/>
    public Task<ConfirmationResult> ShowAsync(ConfirmationDialog dialog) => DialogConfirmations.ShowAsync(Dialogs, dialog);

    protected override void OnClosed(EventArgs e)
    {
        base.OnClosed(e);
        _viewModel.PropertyChanged -= OnViewModelChanged;
        _pdf?.Clear();
        _viewModel.Close();
    }

    private void OnViewModelChanged(object? sender, PropertyChangedEventArgs e)
    {
        if (e.PropertyName is nameof(AttachmentPreviewViewModel.State) or nameof(AttachmentPreviewViewModel.Progress)
            or nameof(AttachmentPreviewViewModel.Pdf) or null or "")
        {
            UpdateState();
        }
    }

    private void UpdateState()
    {
        AttachmentPreviewState state = _viewModel.State;
        Loading.Visibility = state == AttachmentPreviewState.Loading ? Visibility.Visible : Visibility.Collapsed;
        LoadingProgress.IsIndeterminate = _viewModel.Progress is null;
        LoadingProgress.Value = _viewModel.Progress ?? 0;
        ImageArea.Visibility = state == AttachmentPreviewState.Image ? Visibility.Visible : Visibility.Collapsed;
        TextView.Visibility = state == AttachmentPreviewState.Text ? Visibility.Visible : Visibility.Collapsed;
        PdfArea.Visibility = state == AttachmentPreviewState.Pdf ? Visibility.Visible : Visibility.Collapsed;
        if (state == AttachmentPreviewState.Text)
        {
            TextView.ScrollToHome();
        }

        if (state == AttachmentPreviewState.Pdf && _viewModel.Pdf is { } pdf)
        {
            PdfPage().Show(pdf);
        }
        else
        {
            _pdf?.Clear();
        }
    }

    /// <summary>第一次顯示 PDF 時建立網頁區與它的政策。</summary>
    private PdfPreviewPage PdfPage()
    {
        if (_pdf is { } page)
        {
            return page;
        }

        var region = new WebRegion();
        AutomationProperties.SetAutomationId(region, "MailDesk.AttachmentPreview.Pdf");
        AutomationProperties.SetName(region, _viewModel.Title);
        region.AcceleratorKeyPressed += OnBrowserAcceleratorKey;
        _pdf = PdfPreviewPage.Attach(region, _environment, _createLinks(this), _viewModel.ShowsJunkMail, _logger);
        PdfArea.Child = region;
        return _pdf;
    }

    private void OnPreviewKeyDown(object sender, KeyEventArgs e)
    {
        // 確認對話框（例如 PDF 中連結的確認）開著時，按鍵交給它處理：Esc 關閉的是對話框而不是視窗
        if (Dialogs.IsOpen)
        {
            return;
        }

        if (e.Key == Key.Escape && Keyboard.Modifiers == ModifierKeys.None)
        {
            e.Handled = true;
            Close();
            return;
        }

        // 文字方塊中的左右鍵移動游標，不切換附件
        if (Keyboard.Modifiers != ModifierKeys.None || TextView.IsKeyboardFocusWithin)
        {
            return;
        }

        if (e.Key == Key.Left)
        {
            e.Handled = true;
            Watch(_viewModel.PreviousAsync());
        }
        else if (e.Key == Key.Right)
        {
            e.Handled = true;
            Watch(_viewModel.NextAsync());
        }
    }

    /// <summary>焦點在 PDF 中時，瀏覽器把 Esc 這類加速鍵轉送過來（左右鍵留給檢視器捲動）。</summary>
    private void OnBrowserAcceleratorKey(object? sender, WebAcceleratorKeyEventArgs e)
    {
        if (e.Key == Key.Escape && e.Modifiers == ModifierKeys.None && !Dialogs.IsOpen)
        {
            e.Handled = true;

            // 處理常式執行期間瀏覽器被阻塞，關閉視窗排到之後
            Dispatcher.BeginInvoke(Close);
        }
    }

    private void OnPreviousClick(object sender, RoutedEventArgs e) => Watch(_viewModel.PreviousAsync());

    private void OnNextClick(object sender, RoutedEventArgs e) => Watch(_viewModel.NextAsync());

    private void OnOpenClick(object sender, RoutedEventArgs e) => Watch(_viewModel.OpenExternallyAsync());

    private void Watch(Task work) => _ = ObserveAsync(work);

    private async Task ObserveAsync(Task work)
    {
        try
        {
            await work.ConfigureAwait(true);
        }
        catch (OperationCanceledException)
        {
            // 視窗已經關閉或切換到其他附件
        }
#pragma warning disable CA1031 // 預覽失敗不得讓應用程式結束；記錄後由使用者重新開啟
        catch (Exception exception)
        {
            PreviewLog.WorkFailed(_logger, exception);
        }
#pragma warning restore CA1031
    }
}

/// <summary>附件預覽的日誌訊息。只記錄種類，不記錄檔名、路徑與內容。</summary>
internal static partial class PreviewLog
{
    [LoggerMessage(Level = LogLevel.Warning, Message = "An attachment preview action failed")]
    public static partial void WorkFailed(ILogger logger, Exception exception);
}
