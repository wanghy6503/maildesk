using System.Windows;
using System.Windows.Automation;
using System.Windows.Automation.Peers;
using System.Windows.Automation.Provider;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Input;
using System.Windows.Media;

namespace MailDesk.DesignSystem.Mail;

public enum RecipientProblem
{
    None,
    Invalid,
    Duplicate,

    /// <summary>格式合法，但本機部分有非 ASCII 字元，不支援寄出；外觀與無效相同，輔助名稱說明原因。</summary>
    Unsupported,
}

/// <summary>
/// 單一收件者標記：顯示名稱（沒有名稱時顯示地址），完整地址在工具提示與輔助名稱。
/// 選取與移除由收件者編輯器管理：標記只顯示 <see cref="IsSelected"/>，並在關閉按鈕被點擊或取得焦點時按下
/// Delete、Backspace 時發出 <see cref="RemoveRequestedEvent"/>；雙擊或輔助技術的叫用發出 <see cref="EditRequestedEvent"/>。
/// 輔助技術看到的移除是標記內的「移除」按鈕（叫用即移除）。
/// </summary>
public sealed class RecipientChip : Control
{
    public static readonly DependencyProperty DisplayNameProperty = DependencyProperty.Register(
        nameof(DisplayName), typeof(string), typeof(RecipientChip), new PropertyMetadata(null, OnTextChanged));

    public static readonly DependencyProperty AddressProperty = DependencyProperty.Register(
        nameof(Address), typeof(string), typeof(RecipientChip), new PropertyMetadata(null, OnTextChanged));

    public static readonly DependencyProperty IsSelectedProperty = DependencyProperty.Register(
        nameof(IsSelected), typeof(bool), typeof(RecipientChip), new PropertyMetadata(false));

    public static readonly DependencyProperty ProblemProperty = DependencyProperty.Register(
        nameof(Problem), typeof(RecipientProblem), typeof(RecipientChip), new PropertyMetadata(RecipientProblem.None));

    private static readonly DependencyPropertyKey ShownTextKey = DependencyProperty.RegisterReadOnly(
        nameof(ShownText), typeof(string), typeof(RecipientChip), new PropertyMetadata(string.Empty));

    public static readonly DependencyProperty ShownTextProperty = ShownTextKey.DependencyProperty;

    public static readonly RoutedEvent RemoveRequestedEvent = EventManager.RegisterRoutedEvent(
        nameof(RemoveRequested), RoutingStrategy.Bubble, typeof(RoutedEventHandler), typeof(RecipientChip));

    /// <summary>要求編輯這個標記：雙擊，或輔助技術的叫用。</summary>
    public static readonly RoutedEvent EditRequestedEvent = EventManager.RegisterRoutedEvent(
        nameof(EditRequested), RoutingStrategy.Bubble, typeof(RoutedEventHandler), typeof(RecipientChip));

    private const string RemoveButton = "PART_Remove";

    public RecipientChip()
    {
        AddHandler(ButtonBase.ClickEvent, new RoutedEventHandler(OnButtonClick));
        AddHandler(MouseDoubleClickEvent, new MouseButtonEventHandler(OnDoubleClick));
    }

    public event RoutedEventHandler RemoveRequested { add => AddHandler(RemoveRequestedEvent, value); remove => RemoveHandler(RemoveRequestedEvent, value); }

    public event RoutedEventHandler EditRequested { add => AddHandler(EditRequestedEvent, value); remove => RemoveHandler(EditRequestedEvent, value); }

    public string? DisplayName { get => (string?)GetValue(DisplayNameProperty); set => SetValue(DisplayNameProperty, value); }

    public string? Address { get => (string?)GetValue(AddressProperty); set => SetValue(AddressProperty, value); }

    public bool IsSelected { get => (bool)GetValue(IsSelectedProperty); set => SetValue(IsSelectedProperty, value); }

