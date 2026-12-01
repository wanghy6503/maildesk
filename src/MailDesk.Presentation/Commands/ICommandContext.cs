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
}
