using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Input;
using System.Windows.Media.Animation;
using MailDesk.DesignSystem.Overlays;

namespace MailDesk.DesignSystem.Feedback;

/// <summary>對話框的按鈕。</summary>
public enum DialogButton
{
    Primary,
    Secondary,
    Cancel,
}

/// <summary>確認對話框要顯示的內容。</summary>
/// <param name="Title">標題。</param>
/// <param name="Message">內容。</param>
/// <param name="PrimaryText">主要動作的文字，畫在最右側。</param>
/// <param name="CancelText">取消的文字。</param>
public sealed record ConfirmationContent(string Title, string Message, string PrimaryText, string CancelText)
{
    /// <summary>主要動作是破壞性的操作，以破壞性的樣式顯示。</summary>
    public bool IsDestructive { get; init; }

    /// <summary>可選的第三個動作，畫在取消的左側。</summary>
    public string? SecondaryText { get; init; }

    /// <summary>可選的核取項目，例如「不再詢問」。</summary>
    public string? CheckBoxText { get; init; }

    /// <summary>開啟時取得焦點、按 Enter 時觸發的按鈕。</summary>
    public DialogButton DefaultButton { get; init; } = DialogButton.Primary;
}

/// <summary>使用者按下的按鈕，以及核取項目是否勾選。Esc 與取消都是 <see cref="DialogButton.Cancel"/>，此時不回報勾選。</summary>
public sealed record DialogOutcome(DialogButton Button, bool IsChecked);

/// <summary>
/// 視窗的強制回應對話框。放在視窗根部、包住視窗的全部內容（<see cref="ContentControl.Content"/>），一個視窗一個。
/// </summary>
/// <remarks>
/// <para>
/// 開啟時先向視窗的 <see cref="OverlayCoordinator"/> 要求把網頁區換成靜態畫面，完成之後才顯示遮罩與對話框，
/// 關閉時先移除遮罩再釋放，網頁區換回即時內容。
/// </para>
/// <para>
/// 開啟時焦點移到預設按鈕，Tab 只在對話框內循環，Esc 等於取消；關閉後焦點回到開啟前擁有焦點的元素。
/// 外殼的按鍵解析以 <see cref="IsOpen"/> 判斷是否有強制回應的介面，以 <see cref="Cancel"/> 從外部取消。
/// </para>
/// </remarks>
[TemplatePart(Name = OverlayPart, Type = typeof(FrameworkElement))]
[TemplatePart(Name = PrimaryPart, Type = typeof(ButtonBase))]
[TemplatePart(Name = SecondaryPart, Type = typeof(ButtonBase))]
[TemplatePart(Name = CancelPart, Type = typeof(ButtonBase))]
[TemplatePart(Name = CheckBoxPart, Type = typeof(ToggleButton))]
public class DialogHost : ContentControl
{
    private static readonly DependencyPropertyKey DialogKey = DependencyProperty.RegisterReadOnly(
        nameof(Dialog), typeof(ConfirmationContent), typeof(DialogHost), new PropertyMetadata(null));

    private static readonly DependencyPropertyKey IsOpenKey = DependencyProperty.RegisterReadOnly(
        nameof(IsOpen), typeof(bool), typeof(DialogHost), new PropertyMetadata(false, (d, _) => ((DialogHost)d).IsOpenChanged?.Invoke(d, EventArgs.Empty)));

    /// <summary>目前顯示的內容；範本以它繫結文字。</summary>
    public static readonly DependencyProperty DialogProperty = DialogKey.DependencyProperty;

    public static readonly DependencyProperty IsOpenProperty = IsOpenKey.DependencyProperty;

    private const string OverlayPart = "PART_Overlay";
    private const string PrimaryPart = "PART_Primary";
    private const string SecondaryPart = "PART_Secondary";
    private const string CancelPart = "PART_Cancel";
    private const string CheckBoxPart = "PART_CheckBox";

    private TaskCompletionSource<DialogOutcome>? _result;
    private IDisposable? _coverage;
    private IInputElement? _returnFocus;

    static DialogHost()
    {
        DefaultStyleKeyProperty.OverrideMetadata(typeof(DialogHost), new FrameworkPropertyMetadata(typeof(DialogHost)));
    }

    public DialogHost()
    {
        AddHandler(ButtonBase.ClickEvent, new RoutedEventHandler(OnButtonClick));

        // 視窗關閉或主機離開畫面時，開啟中的對話框等於取消
        Unloaded += (_, _) => Cancel();
    }

    /// <summary><see cref="IsOpen"/> 改變時發生。</summary>
    public event EventHandler? IsOpenChanged;

    public ConfirmationContent? Dialog => (ConfirmationContent?)GetValue(DialogProperty);

    /// <summary>
    /// 有對話框開啟中，包含正在等待網頁區換成靜態畫面的期間。開啟期間背後的工作區不應該收到任何命令。
    /// </summary>
    public bool IsOpen => (bool)GetValue(IsOpenProperty);

