using MailDesk.Core.Invites;

namespace MailDesk.Presentation.Reading;

/// <summary>邀請卡片的種類：決定標示的樣式。</summary>
public enum ReadingInviteMethod
{
    /// <summary>邀請（第一個版本）。</summary>
    Request,

    /// <summary>更新的邀請（主辦人修改過，<c>SEQUENCE</c> 大於 0）。</summary>
    Update,

    /// <summary>取消。</summary>
    Cancel,

    /// <summary>與會者的回覆。</summary>
    Reply,

    /// <summary>其他（只顯示事件）。</summary>
    Other,

    /// <summary>與會者提議新時間。</summary>
    Counter,

    /// <summary>主辦人拒絕提議的時間。</summary>
    DeclineCounter,
}

/// <summary>邀請卡片上一列資料的種類。</summary>
public enum ReadingInviteRowKind
{
    /// <summary>時間（本機時區）。</summary>
    Time,

    /// <summary>原時區的時間（與本機不同時才有）。</summary>
    OriginalTime,

    /// <summary>重複的摘要。</summary>
    Recurrence,

    /// <summary>地點；是網址時可以按下（經連結的確認開啟）。</summary>
    Location,

    /// <summary>主辦人。</summary>
    Organizer,

    /// <summary>與會者（前幾位與總數）。</summary>
    Attendees,
}

/// <summary>邀請卡片上的一個動作。</summary>
public enum ReadingInviteAction
{
    /// <summary>以「接受」回覆。</summary>
    Accept,

    /// <summary>以「暫定」回覆。</summary>
    Tentative,

    /// <summary>以「拒絕」回覆。</summary>
    Decline,

    /// <summary>匯出為行事曆檔並以系統的預設程式開啟。</summary>
    Export,

    /// <summary>開啟地點的網址（經連結的確認）。</summary>
    OpenLocation,

    /// <summary>前往較新的版本。</summary>
    ShowNewer,

    /// <summary>在行事曆中檢視我的副本。</summary>
    ShowInCalendar,

    /// <summary>來賓提議新時間（開啟時間的選擇）。</summary>
    ProposeNewTime,

    /// <summary>主辦人接受收到的提議（事件改到提議的時間）。</summary>
    AcceptProposal,

    /// <summary>主辦人拒絕收到的提議。</summary>
    DeclineProposal,

    /// <summary>來賓把被取消的事件從行事曆移除。</summary>
    RemoveFromCalendar,
}

/// <summary>邀請卡片上的一列資料。</summary>
/// <param name="Kind">種類。</param>
/// <param name="Label">已在地化的標籤。</param>
/// <param name="Value">已在地化的值。</param>
/// <param name="IsLink">值是可以按下的網址（只有地點會是）。</param>
public sealed record ReadingInviteRow(ReadingInviteRowKind Kind, string Label, string Value, bool IsLink = false);

/// <summary>卡片上與行事曆有關的一個按鈕（提議新時間、接受或拒絕提議、從行事曆移除）。</summary>
/// <param name="Action">動作。</param>
/// <param name="Label">已在地化的文字。</param>
public sealed record ReadingInviteCommand(ReadingInviteAction Action, string Label);

/// <summary>回覆的一個按鈕。</summary>
/// <param name="Answer">答案。</param>
/// <param name="Label">已在地化的文字。</param>
/// <param name="Selected">這是目前的答案（按鈕保持按下的狀態）。</param>
public sealed record ReadingInviteAnswer(InviteAnswer Answer, string Label, bool Selected);

/// <summary>較新版本的提示。</summary>
/// <param name="Text">已在地化的提示文字。</param>
/// <param name="ActionLabel">「前往」的文字；無法前往時為 <see langword="null"/>。</param>
public sealed record ReadingInviteNewer(string Text, string? ActionLabel);

/// <summary>邀請已在我的行事曆中。</summary>
/// <param name="Text">已在地化的說明（例如「已在「工作」中」）。</param>
/// <param name="Status">副本有尚未同步的變更時的說明（「尚未同步」）；沒有時為 <see langword="null"/>。</param>
/// <param name="Outdated">副本比邀請舊時的說明；沒有時為 <see langword="null"/>。</param>
/// <param name="ActionLabel">「在行事曆中檢視」的文字；無法前往行事曆時為 <see langword="null"/>。</param>
public sealed record ReadingInviteCopy(string Text, string? Status, string? Outdated, string? ActionLabel);

