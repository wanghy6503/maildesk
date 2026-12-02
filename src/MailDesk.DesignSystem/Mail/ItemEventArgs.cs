using System.Windows;

namespace MailDesk.DesignSystem.Mail;

/// <summary>與呼叫端提供的某一個項目有關的通知，例如要移除的搜尋條件或選擇的建議。</summary>
public sealed class ItemEventArgs(RoutedEvent routedEvent, object item) : RoutedEventArgs(routedEvent)
{
    public object Item { get; } = item;

    protected override void InvokeEventHandler(Delegate genericHandler, object genericTarget) =>
        ((EventHandler<ItemEventArgs>)genericHandler)(genericTarget, this);
}
