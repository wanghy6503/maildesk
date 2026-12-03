using System.ComponentModel;
using System.Windows;
using System.Windows.Automation.Peers;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Threading;
using MailDesk.Presentation.Accounts;

namespace MailDesk.Desktop.Accounts;

/// <summary>
/// 帳號新增精靈的檢視。資料與流程在 ViewModel；這裡提供密碼欄位（密碼留在 <see cref="PasswordBox"/> 中，只在新增時被讀取一次），
/// 並在步驟改變時把鍵盤焦點移到新步驟的第一個欄位：按下的按鈕在換步驟後會隱藏，焦點不能留在它上面。
/// </summary>
internal sealed partial class AccountWizardView : UserControl, IPasswordInput
{
    private AccountWizardViewModel? _wizard;

    public AccountWizardView()
    {
        InitializeComponent();
        DataContextChanged += OnDataContextChanged;
        IsVisibleChanged += (_, e) =>
        {
            if (e.NewValue is true)
            {
                Dispatcher.BeginInvoke(FocusCurrentStep, DispatcherPriority.Input);
            }
        };

        // 檢視只在精靈開啟期間存在；移除時清掉密碼欄位，不讓密碼留在記憶體中等待回收
        Unloaded += (_, _) =>
        {
            Password.Clear();
            Attach(null);
        };
    }

    public string ReadPassword() => Password.Password;

    private void OnDataContextChanged(object sender, DependencyPropertyChangedEventArgs e) => Attach(e.NewValue as AccountWizardViewModel);

    private void Attach(AccountWizardViewModel? wizard)
    {
        if (_wizard is not null)
        {
            _wizard.PropertyChanged -= OnWizardChanged;
            if (ReferenceEquals(_wizard.PasswordInput, this))
            {
                _wizard.PasswordInput = null;
            }
        }

        _wizard = wizard;
        if (wizard is not null)
        {
            wizard.PropertyChanged += OnWizardChanged;
            wizard.PasswordInput = this;
            wizard.HasPassword = HasPasswordText();
        }
    }

    private void OnPasswordChanged(object sender, RoutedEventArgs e)
    {
        if (_wizard is not null)
        {
            _wizard.HasPassword = HasPasswordText();
        }
    }

    private void OnWizardChanged(object? sender, PropertyChangedEventArgs e)
    {
        switch (e.PropertyName)
        {
            case nameof(AccountWizardViewModel.Step):
                Dispatcher.BeginInvoke(FocusCurrentStep, DispatcherPriority.Input);
                Dispatcher.BeginInvoke(() => Announce(StepTitle), DispatcherPriority.Background);
                break;
            case nameof(AccountWizardViewModel.ErrorText) when _wizard?.ErrorText is not null:
                Dispatcher.BeginInvoke(() => Announce(ErrorNotice), DispatcherPriority.Background);
                break;
        }
    }

    /// <summary>請輔助技術朗讀新的步驟或錯誤；沒有輔助技術連線時不會建立任何東西。</summary>
    private static void Announce(UIElement element)
    {
        if (element.IsVisible && AutomationPeer.ListenerExists(AutomationEvents.LiveRegionChanged))
        {
            UIElementAutomationPeer.CreatePeerForElement(element)?.RaiseAutomationEvent(AutomationEvents.LiveRegionChanged);
        }
    }

    /// <summary>密碼欄位是否有內容；只看長度，不把密碼轉成字串。</summary>
    private bool HasPasswordText()
    {
        using System.Security.SecureString password = Password.SecurePassword;
        return password.Length > 0;
    }

    /// <summary>焦點移到目前步驟中第一個可以取得焦點的元素；步驟中沒有時移到按鈕列的第一個按鈕。</summary>
    private void FocusCurrentStep()
    {
        if (!IsVisible || IsKeyboardFocusWithin && Keyboard.FocusedElement is UIElement { IsVisible: true } current && current is not Button)
        {
            return;
        }

        GroupBox? step = Descendants<GroupBox>(this).FirstOrDefault(group => group.IsVisible && AutomationIdOf(group).StartsWith("MailDesk.AccountWizard.Step.", StringComparison.Ordinal));
        if (step is not null && step.MoveFocus(new TraversalRequest(FocusNavigationDirection.First)))
        {
            return;
        }

        MoveFocus(new TraversalRequest(FocusNavigationDirection.First));
    }

    private static string AutomationIdOf(DependencyObject element) => System.Windows.Automation.AutomationProperties.GetAutomationId(element) ?? string.Empty;

    private static IEnumerable<T> Descendants<T>(DependencyObject root)
        where T : DependencyObject
    {
        for (int i = 0; i < VisualTreeHelper.GetChildrenCount(root); i++)
        {
            DependencyObject child = VisualTreeHelper.GetChild(root, i);
            if (child is T match)
            {
                yield return match;
            }

            foreach (T found in Descendants<T>(child))
            {
                yield return found;
            }
        }
    }
}
