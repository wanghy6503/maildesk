using System.Windows.Controls;

namespace MailDesk.Desktop.Ai.Proposals;

/// <summary>提案卡片（資料內容是提案卡片的呈現模型）；助手的對話與提案清單共用。所有行為都在呈現模型中。</summary>
internal sealed partial class AiProposalCard : UserControl
{
    public AiProposalCard() => InitializeComponent();
}
