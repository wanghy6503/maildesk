using System.Windows;
using System.Windows.Automation.Peers;
using System.Windows.Automation.Provider;
using System.Windows.Controls;
using System.Windows.Input;
using MailDesk.Presentation.CommandPalette;

namespace MailDesk.Desktop.CommandPalette;

/// <summary>
/// 命令面板的清單。清單項目的預設名稱是整個資料物件的文字，對使用者沒有意義，
/// 因此每個項目以命令的標題（連同快捷鍵）命名，不可用的原因放在說明中。
/// 滑鼠單擊即執行，輔助技術也可以直接叫用項目，不必先選取再按 Enter。
/// </summary>
internal sealed class CommandPaletteList : ListBox
{
    protected override AutomationPeer OnCreateAutomationPeer() => new ListAutomationPeer(this);

    protected override void OnPreviewMouseLeftButtonUp(MouseButtonEventArgs e)
    {
        ArgumentNullException.ThrowIfNull(e);
        base.OnPreviewMouseLeftButtonUp(e);
        if (ItemAt(e.OriginalSource) is { } item && Execute(item))
        {
            e.Handled = true;
        }
    }

    /// <summary>執行一個命令；不可用的命令不會被執行，面板維持開啟。</summary>
    private bool Execute(CommandPaletteItem item) =>
        DataContext is CommandPaletteViewModel palette && palette.Execute(item);

    private CommandPaletteItem? ItemAt(object source) =>
        source is DependencyObject element && ContainerFromElement(element) is ListBoxItem container
            ? container.DataContext as CommandPaletteItem
            : null;

    private sealed class ListAutomationPeer(CommandPaletteList owner) : ListBoxAutomationPeer(owner)
    {
        protected override ItemAutomationPeer CreateItemAutomationPeer(object item) => new CommandItemAutomationPeer(item, this);
    }

    private sealed class CommandItemAutomationPeer(object item, SelectorAutomationPeer owner)
        : ListBoxItemAutomationPeer(item, owner), IInvokeProvider
    {
        private CommandPaletteItem? Command => Item as CommandPaletteItem;

        public override object? GetPattern(PatternInterface patternInterface) =>
            patternInterface is PatternInterface.Invoke ? this : base.GetPattern(patternInterface);

        void IInvokeProvider.Invoke()
        {
            if (Command is { } command && ItemsControlAutomationPeer.Owner is CommandPaletteList list)
            {
                list.Execute(command);
            }
        }

        protected override string GetNameCore() => Command?.AutomationName ?? base.GetNameCore();

        protected override string GetHelpTextCore() => Command?.UnavailableReason ?? base.GetHelpTextCore();

        protected override bool IsEnabledCore() => Command?.IsAvailable ?? base.IsEnabledCore();
    }
}
