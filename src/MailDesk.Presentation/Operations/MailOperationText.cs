using MailDesk.Core.Operations;
using MailDesk.Presentation.Localization;

namespace MailDesk.Presentation.Operations;

/// <summary>
/// 動作完成之後給使用者看的文字：處理的討論串數、實際的動作，以及略過的數量與原因。
/// </summary>
/// <remarks>
/// 實際的動作優先取自結果（「從這個檢視移除」與拖放已經換成封存、刪除等等），
/// 帳號之間解析不一致而沒有實際動作時才用請求的動作。
/// </remarks>
public static class MailOperationText
{
    private static StringTable Text => StringTable.For<MailOperationStrings>();

    /// <summary>短暫通知上「復原」按鈕的文字。</summary>
    public static string UndoLabel => Text["Undo"];

    /// <summary>動作的名稱，用在說明復原了什麼。</summary>
    public static string ActionName(MailActionKind action) => Text["Action." + action];

    /// <summary>
    /// 一個動作完成之後的短暫通知文字。有討論串產生變更時說明數量與動作，
    /// 有略過時加上數量與原因（同一個原因只列一次）；全部略過或沒有需要變更時只說明原因。
    /// </summary>
    /// <param name="requested">請求的動作。</param>
    /// <param name="outcome">動作的結果。</param>
    public static string Completed(MailActionKind requested, OperationOutcome outcome)
    {
        ArgumentNullException.ThrowIfNull(outcome);
        StringTable text = Text;
        string? skipped = Skipped(outcome.Skipped);
        if (outcome.Changed.Count == 0)
        {
            return skipped ?? text["Nothing"];
        }

        string done = text.Format("Done." + (outcome.Action ?? requested), outcome.Changed.Count);
        return skipped is null ? done : text.Format("Join", done, skipped);
    }

    /// <summary>復原之後的短暫通知文字；有郵件已不在原處時加上說明。</summary>
    public static string Undone(UndoOutcome outcome)
    {
        ArgumentNullException.ThrowIfNull(outcome);
        StringTable text = Text;
        string done = text.Format("Undone", outcome.Entry.ThreadCount, ActionName(outcome.Entry.Action));
        return outcome.NotRestored > 0 ? text.Format("Join", done, text.Format("Undone.NotRestored", outcome.NotRestored)) : done;
    }

    /// <summary>堆疊是空的、或項目已經不在堆疊中時的短暫通知文字。</summary>
    public static string NothingToUndo() => Text["Undone.Nothing"];

    /// <summary>略過的數量與原因；沒有略過任何討論串時為 <see langword="null"/>。</summary>
    public static string? Skipped(IReadOnlyList<SkippedThread> skipped)
    {
        ArgumentNullException.ThrowIfNull(skipped);
        if (skipped.Count == 0)
        {
            return null;
        }

        StringTable text = Text;

        // 同一個原因只列一次，依第一次出現的順序
        IEnumerable<string> reasons = skipped
            .Select(thread => thread.Reason)
            .Distinct()
            .Select(reason => text["Skip." + reason]);
        return text.Format("Skipped", skipped.Count, string.Join(text["SkipSeparator"], reasons));
    }
}