    /// <summary>
    /// 顯示對話框，完成時回傳使用者的選擇。同一時間只能有一個；排隊由呼叫端負責。
    /// </summary>
    /// <exception cref="InvalidOperationException">已經有對話框開啟，或主機不在視窗中。</exception>
    public async Task<DialogOutcome> ShowAsync(ConfirmationContent content)
    {
        ArgumentNullException.ThrowIfNull(content);
        if (IsOpen)
        {
            throw new InvalidOperationException("A dialog is already open in this window.");
        }

        Window window = Window.GetWindow(this) ?? throw new InvalidOperationException("The dialog host must be inside a window.");
        ApplyTemplate();

        var result = new TaskCompletionSource<DialogOutcome>(TaskCreationOptions.RunContinuationsAsynchronously);
        _result = result;
        _returnFocus = Keyboard.FocusedElement;
        SetValue(DialogKey, content);
        SetValue(IsOpenKey, true);

        IDisposable coverage;
        try
        {
            coverage = await OverlayCoordinator.For(window).CoverAsync();
        }
        catch
        {
            _result = null;
            SetValue(IsOpenKey, false);
            SetValue(DialogKey, null);
            throw;
        }

        if (result.Task.IsCompleted)
        {
            // 等待網頁區換成靜態畫面的期間就被取消了：不顯示，直接釋放
            coverage.Dispose();
        }
        else
        {
            _coverage = coverage;
            ShowOverlay();
        }

        return await result.Task;
    }

    /// <summary>取消開啟中的對話框（等同 Esc）；沒有對話框時沒有效果。</summary>
    public void Cancel() => Complete(DialogButton.Cancel);

    public override void OnApplyTemplate()
    {
        base.OnApplyTemplate();
        if (Overlay is { } overlay && !IsOpen)
        {
            overlay.Visibility = Visibility.Collapsed;
        }
    }

    protected override void OnKeyDown(KeyEventArgs e)
    {
        ArgumentNullException.ThrowIfNull(e);
        if (IsOpen && e.Key == Key.Escape)
        {
            e.Handled = true;
            Cancel();
            return;
        }

        base.OnKeyDown(e);
    }

    private FrameworkElement? Overlay => GetTemplateChild(OverlayPart) as FrameworkElement;

    private ButtonBase? Part(DialogButton button) => GetTemplateChild(button switch
    {
        DialogButton.Primary => PrimaryPart,
        DialogButton.Secondary => SecondaryPart,
        _ => CancelPart,
    }) as ButtonBase;

    private void ShowOverlay()
    {
        if (Overlay is not { } overlay)
        {
            return;
        }

        overlay.Visibility = Visibility.Visible;
        if (TryFindResource("Md.Motion.Normal") is Duration { HasTimeSpan: true } duration && duration.TimeSpan > TimeSpan.Zero)
        {
            overlay.BeginAnimation(OpacityProperty, new DoubleAnimation(0, 1, duration) { EasingFunction = TryFindResource("Md.Motion.Ease.Enter") as IEasingFunction });
        }

        // 預設按鈕在焦點位於核取項目時也由 Enter 觸發
        DialogButton defaultChoice = Dialog?.DefaultButton ?? DialogButton.Primary;
        foreach (DialogButton choice in Enum.GetValues<DialogButton>())
        {
            if (Part(choice) is Button candidate)
            {
                candidate.IsDefault = choice == defaultChoice;
            }
        }

        overlay.UpdateLayout();
        if (Part(defaultChoice) is { IsVisible: true } defaultButton)
        {
            defaultButton.Focus();
        }
    }

    private void Complete(DialogButton button)
    {
        if (_result is not { } result)
        {
            return;
        }

        bool isChecked = button != DialogButton.Cancel && GetTemplateChild(CheckBoxPart) is ToggleButton { IsChecked: true };
        _result = null;

        // 先移除遮罩再讓網頁區換回即時內容，畫面上不會出現沒有遮罩的靜態畫面以外的中間狀態
        if (Overlay is { } overlay)
        {
            overlay.BeginAnimation(OpacityProperty, null);
            overlay.Visibility = Visibility.Collapsed;
        }

        _coverage?.Dispose();
        _coverage = null;
        if (GetTemplateChild(CheckBoxPart) is ToggleButton checkBox)
        {
            checkBox.IsChecked = false;
        }

        SetValue(IsOpenKey, false);
        SetValue(DialogKey, null);
        RestoreFocus();
        result.SetResult(new DialogOutcome(button, isChecked));
    }

    private void RestoreFocus()
    {
        IInputElement? target = _returnFocus;
        _returnFocus = null;
        if (target is UIElement { IsVisible: true, Focusable: true } element && PresentationSource.FromVisual(element) is not null)
        {
            element.Focus();
        }
    }

    private void OnButtonClick(object sender, RoutedEventArgs e)
    {
        if (!IsOpen || e.OriginalSource is not ButtonBase button)
        {
            return;
        }

        DialogButton? pressed = ReferenceEquals(button, Part(DialogButton.Primary)) ? DialogButton.Primary
            : ReferenceEquals(button, Part(DialogButton.Secondary)) ? DialogButton.Secondary
            : ReferenceEquals(button, Part(DialogButton.Cancel)) ? DialogButton.Cancel
            : null;
        if (pressed is { } choice)
        {
            e.Handled = true;
            Complete(choice);
        }
    }
}
