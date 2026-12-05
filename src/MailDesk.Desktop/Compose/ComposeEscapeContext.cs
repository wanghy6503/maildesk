using MailDesk.Presentation.Commands;

namespace MailDesk.Desktop.Compose;

/// <summary>
/// 主視窗的 Esc 與返回加上撰寫檢視：撰寫檢視的彈出層（自動完成清單、連結的飛出視窗）是最上層的彈出層；
/// 作用中的視窗是獨立撰寫視窗時（例如焦點在它的編輯器中按 Esc），主視窗的其他 Esc 動作都不執行。
/// </summary>
internal sealed class ComposeEscapeContext(IEscapeContext main, ComposeShell compose) : IEscapeContext
{
    private bool InComposeWindow => compose.IsComposeWindowActive;

    public bool HasOpenPopup => compose.HasOpenPopup || (!InComposeWindow && main.HasOpenPopup);

    public bool HasModalOverlay => !InComposeWindow && main.HasModalOverlay;

    public SearchBoxState SearchBox => InComposeWindow ? SearchBoxState.NotFocused : main.SearchBox;

    public bool FocusedControlHasTransientState => !InComposeWindow && main.FocusedControlHasTransientState;

    public int SelectionCount => InComposeWindow ? 0 : main.SelectionCount;

    public bool IsSearchResult => !InComposeWindow && main.IsSearchResult;

    public bool IsReadingViewInListPosition => !InComposeWindow && main.IsReadingViewInListPosition;

    public void CloseTopmostPopup()
    {
        if (compose.HasOpenPopup)
        {
            compose.CloseTopmostPopup();
            return;
        }

        main.CloseTopmostPopup();
    }

    public void CancelModalOverlay() => main.CancelModalOverlay();

    public void ClearSearchText() => main.ClearSearchText();

    public void ReturnFocusToContentRegion() => main.ReturnFocusToContentRegion();

    public void CancelTransientState() => main.CancelTransientState();

    public void CollapseSelection() => main.CollapseSelection();

    public void LeaveSearch() => main.LeaveSearch();

    public void ReturnToList() => main.ReturnToList();
}
