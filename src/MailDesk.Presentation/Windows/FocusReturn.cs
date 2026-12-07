namespace MailDesk.Presentation.Windows;

/// <summary>關閉一個獨立視窗之後要啟用的視窗。</summary>
public enum FocusReturnTarget
{
    /// <summary>不啟用任何視窗，交給作業系統。</summary>
    None,

    /// <summary>啟用開啟這個視窗的視窗。</summary>
    Opener,

    /// <summary>啟用主視窗。</summary>
    MainWindow,
}

/// <summary>關閉獨立視窗時焦點回到哪裡的規則。</summary>
public static class FocusReturn
{
    /// <summary>
    /// 開啟它的視窗仍然開著而且看得到時啟用它；否則主視窗看得到時啟用主視窗；否則不啟用任何視窗。
    /// 「看得到」是還沒有關閉、沒有隱藏（例如縮到系統匣）也沒有最小化：隱藏或最小化的視窗不會因為焦點返回而出現。
    /// 關閉的視窗本來就不是作用中的視窗時（例如從工作列關閉背景中的視窗），使用者正在別的視窗工作，不搬動焦點。
    /// </summary>
    /// <param name="closedWindowWasActive">關閉的視窗在關閉當時是否為作用中的視窗。</param>
    /// <param name="openerShown">開啟它的視窗仍然開著而且看得到。開啟它的就是主視窗時與 <paramref name="mainWindowShown"/> 相同。</param>
    /// <param name="mainWindowShown">主視窗看得到。</param>
    public static FocusReturnTarget Choose(bool closedWindowWasActive, bool openerShown, bool mainWindowShown)
    {
        if (!closedWindowWasActive)
        {
            return FocusReturnTarget.None;
        }

        if (openerShown)
        {
            return FocusReturnTarget.Opener;
        }

        return mainWindowShown ? FocusReturnTarget.MainWindow : FocusReturnTarget.None;
    }
}
