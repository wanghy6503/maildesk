using System.Windows;
using System.Windows.Input;
using MailDesk.Presentation.Commands;

namespace MailDesk.Desktop.Input;

/// <summary>
/// 在視窗的 <see cref="UIElement.PreviewKeyDown"/> 把按鍵交給命令系統解析。命令的綁定因此優先於焦點所在的控制項；
/// 命令系統沒有處理的按鍵照常交給控制項。
/// </summary>
internal static class ShortcutRouter
{
    /// <param name="window">要接收按鍵的視窗。</param>
    /// <param name="resolver">命令系統的按鍵解析器。</param>
    /// <param name="isModalOverlayOpen">目前是否有強制回應的覆蓋介面開啟中；開啟期間工作區的命令不解析。</param>
    /// <param name="showUnavailableReason">以快捷鍵觸發不可用的命令時，以短暫通知顯示原因。</param>
    public static void Attach(Window window, ShortcutResolver resolver, Func<bool> isModalOverlayOpen, Action<string> showUnavailableReason)
    {
        window.PreviewKeyDown += (_, e) =>
        {
            bool composing = e.Key == Key.ImeProcessed;
            KeyChord? chord = KeyChordConverter.ToChord(KeyChordConverter.ActualKey(e), e.KeyboardDevice.Modifiers);

            // 單獨按下的修飾鍵不是一次按鍵，不能取消等待中的序列（例如 G 之後按住 Shift）
            if (chord is null && !composing)
            {
                return;
            }

            DependencyObject? focused = Keyboard.FocusedElement as DependencyObject;
            KeyResolution resolution = resolver.Resolve(new KeyInput(
                chord ?? default,
                focused is null ? CommandScope.Window : KeyboardScope.GetScope(focused),
                KeyboardScope.IsTextInput(focused),
                composing,
                isModalOverlayOpen()));

            if (resolution.Kind == KeyResolutionKind.Unavailable)
            {
                showUnavailableReason(resolution.Reason!);
            }

            if (resolution.IsHandled)
            {
                e.Handled = true;
            }
        };
    }
}
