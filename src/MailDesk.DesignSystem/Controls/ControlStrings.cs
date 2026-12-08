using System.Globalization;
using System.Resources;

namespace MailDesk.DesignSystem.Controls;

/// <summary>
/// 基礎控制項本身固有的文字：沒有呼叫端可以提供的輔助名稱與狀態說明（例如文字框裡的清除按鈕）。
/// 樣式以 <c>x:Static</c> 取用；語言由目前的介面文化決定。
/// </summary>
public static class ControlStrings
{
    private static readonly ResourceManager Resources = new(typeof(ControlStrings).FullName!, typeof(ControlStrings).Assembly);

    /// <summary>文字框內清除按鈕的輔助名稱。</summary>
    public static string Clear => Get(nameof(Clear));

    /// <summary>日期選擇器中開啟月曆的按鈕的輔助名稱。</summary>
    public static string ChooseDate => Get(nameof(ChooseDate));

    /// <summary>密碼框內顯示密碼按鈕的輔助名稱。</summary>
    public static string RevealPassword => Get(nameof(RevealPassword));

    /// <summary>分割按鈕右側展開選單的部分的輔助名稱。</summary>
    public static string MoreOptions => Get(nameof(MoreOptions));

    /// <summary>忙碌中的按鈕回報給輔助技術的狀態。</summary>
    public static string Busy => Get(nameof(Busy));

    /// <summary>名稱與快捷鍵合成一段文字的格式：<c>{0}</c> 是名稱，<c>{1}</c> 是快捷鍵。</summary>
    public static string LabelWithShortcut => Get(nameof(LabelWithShortcut));

    /// <summary>清單項目旁移除按鈕的輔助名稱格式：<c>{0}</c> 是項目的文字。</summary>
    public static string RemoveItem => Get(nameof(RemoveItem));

    /// <summary>可以調整順序的清單的輔助說明：調整順序的按鍵。</summary>
    public static string ReorderHelp => Get(nameof(ReorderHelp));

    /// <summary>項目移到新位置之後的輔助通知格式：<c>{0}</c> 是新的位置（從 1 開始），<c>{1}</c> 是項目數。</summary>
    public static string MovedTo => Get(nameof(MovedTo));

    /// <summary>標題列最小化按鈕的輔助名稱。</summary>
    public static string WindowMinimize => Get(nameof(WindowMinimize));

    /// <summary>標題列最大化按鈕的輔助名稱。</summary>
    public static string WindowMaximize => Get(nameof(WindowMaximize));

    /// <summary>視窗已經最大化時，同一個按鈕還原視窗的輔助名稱。</summary>
    public static string WindowRestore => Get(nameof(WindowRestore));

    /// <summary>標題列關閉按鈕的輔助名稱。</summary>
    public static string WindowClose => Get(nameof(WindowClose));

    /// <summary>標題列說明按鈕的輔助名稱。</summary>
    public static string WindowHelp => Get(nameof(WindowHelp));

    private static string Get(string key) =>
        Resources.GetString(key, CultureInfo.CurrentUICulture)
        ?? throw new MissingManifestResourceException($"The resource '{key}' is not defined in '{Resources.BaseName}'.");
}
