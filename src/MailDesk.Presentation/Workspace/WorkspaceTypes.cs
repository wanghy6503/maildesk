using MailDesk.Core.Mailbox;

namespace MailDesk.Presentation.Workspace;

/// <summary>閱讀窗格的位置，是使用者的偏好。</summary>
public enum ReadingPanePosition
{
    Right,
    Bottom,
    Off,
}

/// <summary>閱讀區要顯示的內容種類。</summary>
public enum ReadingTargetKind
{
    /// <summary>沒有選取：空狀態。</summary>
    None,

    /// <summary>只選取一個討論串：顯示它。</summary>
    Thread,

    /// <summary>選取兩個以上：批次面板。</summary>
    Batch,

    /// <summary>顯示中的討論串被其他來源移出檢視：保留它的內容並標示已不在目前的檢視，直到選取再次改變。</summary>
    Retained,
}

/// <summary>閱讀區要顯示的內容；種類是 <see cref="ReadingTargetKind.Thread"/> 或 <see cref="ReadingTargetKind.Retained"/> 時帶有討論串。</summary>
public sealed record ReadingTarget(ReadingTargetKind Kind, ThreadId? Thread = null)
{
    public static ReadingTarget Empty { get; } = new(ReadingTargetKind.None);
}

/// <summary>返回堆疊記錄的轉換；只有這兩種。</summary>
public enum BackEntryKind
{
    /// <summary>進入搜尋結果；返回時回到搜尋之前的檢視。</summary>
    SearchResults,

    /// <summary>閱讀窗格不可見時在清單的位置開啟閱讀檢視；返回時回到清單。</summary>
    ReadingView,
}

/// <summary>「單一郵件」的作用對象。</summary>
/// <param name="Thread">郵件所屬的討論串。</param>
/// <param name="Message">閱讀區中有焦點的郵件；<see langword="null"/> 表示該討論串的最後一封郵件。</param>
public sealed record MessageTarget(ThreadId Thread, MessageId? Message);
