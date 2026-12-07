using System.Windows.Controls;
using System.Windows.Input;
using MailDesk.Desktop.Input;
using MailDesk.Presentation.Commands;
using MailDesk.Presentation.Settings.Pages;

namespace MailDesk.Desktop.SettingsCenter;

/// <summary>
/// 設定中心「快捷鍵」頁的檢視。有命令在錄製時，下一個按鍵（修飾鍵本身除外）交給頁面成為那個命令的按鍵；
/// 只按 Esc 取消錄製。錄製中的按鍵不再由其他控制項或視窗處理。
/// </summary>
internal sealed partial class ShortcutsPageView : UserControl
{
    public ShortcutsPageView()
    {
        InitializeComponent();
        PreviewKeyDown += OnPreviewKeyDown;
    }

    private void OnPreviewKeyDown(object sender, KeyEventArgs e)
    {
        if (DataContext is not ShortcutsPage { RecordingRow: not null } page)
        {
            return;
        }

        e.Handled = true;

        // 按住按鍵的自動重複不算：按住 Enter 啟動錄製之後，重複的 Enter 不會成為錄製的按鍵
        if (e.IsRepeat)
        {
            return;
        }

        Key key = KeyChordConverter.ActualKey(e);
        if (key == Key.Escape && Keyboard.Modifiers == ModifierKeys.None)
        {
            page.CancelRecording();
            return;
        }

        // 只按下修飾鍵時繼續等待組合的按鍵
        if (KeyChordConverter.ToChord(key, Keyboard.Modifiers) is { } chord)
        {
            page.CompleteRecording(new Shortcut(chord));
        }
    }
}