    public RecipientProblem Problem { get => (RecipientProblem)GetValue(ProblemProperty); set => SetValue(ProblemProperty, value); }

    /// <summary>標記上顯示的文字：名稱，沒有名稱時是地址。</summary>
    public string ShownText => (string)GetValue(ShownTextProperty);

    protected override void OnKeyDown(KeyEventArgs e)
    {
        base.OnKeyDown(e);
        if (!e.Handled && e.Key is Key.Delete or Key.Back)
        {
            e.Handled = true;
            RaiseEvent(new RoutedEventArgs(RemoveRequestedEvent, this));
        }
    }


    protected override AutomationPeer OnCreateAutomationPeer() => new RecipientChipAutomationPeer(this);

    private static void OnTextChanged(DependencyObject d, DependencyPropertyChangedEventArgs e)
    {
        var chip = (RecipientChip)d;
        d.SetValue(ShownTextKey, string.IsNullOrWhiteSpace(chip.DisplayName) ? chip.Address ?? string.Empty : chip.DisplayName);
    }

    private void OnDoubleClick(object sender, MouseButtonEventArgs e)
    {
        // 雙擊移除按鈕不算編輯
        if (!e.Handled && e.ChangedButton == MouseButton.Left && !IsOnRemoveButton(e.OriginalSource))
        {
            e.Handled = true;
            RaiseEvent(new RoutedEventArgs(EditRequestedEvent, this));
        }
    }

    private bool IsOnRemoveButton(object source) =>
        GetTemplateChild(RemoveButton) is Visual remove && source is Visual visual && (ReferenceEquals(visual, remove) || visual.IsDescendantOf(remove));

    private void OnButtonClick(object sender, RoutedEventArgs e)
    {
        if (e.OriginalSource is FrameworkElement { Name: RemoveButton })
        {
            e.Handled = true;
            RaiseEvent(new RoutedEventArgs(RemoveRequestedEvent, this));
        }
    }

    private sealed class RecipientChipAutomationPeer(RecipientChip owner) : FrameworkElementAutomationPeer(owner), ISelectionItemProvider, IInvokeProvider
    {
        private RecipientChip Chip => (RecipientChip)Owner;

        bool ISelectionItemProvider.IsSelected => Chip.IsSelected;

        IRawElementProviderSimple? ISelectionItemProvider.SelectionContainer => null;

        public override object? GetPattern(PatternInterface patternInterface) =>
            patternInterface is PatternInterface.SelectionItem or PatternInterface.Invoke ? this : base.GetPattern(patternInterface);

        // 叫用標記就是編輯它，與雙擊相同
        void IInvokeProvider.Invoke()
        {
            if (!IsEnabled())
            {
                throw new ElementNotEnabledException();
            }

            Chip.RaiseEvent(new RoutedEventArgs(EditRequestedEvent, Chip));
        }

        // 選取由收件者編輯器以鍵盤與滑鼠管理，標記本身不提供改變選取的操作
        void ISelectionItemProvider.AddToSelection() => throw new InvalidOperationException("The recipient editor manages selection.");

        void ISelectionItemProvider.RemoveFromSelection() => throw new InvalidOperationException("The recipient editor manages selection.");

        void ISelectionItemProvider.Select() => throw new InvalidOperationException("The recipient editor manages selection.");

        protected override AutomationControlType GetAutomationControlTypeCore() => AutomationControlType.ListItem;

        protected override string GetClassNameCore() => nameof(RecipientChip);

        protected override string GetNameCore() => MailStrings.Join(
        [
            Chip.DisplayName,
            Chip.Address,
            Chip.Problem switch
            {
                RecipientProblem.Invalid => MailStrings.Get("RecipientInvalid"),
                RecipientProblem.Duplicate => MailStrings.Get("RecipientDuplicate"),
                RecipientProblem.Unsupported => RecipientInputStrings.Get("Unsupported"),
                _ => null,
            },
        ]);
    }
}
