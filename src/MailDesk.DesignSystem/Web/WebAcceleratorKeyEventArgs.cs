using System.Windows.Input;

namespace MailDesk.DesignSystem.Web;

/// <summary>焦點在網頁內容中時按下的加速鍵：帶 Ctrl 或 Alt 的組合、功能鍵、Esc 等瀏覽器會先交給主機的按鍵。</summary>
public sealed class WebAcceleratorKeyEventArgs(Key key, ModifierKeys modifiers) : EventArgs
{
    public Key Key { get; } = key;

    /// <summary>按下時鍵盤上的修飾鍵，取自系統目前的按鍵狀態。</summary>
    public ModifierKeys Modifiers { get; } = modifiers;

    /// <summary>設為 <see langword="true"/> 時，網頁內容收不到這個按鍵，瀏覽器也不執行它對這個按鍵的預設行為。</summary>
    public bool Handled { get; set; }
}
