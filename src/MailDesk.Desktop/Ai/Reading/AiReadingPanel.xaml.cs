using System.Windows.Controls;
using System.Windows.Input;

namespace MailDesk.Desktop.Ai.Reading;

/// <summary>閱讀助手的側邊面板。資料內容是 <see cref="Presentation.Ai.Reading.AiReadingAssistantViewModel"/>。</summary>
internal sealed partial class AiReadingPanel : UserControl
{
    public AiReadingPanel()
    {
        InitializeComponent();
    }

    /// <summary>面板中有展開的下拉清單：這時的 Esc 先收起它（彈出層），不關閉面板。</summary>
    public bool HasOpenDropDown => DropDowns().Any(choice => choice.IsDropDownOpen);

    /// <summary>收起展開的下拉清單。</summary>
    public void CloseDropDowns()
    {
        foreach (ComboBox choice in DropDowns())
        {
            choice.IsDropDownOpen = false;
        }
    }

    /// <summary>把焦點移到面板的第一個可以取得焦點的元素；沒有時傳回 <see langword="false"/>。</summary>
    public bool FocusFirst() => MoveFocus(new TraversalRequest(FocusNavigationDirection.First));

    private IEnumerable<ComboBox> DropDowns() => [ScopeChoice, ActionChoice, LanguageChoice, ModelChoice];
}
