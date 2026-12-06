using System.ComponentModel;
using System.Windows;
using System.Windows.Input;
using System.Windows.Threading;
using MailDesk.DesignSystem.Feedback;
using MailDesk.Presentation.Feedback;
using MailDesk.Presentation.Reading;

namespace MailDesk.Desktop.Reading;

/// <summary>
/// 閱讀區頂端的尋找列（閱讀窗格與獨立閱讀視窗共用）：文字框、「第 x 個，共 y 個」、上一個、下一個與關閉。
/// 狀態都在 <see cref="ReadingFindViewModel"/>；這裡只把輸入法的組字狀態、Enter 與 Shift+Enter 交給它，並依它開啟、關閉與取得焦點。
/// </summary>
/// <remarks>
/// 結果的數字以這個控制項為來源向朗讀者宣告（<see cref="IAnnouncer"/>）。Esc 由視窗處理：尋找列有焦點時，
/// 視窗呼叫 <see cref="Cancel"/>。只能在介面執行緒上使用。
/// </remarks>
internal sealed partial class ReadingFindBar : IAnnouncer
{
    private ReadingFindViewModel? _find;

    public ReadingFindBar()
    {
        InitializeComponent();

        // 組字從 TextInputStart 開始，到 TextInput 結束。文字框在 TextInput 的類別處理常式中插入文字並把事件標為已處理，
        // 所以這裡要接收已處理的事件，才能在最終文字已經寫入之後結束組字
        TextCompositionManager.AddPreviewTextInputStartHandler(Input, OnCompositionStarted);
        Input.AddHandler(TextCompositionManager.TextInputEvent, new TextCompositionEventHandler(OnCompositionCompleted), handledEventsToo: true);
        Input.PreviewKeyDown += OnInputPreviewKeyDown;
    }

    /// <summary>尋找列關閉時鍵盤焦點在尋找列中：呼叫端把焦點交回閱讀內容。</summary>
    public event EventHandler? FocusReturned;

    /// <summary>尋找列開啟中而且鍵盤焦點在其中；這時 Esc 關閉尋找列。</summary>
    public bool HasFocusedFind => _find?.IsOpen == true && IsKeyboardFocusWithin;

    /// <summary>接上閱讀區的信內尋找；只能接上一次。</summary>
    public void Attach(ReadingFindViewModel find)
    {
        ArgumentNullException.ThrowIfNull(find);
        if (_find is not null)
        {
            throw new InvalidOperationException("The find bar is already attached.");
        }

        _find = find;
        DataContext = find;
        find.PropertyChanged += OnFindChanged;
        find.FocusRequested += OnFocusRequested;
        UpdateState();
    }

    /// <summary>解除接上的信內尋找（視窗關閉時）。</summary>
    public void Detach()
    {
        if (_find is null)
        {
            return;
        }

        _find.PropertyChanged -= OnFindChanged;
        _find.FocusRequested -= OnFocusRequested;
        _find = null;
        DataContext = null;
    }

    /// <summary>關閉尋找列並移除標示（尋找列有焦點時的 Esc）。</summary>
    public void Cancel() => _find?.Close();

    /// <inheritdoc/>
    public void Announce(string text)
    {
        if (IsVisible)
        {
            FeedbackAnnouncer.Announce(Result, text);
        }
    }

    private void OnFindChanged(object? sender, PropertyChangedEventArgs e)
    {
        if (e.PropertyName is nameof(ReadingFindViewModel.IsOpen) or nameof(ReadingFindViewModel.CanMove) or null or "")
        {
            bool hadFocus = IsKeyboardFocusWithin;
            UpdateState();
            if (hadFocus && _find?.IsOpen == false)
            {
                FocusReturned?.Invoke(this, EventArgs.Empty);
            }
        }
    }

    private void UpdateState()
    {
        Visibility = _find?.IsOpen == true ? Visibility.Visible : Visibility.Collapsed;
        bool canMove = _find?.CanMove == true;
        PreviousButton.IsEnabled = canMove;
        NextButton.IsEnabled = canMove;
    }

    private void OnFocusRequested(object? sender, EventArgs e)
    {
        // 尋找列剛變為可見時還沒有排版，等這一輪處理完再移動焦點
        Dispatcher.BeginInvoke(DispatcherPriority.Input, () =>
        {
            if (_find?.IsOpen == true)
            {
                Input.Focus();
                Keyboard.Focus(Input);
                Input.SelectAll();
            }
        });
    }

    private void OnCompositionStarted(object sender, TextCompositionEventArgs e)
    {
        if (_find is not null)
        {
            _find.IsComposing = true;
        }
    }

    private void OnCompositionCompleted(object sender, TextCompositionEventArgs e)
    {
        if (_find is not null)
        {
            _find.IsComposing = false;
        }
    }

    private void OnInputPreviewKeyDown(object sender, KeyEventArgs e)
    {
        // 組字期間的 Enter 屬於輸入法
        if (_find is not { } find || e.Key != Key.Enter || find.IsComposing)
        {
            return;
        }

        e.Handled = true;
        if ((Keyboard.Modifiers & ModifierKeys.Shift) != 0)
        {
            find.Previous();
        }
        else
        {
            find.Next();
        }
    }

    private void OnPreviousClick(object sender, RoutedEventArgs e) => _find?.Previous();

    private void OnNextClick(object sender, RoutedEventArgs e) => _find?.Next();

    private void OnCloseClick(object sender, RoutedEventArgs e) => _find?.Close();
}
