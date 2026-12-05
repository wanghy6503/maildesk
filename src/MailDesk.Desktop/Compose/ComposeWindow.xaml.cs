using System.ComponentModel;
using System.Windows;
using System.Windows.Input;
using MailDesk.Desktop.Input;
using MailDesk.Desktop.Shell;
using MailDesk.Presentation.Commands;
using MailDesk.Presentation.Compose;
using MailDesk.Presentation.Feedback;

namespace MailDesk.Desktop.Compose;

/// <summary>
/// 獨立撰寫視窗：標題是主旨（空白時為「新郵件」），最小 480×360。確認對話框顯示在這個視窗上。
/// 關閉視窗時先保存，保存失敗時不關閉並在撰寫檢視中說明原因。
/// </summary>
/// <remarks>
/// 按鍵與主視窗一樣先經過命令系統（撰寫作用域的綁定在撰寫檢視中遮蔽外層），但 Esc 不交給命令系統：
/// 主視窗的 Esc 動作（清除選取、返回清單）與這個視窗無關，Esc 留給自動完成清單、選單與飛出視窗自己關閉。
/// </remarks>
internal sealed partial class ComposeWindow : IConfirmationPresenter
{
    private ComposeViewModel? _compose;
    private ComposeShell? _shell;
    private bool _closeAllowed;
    private bool _closing;

    public ComposeWindow()
    {
        InitializeComponent();
        PreviewKeyDown += OnPreviewKeyDown;
    }

    /// <summary>接上撰寫檢視模型；顯示之前呼叫一次。傳回視窗中的撰寫檢視。</summary>
    public ComposeView Attach(ComposeViewModel compose, ComposeShell shell)
    {
        _compose = compose;
        _shell = shell;
        compose.Confirmations = new ConfirmationService(this);
        View.Initialize(compose, shell, () => Dialogs.IsOpen);
        compose.PropertyChanged += OnComposeChanged;
        UpdateTitle();
        return View;
    }

    /// <summary>撰寫檢視模型已經結束（或搬到別處）：不再保存，直接關閉視窗。</summary>
    public void CloseFromHost()
    {
        _closeAllowed = true;
        if (IsLoaded || IsVisible)
        {
            // 可能在這個視窗自己的關閉處理中被呼叫（保存同步完成時）：排到之後再關閉
            _ = Dispatcher.BeginInvoke(Close);
        }
    }

    public Task<ConfirmationResult> ShowAsync(ConfirmationDialog dialog) => DialogConfirmations.ShowAsync(Dialogs, dialog);

    protected override void OnClosing(CancelEventArgs e)
    {
        base.OnClosing(e);
        if (_closeAllowed || _compose is not { } compose)
        {
            return;
        }

        // 保存是非同步的：先取消這次關閉，保存並結束撰寫檢視之後由開啟入口移除檢視時再關閉
        e.Cancel = true;
        if (!_closing)
        {
            _closing = true;
            _shell?.Watch(CloseComposeAsync(compose));
        }
    }

    protected override void OnClosed(EventArgs e)
    {
        base.OnClosed(e);
        if (_compose is { } compose)
        {
            compose.PropertyChanged -= OnComposeChanged;
        }
    }

    private async Task CloseComposeAsync(ComposeViewModel compose)
    {
        try
        {
            await compose.CloseAsync();
        }
        finally
        {
            _closing = false;
        }
    }

    private void OnComposeChanged(object? sender, PropertyChangedEventArgs e)
    {
        if (e.PropertyName is nameof(ComposeViewModel.WindowTitle) or null or "")
        {
            UpdateTitle();
        }
    }

    private void UpdateTitle()
    {
        Title = _compose?.WindowTitle ?? string.Empty;
        TitleBar.Title = Title;
    }

    private void OnPreviewKeyDown(object sender, KeyEventArgs e)
    {
        if (_shell is not { } shell || e.Key == Key.Escape || Dialogs.IsOpen)
        {
            return;
        }

        bool composing = e.Key == Key.ImeProcessed;
        KeyChord? chord = KeyChordConverter.ToChord(KeyChordConverter.ActualKey(e), e.KeyboardDevice.Modifiers);
        if (chord is null && !composing)
        {
            return;
        }

        DependencyObject? focused = Keyboard.FocusedElement as DependencyObject;
        KeyResolution resolution = shell.Resolver.Resolve(new KeyInput(
            chord ?? default,
            focused is null ? CommandScope.Window : KeyboardScope.GetScope(focused),
            KeyboardScope.IsTextInput(focused),
            composing,
            IsModalOverlayOpen: false));
        if (resolution.Kind == KeyResolutionKind.Unavailable)
        {
            shell.ShowUnavailableReason(resolution.Reason!);
        }

        if (resolution.IsHandled)
        {
            e.Handled = true;
        }
    }
}
