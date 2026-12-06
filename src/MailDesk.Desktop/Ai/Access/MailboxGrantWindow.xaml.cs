using System.Windows;
using MailDesk.Presentation.Ai.Access;

namespace MailDesk.Desktop.Ai.Access;

/// <summary>信箱存取授權的對話框。「儲存」成功才關閉並傳回 <see langword="true"/>；失敗時留在對話框，由編輯器說明原因。</summary>
internal sealed partial class MailboxGrantWindow
{
    private readonly MailboxGrantEditorViewModel _editor;

    /// <param name="editor">已讀取完成的編輯器。</param>
    public MailboxGrantWindow(MailboxGrantEditorViewModel editor)
    {
        ArgumentNullException.ThrowIfNull(editor);
        _editor = editor;
        InitializeComponent();
        DataContext = editor;
    }

    private void OnSaveClick(object sender, RoutedEventArgs e)
    {
        if (_editor.Save())
        {
            DialogResult = true;
        }
    }
}
