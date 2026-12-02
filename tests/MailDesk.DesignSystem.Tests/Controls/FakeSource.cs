using System.Windows;
using System.Windows.Input;
using System.Windows.Media;

namespace MailDesk.DesignSystem.Tests.Controls;

/// <summary>測試中模擬按鍵事件所需的輸入來源；不對應任何視窗，也不送出真正的輸入。</summary>
internal sealed class FakeSource : PresentationSource
{
    public override Visual? RootVisual { get; set; }

    public override bool IsDisposed => false;

    protected override CompositionTarget? GetCompositionTargetCore() => null;

    /// <summary>對元素引發一次按下按鍵的事件，回傳事件是否被處理。</summary>
    public static bool Press(UIElement element, Key key)
    {
        var args = new KeyEventArgs(Keyboard.PrimaryDevice, new FakeSource(), 0, key) { RoutedEvent = Keyboard.KeyDownEvent };
        element.RaiseEvent(args);
        return args.Handled;
    }
}
