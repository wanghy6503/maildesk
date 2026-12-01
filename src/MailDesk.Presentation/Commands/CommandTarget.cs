namespace MailDesk.Presentation.Commands;

/// <summary>命令需要的作用對象種類。</summary>
public enum CommandTargetKind
{
    /// <summary>不需要作用對象。</summary>
    None,

    /// <summary>最近的內容區域是清單或閱讀時，目前檢視的選取（至少一個）。</summary>
    SelectedConversations,

    /// <summary>同上，且選取剛好一個。</summary>
    SingleConversation,

    /// <summary>最近的內容區域是閱讀且某一封郵件有焦點時為該郵件；否則為唯一選取之討論串的最後一封郵件。</summary>
    SingleMessage,

    /// <summary>最近的內容區域是導覽時，導覽中選取的資料夾。</summary>
    Folder,
}

/// <summary>
/// 由工作脈絡解析出的作用對象。命令系統不解讀識別碼的型別，只依種類判斷可用性，並把識別碼原樣交給執行者；
/// 識別碼的型別由提供作用對象的一方與執行者約定。
/// </summary>
public sealed record CommandTarget(CommandTargetKind Kind, IReadOnlyList<object> Items);
