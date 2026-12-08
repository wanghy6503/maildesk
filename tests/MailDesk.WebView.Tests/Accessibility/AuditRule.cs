namespace MailDesk.WebView.Tests.Accessibility;

/// <summary>自動化樹稽核的規則。</summary>
internal enum AuditRule
{
    /// <summary>可互動的控制項沒有名稱，螢幕助讀程式只能念出控制項類型。</summary>
    MissingName,

    /// <summary>名稱是資料物件的型別文字，而不是人看得懂的句子。</summary>
    ObjectName,

    /// <summary>控制項的類型表示它可以被操作，卻沒有對應的模式可以讓輔助技術操作它。</summary>
    MissingPattern,

    /// <summary>只有裝飾作用的元素出現在控制項檢視中，輔助技術會停在沒有意義的節點上。</summary>
    DecorationInControlView,

    /// <summary>看得到、可以操作的控制項不能取得鍵盤焦點，或被 Tab 略過（也不在以方向鍵移動的群組中）。</summary>
    KeyboardUnreachable,

    /// <summary>控制項取得鍵盤焦點時沒有任何焦點框，使用者看不出焦點在哪裡。</summary>
    FocusNotVisible,
}