/// <summary>與邀請的時段衝突的一個事件；按下標題在行事曆中檢視它。</summary>
/// <param name="Title">標題（沒有時是「（沒有標題）」）。</param>
/// <param name="Time">本機時區的時間。</param>
public sealed record ReadingInviteConflict(string Title, string Time);

/// <summary>時間衝突的提示。</summary>
/// <param name="Text">已在地化的說明（衝突的數量）。</param>
/// <param name="Items">列出的衝突（最多三個），依開始時間。</param>
public sealed record ReadingInviteConflicts(string Text, IReadOnlyList<ReadingInviteConflict> Items);

/// <summary>「同時加入行事曆」可以選擇的一個行事曆。</summary>
/// <param name="Id">行事曆的識別（頁面原樣送回）。</param>
/// <param name="Name">名稱。</param>
/// <param name="Selected">這是目前選擇的行事曆。</param>
public sealed record ReadingInviteCalendarChoice(string Id, string Name, bool Selected);

/// <summary>回覆時「同時加入行事曆」的核取方塊與行事曆的選擇（接受與暫定時才加入，拒絕不加入）。</summary>
/// <param name="Label">核取方塊的文字。</param>
/// <param name="Checked">勾選中。</param>
/// <param name="CalendarLabel">行事曆選擇的名稱（輔助技術使用）。</param>
/// <param name="Calendars">可以選擇的行事曆，依排列順序；恰好一個是選擇中的。</param>
public sealed record ReadingInviteAddition(string Label, bool Checked, string CalendarLabel, IReadOnlyList<ReadingInviteCalendarChoice> Calendars);

/// <summary>邀請卡片的行事曆區塊：帳號開啟了行事曆同步、而且有東西要顯示時才有。</summary>
public sealed record ReadingInviteCalendar
{
    /// <summary>已在行事曆中；沒有我的副本時為 <see langword="null"/>。</summary>
    public ReadingInviteCopy? Copy { get; init; }

    /// <summary>時間衝突；沒有衝突（或不需要檢查）時為 <see langword="null"/>。</summary>
    public ReadingInviteConflicts? Conflicts { get; init; }

    /// <summary>同時加入行事曆；有我的副本、不能回覆或沒有可加入的行事曆時為 <see langword="null"/>。</summary>
    public ReadingInviteAddition? Add { get; init; }
}

/// <summary>郵件卡片中、內文上方的邀請卡片。所有文字都已在地化，頁面以文字節點呈現。</summary>
public sealed record ReadingInvite
{
    /// <summary>種類。</summary>
    public required ReadingInviteMethod Method { get; init; }

    /// <summary>種類的文字（例如「會議邀請」「會議已取消」）。</summary>
    public required string MethodText { get; init; }

    /// <summary>標題；事件沒有標題時是「（沒有標題）」。</summary>
    public required string Title { get; init; }

    /// <summary>事件已取消：標題以刪除線呈現，不提供回覆。</summary>
    public required bool Cancelled { get; init; }

    /// <summary>卡片區塊的名稱（輔助技術使用）。</summary>
    public required string Label { get; init; }

    /// <summary>資料列，依呈現的順序。</summary>
    public IReadOnlyList<ReadingInviteRow> Rows { get; init; } = [];

    /// <summary>說明文字（已取消、回覆的內容、為什麼不能回覆、以哪個位址回覆、上一次回覆的結果）。</summary>
    public IReadOnlyList<string> Notes { get; init; } = [];

    /// <summary>回覆按鈕群組的名稱。</summary>
    public required string AnswersLabel { get; init; }

    /// <summary>回覆的按鈕；不能回覆時是空的。</summary>
    public IReadOnlyList<ReadingInviteAnswer> Answers { get; init; } = [];

    /// <summary>回覆正在送出：按鈕暫時不能再按。</summary>
    public bool Busy { get; init; }

    /// <summary>較新版本的提示；沒有時為 <see langword="null"/>。</summary>
    public ReadingInviteNewer? Newer { get; init; }

    /// <summary>「匯出為行事曆檔」的文字。</summary>
    public required string ExportLabel { get; init; }

    /// <summary>與行事曆有關的按鈕（提議新時間、接受或拒絕提議、從行事曆移除），依呈現的順序；沒有時是空的。</summary>
    public IReadOnlyList<ReadingInviteCommand> Commands { get; init; } = [];

    /// <summary>行事曆的區塊；帳號沒有開啟行事曆同步時為 <see langword="null"/>（卡片與沒有行事曆時相同）。</summary>
    public ReadingInviteCalendar? Calendar { get; init; }
}
