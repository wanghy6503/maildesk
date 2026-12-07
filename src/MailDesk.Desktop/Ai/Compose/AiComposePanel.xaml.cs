using System.Windows.Controls;
using System.Windows.Threading;
using MailDesk.Presentation.Ai.Compose;

namespace MailDesk.Desktop.Ai.Compose;

/// <summary>
/// 撰寫區側邊的 AI 撰寫助手面板：繫結到 <see cref="AiComposeAssistantViewModel"/>，起草時把焦點放在指示。
/// </summary>
/// <remarks>以 <see cref="Attach"/> 接上撰寫助手，從版面移除時呼叫 <see cref="Release"/>。只能在介面執行緒上使用。</remarks>
internal sealed partial class AiComposePanel : UserControl
{
    private AiComposeAssistantViewModel? _assistant;

    public AiComposePanel()
    {
        InitializeComponent();
    }

    /// <summary>接上撰寫助手（資料內容）。</summary>
    public void Attach(AiComposeAssistantViewModel assistant)
    {
        ArgumentNullException.ThrowIfNull(assistant);
        Release();
        _assistant = assistant;
        DataContext = assistant;
        assistant.FocusRequested += OnFocusRequested;
    }

    /// <summary>取消訂閱；撰寫助手的生命週期由撰寫檢視管理。</summary>
    public void Release()
    {
        if (_assistant is { } assistant)
        {
            assistant.FocusRequested -= OnFocusRequested;
        }

        _assistant = null;
        DataContext = null;
    }

    // 面板可能剛顯示，等版面更新後再移動焦點
    private void OnFocusRequested(object? sender, EventArgs e) =>
        Dispatcher.BeginInvoke(DispatcherPriority.Loaded, () => InstructionBox.Focus());
}
