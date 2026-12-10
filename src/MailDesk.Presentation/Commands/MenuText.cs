namespace MailDesk.Presentation.Commands;

/// <summary>選單項目標題的文字。</summary>
public static class MenuText
{
    /// <summary>
    /// 使用者取的名稱（範本、自訂動作）當作選單項目的標題：選單把標題中的底線當成快速鍵的標記（底線本身不顯示），
    /// 所以每個底線重複一次，名稱才會原樣顯示，也不會多出快速鍵。
    /// </summary>
    public static string Literal(string name)
    {
        ArgumentNullException.ThrowIfNull(name);
        return name.Replace("_", "__", StringComparison.Ordinal);
    }
}
