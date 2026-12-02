using System.Windows;
using System.Windows.Automation.Peers;
using System.Windows.Controls;
using System.Windows.Input;

namespace MailDesk.DesignSystem.Mail;

/// <summary>
/// 多選時命令列上作用於選取的命令。項目是 <see cref="CommandItem"/>；整列只佔一個 Tab 鍵停駐點，以左右方向鍵在其中移動。
/// 輔助名稱由呼叫端以 <c>AutomationProperties.Name</c> 提供。
/// </summary>
public sealed class BatchCommandBar : ItemsControl
{
    protected override AutomationPeer OnCreateAutomationPeer() =>
        new NamedAutomationPeer(this, AutomationControlType.ToolBar, () => null);
}

/// <summary>
/// 多選時閱讀窗格顯示的批次面板：選取的數量、來源帳號數與範圍說明、命令按鈕與取消選取。文字都由呼叫端提供。
/// </summary>
public sealed class BatchPanel : Control
{
    /// <summary>選取的數量，例如「已選取 3 個討論串」。</summary>
    public static readonly DependencyProperty HeadingProperty = DependencyProperty.Register(
        nameof(Heading), typeof(string), typeof(BatchPanel), new PropertyMetadata(null));

    /// <summary>來源帳號數，例如「來自 2 個帳號」。</summary>
    public static readonly DependencyProperty AccountSummaryProperty = DependencyProperty.Register(
        nameof(AccountSummary), typeof(string), typeof(BatchPanel), new PropertyMetadata(null));

    /// <summary>範圍說明，例如「已選取已載入的 50 個討論串」。</summary>
    public static readonly DependencyProperty ScopeDescriptionProperty = DependencyProperty.Register(
        nameof(ScopeDescription), typeof(string), typeof(BatchPanel), new PropertyMetadata(null));

    /// <summary>命令；項目的 <see cref="CommandItem.Detail"/> 顯示在按鈕旁，說明會處理與略過的數量。</summary>
    public static readonly DependencyProperty CommandsProperty = DependencyProperty.Register(
        nameof(Commands), typeof(IEnumerable<CommandItem>), typeof(BatchPanel), new PropertyMetadata(null));

    public static readonly DependencyProperty ClearSelectionCommandProperty = DependencyProperty.Register(
        nameof(ClearSelectionCommand), typeof(ICommand), typeof(BatchPanel), new PropertyMetadata(null));

    public string? Heading { get => (string?)GetValue(HeadingProperty); set => SetValue(HeadingProperty, value); }

    public string? AccountSummary { get => (string?)GetValue(AccountSummaryProperty); set => SetValue(AccountSummaryProperty, value); }

    public string? ScopeDescription { get => (string?)GetValue(ScopeDescriptionProperty); set => SetValue(ScopeDescriptionProperty, value); }

    public IEnumerable<CommandItem>? Commands { get => (IEnumerable<CommandItem>?)GetValue(CommandsProperty); set => SetValue(CommandsProperty, value); }

    public ICommand? ClearSelectionCommand { get => (ICommand?)GetValue(ClearSelectionCommandProperty); set => SetValue(ClearSelectionCommandProperty, value); }

    protected override AutomationPeer OnCreateAutomationPeer() => new NamedAutomationPeer(this, AutomationControlType.Group, () => Heading);
}
