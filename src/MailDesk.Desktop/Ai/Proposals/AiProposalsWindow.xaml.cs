using MailDesk.Presentation.Ai.Proposals;

namespace MailDesk.Desktop.Ai.Proposals;

/// <summary>AI 提案清單視窗。關閉時釋放呈現模型（停止訂閱提案的改變）。</summary>
internal sealed partial class AiProposalsWindow
{
    private readonly AiProposalListViewModel _list;

    /// <param name="list">清單的呈現模型；視窗關閉時釋放。</param>
    public AiProposalsWindow(AiProposalListViewModel list)
    {
        ArgumentNullException.ThrowIfNull(list);
        _list = list;
        InitializeComponent();
        DataContext = list;
    }

    protected override void OnClosed(EventArgs e)
    {
        base.OnClosed(e);
        _list.Dispose();
    }
}
