namespace MailDesk.Presentation.Commands;

/// <summary>
/// 一個命令的定義。識別字一經發布不再改變；標題與分類是在地化後的文字。
/// </summary>
/// <param name="Id">穩定的識別字，例如 <c>mail.archive</c>。</param>
/// <param name="Title">在地化的標題。</param>
/// <param name="Category">在地化的分類，命令面板與快捷鍵速查依它分組。</param>
/// <param name="Icon">Fluent System Icons 的符號名稱（例如 <c>Archive24</c>）；沒有圖示時為 <see langword="null"/>。</param>
/// <param name="Scope">命令有效的作用域。</param>
/// <param name="TargetKind">命令需要的作用對象種類。</param>
/// <param name="IsMailOperation">郵件操作：另外要求有可操作的帳號。</param>
public sealed record CommandDefinition(
    string Id,
    string Title,
    string Category,
    string? Icon,
    CommandScope Scope,
    CommandTargetKind TargetKind,
    bool IsMailOperation = false);

/// <summary>同一個分類的命令，依登錄的順序排列。</summary>
public sealed record CommandCategory(string Title, IReadOnlyList<CommandDefinition> Commands);
