namespace MailDesk.Presentation.Commands;

/// <summary>標題列搜尋框的狀態。</summary>
public enum SearchBoxState
{
    NotFocused,
    FocusedWithText,
    FocusedEmpty,
}

/// <summary>一次 Esc 或返回實際做了哪一件事。</summary>
public enum EscapeStep
{
    None,
    ClosePopup,
    CancelOverlay,
    ClearSearchText,
    ReturnFocusToContentRegion,
    CancelTransientState,
    CollapseSelection,
    LeaveSearch,
    ReturnToList,
}

/// <summary>Esc 與返回需要的工作區狀態與動作，由外殼提供。每個動作只處理一層，不連帶處理其他狀態。</summary>
public interface IEscapeContext
{
    /// <summary>有開啟的彈出層：選單、飛出視窗、自動完成清單、工具提示。</summary>
    bool HasOpenPopup { get; }

    void CloseTopmostPopup();

    /// <summary>有強制回應的覆蓋介面：對話框、命令面板、快捷鍵速查。</summary>
    bool HasModalOverlay { get; }

    void CancelModalOverlay();

    SearchBoxState SearchBox { get; }

    void ClearSearchText();

    /// <summary>把焦點移到最近一次擁有焦點的內容區域。</summary>
    void ReturnFocusToContentRegion();

    /// <summary>焦點所在的控制項有暫時狀態，例如行內重新命名或拖曳中。</summary>
    bool FocusedControlHasTransientState { get; }

    void CancelTransientState();

    /// <summary>目前檢視的選取數量。</summary>
    int SelectionCount { get; }

    /// <summary>收合為只選取前導項目；前導項目不存在時清空。</summary>
    void CollapseSelection();

    bool IsSearchResult { get; }

    /// <summary>回到搜尋之前的檢視，還原當時的選取、前導項目、捲動位置與焦點。</summary>
    void LeaveSearch();

    /// <summary>閱讀檢視佔據清單的位置。</summary>
    bool IsReadingViewInListPosition { get; }

    /// <summary>返回清單，清單的選取、前導項目與捲動位置和離開時相同，焦點回到清單。</summary>
    void ReturnToList();
}

/// <summary>
/// Esc 一次只處理第一個成立的項目，其餘留給下一次按鍵，使用者連按 Esc 會一層一層退出。
/// 輸入法組字時的 Esc 在按鍵解析時就交給輸入法，不會到這裡。
/// </summary>
public static class EscapeHandling
{
    public static EscapeStep Escape(IEscapeContext context)
    {
        ArgumentNullException.ThrowIfNull(context);
        if (context.HasOpenPopup)
        {
            context.CloseTopmostPopup();
            return EscapeStep.ClosePopup;
        }

        if (context.HasModalOverlay)
        {
            context.CancelModalOverlay();
            return EscapeStep.CancelOverlay;
        }

        // 搜尋框的第一次 Esc 清除文字，文字已經是空的時候焦點回到最近的內容區域
        switch (context.SearchBox)
        {
            case SearchBoxState.FocusedWithText:
                context.ClearSearchText();
                return EscapeStep.ClearSearchText;
            case SearchBoxState.FocusedEmpty:
                context.ReturnFocusToContentRegion();
                return EscapeStep.ReturnFocusToContentRegion;
        }

        if (context.FocusedControlHasTransientState)
        {
            context.CancelTransientState();
            return EscapeStep.CancelTransientState;
        }

        if (context.SelectionCount > 1)
        {
            context.CollapseSelection();
            return EscapeStep.CollapseSelection;
        }

        return Back(context);
    }

    /// <summary>
    /// 返回只處理佔據清單位置的閱讀檢視與搜尋結果，後進入的先退出：
    /// 從搜尋結果開啟的閱讀檢視先回到搜尋結果，再按一次才離開搜尋。
    /// </summary>
    public static EscapeStep Back(IEscapeContext context)
    {
        ArgumentNullException.ThrowIfNull(context);
        if (context.IsReadingViewInListPosition)
        {
            context.ReturnToList();
            return EscapeStep.ReturnToList;
        }

        if (context.IsSearchResult)
        {
            context.LeaveSearch();
            return EscapeStep.LeaveSearch;
        }

        return EscapeStep.None;
    }

    /// <summary>把 <c>workspace.escape</c> 與 <c>workspace.back</c> 綁定到這裡的邏輯。</summary>
    public static void Bind(CommandRegistry registry, IEscapeContext context)
    {
        ArgumentNullException.ThrowIfNull(registry);
        registry.Bind(CommandIds.Escape, _ => Escape(context));
        registry.Bind(CommandIds.Back, _ => Back(context));
    }
}
