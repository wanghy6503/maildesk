using System.Windows;
using System.Windows.Controls;
using MailDesk.Presentation.Ai;

namespace MailDesk.Desktop.Ai;

/// <summary>
/// 「供應者與模型」分頁的檢視。資料與流程在 ViewModel；這裡把密碼欄接到供應者的編輯器：金鑰留在 <see cref="PasswordBox"/> 中，
/// 只在保存的當下被讀取一次，編輯器只知道欄位「有沒有文字」。換到另一個供應者或檢視卸載時清除欄位。
/// </summary>
internal sealed partial class AiProvidersPageView : UserControl, IAiKeyInput
{
    private AiProviderEditorViewModel? _editor;

    public AiProvidersPageView()
    {
        InitializeComponent();

        // 檢視只在分頁顯示期間存在；移除時清掉密碼欄位，不讓金鑰留在記憶體中等待回收
        Unloaded += (_, _) => Attach(null);
    }

    public string ReadKey() => KeyBox.Password;

    public void Clear() => KeyBox.Clear();

    private void OnProviderEditorChanged(object sender, DependencyPropertyChangedEventArgs e) => Attach(e.NewValue as AiProviderEditorViewModel);

    private void Attach(AiProviderEditorViewModel? editor)
    {
        KeyBox.Clear();
        if (_editor is not null && ReferenceEquals(_editor.KeyInput, this))
        {
            _editor.KeyInput = null;
            _editor.HasKeyText = false;
        }

        _editor = editor;
        if (editor is not null)
        {
            editor.KeyInput = this;
            editor.HasKeyText = false;
        }
    }

    private void OnKeyChanged(object sender, RoutedEventArgs e)
    {
        if (_editor is not null)
        {
            _editor.HasKeyText = KeyBox.Password.Trim().Length > 0;
        }
    }
}
