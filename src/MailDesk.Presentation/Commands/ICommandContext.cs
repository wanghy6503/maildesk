namespace MailDesk.Presentation.Commands;

/// <summary>郵件操作能否執行的帳號狀態。</summary>
public enum MailAccountState
{
    /// <summary>還沒有任何帳號。</summary>
    NoAccounts,

    /// <summary>以內建的範例資料啟動，所有郵件操作都不可用。</summary>
    SampleData,

    /// <summary>有可以執行郵件操作的帳號。</summary>
    Operable,
}

/// <summary>
/// 命令判斷可用性與執行時需要的工作脈絡，由外殼提供。作用對象依最近一次擁有焦點的內容區域計算，
/// 不依目前的鍵盤焦點：從命令列或搜尋框觸發的命令仍然作用在清單的選取上。
/// </summary>
public interface ICommandContext
{
    MailAccountState AccountState { get; }

    /// <summary>依種類解析出作用對象；該種類的作用對象不存在時回傳 <see langword="null"/>，不回傳空的集合。</summary>
    CommandTarget? GetTarget(CommandTargetKind kind);

    /// <summary>
    /// 命令在帳號狀態與作用對象之外還有沒有不可用的原因，例如封存的檢視中不能封存、復原堆疊是空的；
    /// 帳號與作用對象都通過之後詢問一次，可用時回傳 <see langword="null"/>。
    /// </summary>
    /// <remarks>
    /// 只能依賴目前的檢視與作用對象所屬的帳號：需要讀取郵件才知道的條件不影響可用性，執行之後才回報。
    /// 沒有額外條件的工作脈絡不需要實作。
    /// </remarks>
    /// <param name="commandId">命令的識別字。</param>
    /// <param name="target">已經解析出的作用對象；不需要作用對象的命令為 <see langword="null"/>。</param>
    string? FindUnavailableReason(string commandId, CommandTarget? target) => null;
}
