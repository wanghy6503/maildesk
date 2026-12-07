using MailDesk.Core.Ai;

namespace MailDesk.Presentation.Ai.Reading;

/// <summary>
/// 閱讀助手動作清單的一個選項：內建的動作，或一個自訂動作（<see cref="Value"/> 是 <see cref="AiAction.CustomAction"/>，
/// <see cref="Custom"/> 是建立選項時的自訂動作）。以值、文字與自訂動作的內容比較相等，重新建立的選項仍能對應到選取的項目。
/// </summary>
/// <param name="Value">動作。</param>
/// <param name="Text">顯示的文字：內建動作的名稱，或自訂動作的名稱。</param>
public sealed record AiReadingActionOption(AiAction Value, string Text)
{
    /// <summary>自訂動作；內建的動作為 <see langword="null"/>。</summary>
    public AiCustomAction? Custom { get; init; }

    public override string ToString() => Text;
}
