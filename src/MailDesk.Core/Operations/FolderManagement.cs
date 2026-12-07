using MailDesk.Core.Mailbox;

namespace MailDesk.Core.Operations;

/// <summary>資料夾窗格中一個項目的種類。</summary>
public enum FolderTargetKind
{
    /// <summary>帳號的資料夾或標籤。</summary>
    Collection,

    /// <summary>帳號節點本身（資料夾樹的根）。</summary>
    Account,

    /// <summary>跨帳號的檢視（統一收件匣、星號、草稿、寄件備份、所有郵件）。</summary>
    CrossAccountView,
}

/// <summary>資料夾與標籤管理的命令。</summary>
public enum FolderCommandKind
{
    /// <summary>把項目中每封本機已知的未讀郵件標為已讀。</summary>
    MarkAllRead,

    /// <summary>在最上層或某個資料夾之下建立資料夾或標籤。</summary>
    Create,

    /// <summary>改變資料夾或標籤最後一段的名稱。</summary>
    Rename,

    /// <summary>刪除資料夾或標籤。</summary>
    Delete,

    /// <summary>清空垃圾桶或垃圾郵件。</summary>
    Empty,

    /// <summary>指定或取消指定資料夾的用途。</summary>
    AssignRole,
}

/// <summary>命令此刻不可用的原因。文字由介面層的資源檔提供。</summary>
public enum FolderCommandUnavailableReason
{
    /// <summary>帳號已停用或是範例資料，不能操作。</summary>
    AccountUnavailable,

    /// <summary>帳號不是同步中或已同步；建立、更名與刪除需要連線。介面以帳號目前的狀態說明。</summary>
    AccountNotConnected,

    /// <summary>沒有可以寫入意圖的操作日誌（以範例資料啟動）。</summary>
    OperationsUnavailable,

    /// <summary>收件匣不能更名，也不能指定用途。</summary>
    Inbox,

    /// <summary>有角色的資料夾不能更名，也不能刪除。</summary>
    HasRole,

    /// <summary>還有下層資料夾。</summary>
    HasChildren,

    /// <summary>是未結束操作的來源、目的地或標籤。</summary>
    UsedByOpenOperation,

    /// <summary>使用標籤的帳號不能指定用途。</summary>
    LabelAccount,

    /// <summary>只有垃圾桶與垃圾郵件可以清空。</summary>
    NotTrashOrJunk,

    /// <summary>資料夾還沒有同步檢查點，不知道要清空到哪一個 UID。</summary>
    NotSynced,

    /// <summary>資料夾裡沒有郵件。</summary>
    AlreadyEmpty,

    /// <summary>本機封存的資料夾裡還有郵件；只能刪除空的資料夾。</summary>
    NotEmpty,
}

/// <summary>
/// 可用性需要的事實：作用對象是資料夾窗格的哪一種項目、它所屬帳號的狀態，以及要讀資料庫才知道的條件。
/// </summary>
/// <remarks>
/// 跨帳號檢視與帳號節點只需要 <see cref="Target"/> 與帳號的狀態；集合才需要其餘欄位。
/// </remarks>
public sealed record FolderCommandFacts
{
    /// <summary>作用對象的種類。</summary>
    public required FolderTargetKind Target { get; init; }

    /// <summary>帳號啟用而且不是範例資料；跨帳號檢視中只要有一個帳號成立就是 <see langword="true"/>。</summary>
    public bool CanOperate { get; init; }

    /// <summary>帳號是同步中或已同步，可以立即執行資料夾的命令。</summary>
    public bool IsConnected { get; init; }

    /// <summary>有操作日誌可以寫入意圖。</summary>
    public bool HasOperationLog { get; init; }

    /// <summary>帳號使用標籤。</summary>
    public bool UsesLabels { get; init; }

    /// <summary>集合的用途。</summary>
    public FolderRole Role { get; init; }

    /// <summary>集合是標籤而不是資料夾。</summary>
    public bool IsLabel { get; init; }

    /// <summary>集合之下還有其他集合。</summary>
    public bool HasChildren { get; init; }

    /// <summary>集合是日誌中某個未結束操作的資料夾、目的地或標籤。</summary>
    public bool UsedByOpenOperation { get; init; }

    /// <summary>集合有同步檢查點，知道清空的上界。</summary>
    public bool HasCheckpoint { get; init; }

    /// <summary>集合中有本機已知的郵件。</summary>
    public bool HasMessages { get; init; }

    /// <summary>
    /// 帳號是本機封存：沒有伺服器，命令立即在本機完成；資料夾沒有階層與角色，只能在帳號之下新增、可以更名，
    /// 只能刪除空的資料夾，沒有清空與指定用途。
    /// </summary>
    public bool IsLocalArchive { get; init; }
}

/// <summary>
/// 資料夾與標籤管理的命令在每種項目與帳號狀態下是否適用、是否可用。純邏輯：只依輸入計算，不讀寫任何狀態。
/// </summary>
/// <remarks>
/// <para>
/// 兩個問題分開：<see cref="Applies"/> 決定右鍵選單要不要放這個項目（不適用的不顯示），
/// <see cref="Evaluate"/> 決定適用的項目此刻是否可用、不可用的原因。命令列、右鍵選單與命令面板用同一個結果。
/// </para>
/// </remarks>
public static class FolderCommandAvailability
{
    /// <summary>
    /// 這個命令對這種項目是否適用。帳號節點只有新增資料夾，跨帳號檢視只有全部標為已讀；
    /// 集合依它是資料夾還是標籤決定：標籤不能清空、不能指定用途，使用標籤的帳號只能在標籤之下建立。
    /// </summary>
    /// <param name="command">命令。</param>
    /// <param name="facts">作用對象的事實。</param>
    public static bool Applies(FolderCommandKind command, FolderCommandFacts facts)
    {
        ArgumentNullException.ThrowIfNull(facts);
        return facts.Target switch
        {
            FolderTargetKind.Account => command == FolderCommandKind.Create,
            FolderTargetKind.CrossAccountView => command == FolderCommandKind.MarkAllRead,
            _ when facts.IsLocalArchive => command is FolderCommandKind.MarkAllRead or FolderCommandKind.Rename or FolderCommandKind.Delete,
            _ => AppliesToCollection(command, facts),
        };
    }

    /// <summary>
    /// 命令此刻不可用的原因；可用時為 <see langword="null"/>。
    /// </summary>
    /// <param name="command">命令。</param>
    /// <param name="facts">作用對象的事實。</param>
    /// <exception cref="ArgumentException">命令對這種項目不適用（先以 <see cref="Applies"/> 篩選）。</exception>
    public static FolderCommandUnavailableReason? Evaluate(FolderCommandKind command, FolderCommandFacts facts)
    {
        ArgumentNullException.ThrowIfNull(facts);
        if (!Applies(command, facts))
        {
            throw new ArgumentException("This command does not apply to this folder pane item.", nameof(command));
        }

        // 帳號不能操作時，換哪個資料夾都不會讓命令變得可用，所以先於其他條件
        if (!facts.CanOperate)
        {
            return FolderCommandUnavailableReason.AccountUnavailable;
        }

        if (NeedsOperationLog(command) && !facts.HasOperationLog)
        {
            return FolderCommandUnavailableReason.OperationsUnavailable;
        }

        if (NeedsConnection(command) && !facts.IsConnected)
        {
            return FolderCommandUnavailableReason.AccountNotConnected;
        }

        return command switch
        {
            FolderCommandKind.Rename => RenameReason(facts),
            FolderCommandKind.Delete => DeleteReason(facts),
            FolderCommandKind.Empty => EmptyReason(facts),
            FolderCommandKind.AssignRole => AssignRoleReason(facts),
            _ => null,
        };
    }

    /// <summary>建立、更名與刪除在命令連線上立即執行，所以需要帳號已經連上伺服器。</summary>
    public static bool NeedsConnection(FolderCommandKind command) =>
        command is FolderCommandKind.Create or FolderCommandKind.Rename or FolderCommandKind.Delete;

    /// <summary>清空與全部標為已讀是日誌中的操作，可以在離線時排入，但需要有日誌。</summary>
    public static bool NeedsOperationLog(FolderCommandKind command) =>
        command is FolderCommandKind.Empty or FolderCommandKind.MarkAllRead;

    private static bool AppliesToCollection(FolderCommandKind command, FolderCommandFacts facts) => command switch
    {
        FolderCommandKind.MarkAllRead or FolderCommandKind.Rename or FolderCommandKind.Delete => true,

        // 使用標籤的帳號建立的是標籤，只能建立在最上層或另一個標籤之下；系統資料夾（所有郵件、垃圾桶）之下沒有標籤
        FolderCommandKind.Create => !facts.UsesLabels || facts.IsLabel,

        // 清空與指定用途只出現在可能適用的項目上：標籤沒有自己的郵件可以清空，指定用途是資料夾的事
        FolderCommandKind.Empty => !facts.IsLabel,
        FolderCommandKind.AssignRole => !facts.IsLabel,
        _ => false,
    };

    private static FolderCommandUnavailableReason? RenameReason(FolderCommandFacts facts) => facts.Role switch
    {
        FolderRole.Inbox => FolderCommandUnavailableReason.Inbox,
        FolderRole.General => null,
        _ => FolderCommandUnavailableReason.HasRole,
    };

    private static FolderCommandUnavailableReason? DeleteReason(FolderCommandFacts facts)
    {
        if (facts.Role != FolderRole.General)
        {
            return facts.Role == FolderRole.Inbox ? FolderCommandUnavailableReason.Inbox : FolderCommandUnavailableReason.HasRole;
        }

        if (facts.HasChildren)
        {
            return FolderCommandUnavailableReason.HasChildren;
        }

        if (facts.IsLocalArchive && facts.HasMessages)
        {
            return FolderCommandUnavailableReason.NotEmpty;
        }

        return facts.UsedByOpenOperation ? FolderCommandUnavailableReason.UsedByOpenOperation : null;
    }

    private static FolderCommandUnavailableReason? EmptyReason(FolderCommandFacts facts)
    {
        if (facts.Role is not (FolderRole.Trash or FolderRole.Junk))
        {
            return FolderCommandUnavailableReason.NotTrashOrJunk;
        }

        if (!facts.HasCheckpoint)
        {
            return FolderCommandUnavailableReason.NotSynced;
        }

        return facts.HasMessages ? null : FolderCommandUnavailableReason.AlreadyEmpty;
    }

    private static FolderCommandUnavailableReason? AssignRoleReason(FolderCommandFacts facts)
    {
        if (facts.UsesLabels)
        {
            return FolderCommandUnavailableReason.LabelAccount;
        }

        return facts.Role == FolderRole.Inbox ? FolderCommandUnavailableReason.Inbox : null;
    }
}

/// <summary>名稱不合規則的原因。</summary>
public enum FolderNameProblem
{
    /// <summary>名稱是空的或只有空白。</summary>
    Empty,

    /// <summary>名稱含有帳號的階層分隔字元。</summary>
    ContainsSeparator,

    /// <summary>同一層已經有同名的項目（不分大小寫）。</summary>
    Duplicate,
}

/// <summary>資料夾與標籤的名稱規則與完整路徑的組成。純邏輯。</summary>
public static class FolderNames
{
    /// <summary>
    /// 檢查一個名稱；沒有問題時為 <see langword="null"/>。
    /// </summary>
    /// <param name="name">使用者輸入的名稱，前後的空白已由呼叫端保留；這裡修剪後再檢查。</param>
    /// <param name="separator">帳號的階層分隔字元；伺服器沒有階層時為 <see langword="null"/>。</param>
    /// <param name="siblings">同一層已有的項目名稱，包含正在更名的那一個（它與自己同名不算重複，由呼叫端排除）。</param>
    public static FolderNameProblem? Check(string name, char? separator, IEnumerable<string> siblings)
    {
        ArgumentNullException.ThrowIfNull(name);
        ArgumentNullException.ThrowIfNull(siblings);
        string trimmed = name.Trim();
        if (trimmed.Length == 0)
        {
            return FolderNameProblem.Empty;
        }

        if (separator is { } character && trimmed.Contains(character))
        {
            return FolderNameProblem.ContainsSeparator;
        }

        // 伺服器以字元比對名稱，不套用語言的大小寫規則，所以這裡也用序數比較
        return siblings.Any(sibling => string.Equals(sibling.Trim(), trimmed, StringComparison.OrdinalIgnoreCase))
            ? FolderNameProblem.Duplicate
            : null;
    }

    /// <summary>
    /// 伺服器上的完整路徑：上層的路徑加分隔字元加名稱；最上層時加上個人命名空間的前綴。
    /// </summary>
    /// <param name="parentPath">上層的完整路徑；建立在最上層時為 <see langword="null"/>。</param>
    /// <param name="name">名稱；前後的空白會修剪掉。</param>
    /// <param name="separator">帳號的階層分隔字元；沒有階層時為 <see langword="null"/>，這時只能建立在最上層。</param>
    /// <param name="namespacePrefix">個人命名空間的前綴（已含分隔字元），例如 <c>INBOX.</c>；沒有時是空字串。</param>
    /// <exception cref="ArgumentException">指定了上層卻沒有分隔字元。</exception>
    public static string FullPath(string? parentPath, string name, char? separator, string namespacePrefix)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(name);
        ArgumentNullException.ThrowIfNull(namespacePrefix);
        string trimmed = name.Trim();
        if (parentPath is null)
        {
            return namespacePrefix + trimmed;
        }

        return separator is { } character
            ? parentPath + character + trimmed
            : throw new ArgumentException("A server without a hierarchy delimiter only accepts folders at the top level.", nameof(separator));
    }

    /// <summary>完整路徑的最後一段，也就是顯示與更名時使用的名稱。</summary>
    /// <param name="path">完整路徑。</param>
    /// <param name="separator">帳號的階層分隔字元；沒有時整個路徑就是名稱。</param>
    public static string LastSegment(string path, char? separator)
    {
        ArgumentNullException.ThrowIfNull(path);
        if (separator is not { } character)
        {
            return path;
        }

        int index = path.LastIndexOf(character);
        return index < 0 ? path : path[(index + 1)..];
    }

    /// <summary>把路徑的最後一段換成另一個名稱，前面的層級不變。</summary>
    /// <param name="path">目前的完整路徑。</param>
    /// <param name="name">新的名稱；前後的空白會修剪掉。</param>
    /// <param name="separator">帳號的階層分隔字元。</param>
    public static string WithLastSegment(string path, string name, char? separator)
    {
        ArgumentNullException.ThrowIfNull(path);
        ArgumentException.ThrowIfNullOrWhiteSpace(name);
        string trimmed = name.Trim();
        if (separator is not { } character)
        {
            return trimmed;
        }

        int index = path.LastIndexOf(character);
        return index < 0 ? trimmed : path[..(index + 1)] + trimmed;
    }
}

/// <summary>伺服器拒絕或無法完成一個資料夾命令的原因。</summary>
public enum FolderCommandFailure
{
    /// <summary>伺服器不接受這個名稱（例如含有它保留的字元，或層級太深）。</summary>
    NameRejected,

    /// <summary>伺服器上已經有這個名稱的資料夾（例如本機看不到的、沒有訂閱的資料夾）。只有更名會得到這個結果。</summary>
    AlreadyExists,

    /// <summary>伺服器拒絕刪除（例如資料夾在伺服器上還有本機看不到的下層）。</summary>
    Rejected,

    /// <summary>資料夾在伺服器上已經不存在。</summary>
    NotFound,

    /// <summary>沒有權限。</summary>
    NoPermission,

    /// <summary>帳號目前沒有連上伺服器，命令沒有送出。</summary>
    NotConnected,

    /// <summary>伺服器回報失敗（暫時的故障、空間不足等），可以稍後重試。</summary>
    ServerFailure,

    /// <summary>
    /// 命令送出之後連線中斷或逾時，伺服器上的結果不明。已排定重新列出資料夾，由下一次列出決定實際的狀態；
    /// 不自動重做。
    /// </summary>
    Unknown,
}

/// <summary>一個資料夾命令的結果。</summary>
/// <param name="Failure">失敗的原因；成功時為 <see langword="null"/>。</param>
/// <param name="Collection">
/// 建立成功時新集合的識別碼（伺服器回報已經存在時是列出資料夾後找到的那一個）；
/// 其他命令與失敗時為 <see langword="null"/>。
/// </param>
public sealed record FolderCommandResult(FolderCommandFailure? Failure, FolderId? Collection = null)
{
    /// <summary>命令完成了。</summary>
    public bool Succeeded => Failure is null;

    /// <summary>成功的結果。</summary>
    public static FolderCommandResult Success(FolderId? collection = null) => new(null, collection);

    /// <summary>失敗的結果。</summary>
    public static FolderCommandResult Failed(FolderCommandFailure failure) => new(failure);
}

/// <summary>
/// 資料夾與標籤管理：建立、更名、刪除、指定用途、清空與全部標為已讀。
/// </summary>
/// <remarks>
/// <para>
/// 建立、更名與刪除由帳號的同步執行者在命令連線上立即執行（排在操作日誌之後、同步的步驟之前），
/// 不進入操作日誌、不能復原；呼叫端等待結果並顯示進度。帳號不是同步中或已同步時命令不可用，
/// 呼叫這些方法會得到 <see cref="FolderCommandFailure.NotConnected"/>。
/// </para>
/// <para>
/// 指定用途只改本機。清空與全部標為已讀寫入操作日誌，可以在離線時排入。
/// </para>
/// <para>
/// 失敗的表示方式：伺服器與連線的失敗以 <see cref="FolderCommandResult"/> 回報，讓呼叫端就地顯示原因並允許重試；
/// 呼叫端自己違反前置條件（名稱不合規則、集合不存在、角色不允許）擲出例外。可以從任何執行緒呼叫。
/// </para>
/// </remarks>
public interface IFolderManagement
{
    /// <summary>
    /// 命令的可用性需要的事實：集合的角色、下層、未結束的操作、檢查點與郵件，以及帳號的狀態。
    /// </summary>
    /// <param name="target">資料夾窗格中的項目。</param>
    /// <param name="cancellationToken">取消。</param>
    /// <returns>事實；集合或帳號已不存在時為 <see langword="null"/>。</returns>
    ValueTask<FolderCommandFacts?> GetFactsAsync(FolderTarget target, CancellationToken cancellationToken);

    /// <summary>
    /// 帳號目前的名稱規則：階層分隔字元，以及某一層已有的項目名稱。呼叫端以它在輸入時就地檢查名稱。
    /// </summary>
    /// <param name="account">帳號。</param>
    /// <param name="parent">上層的集合；最上層時為 <see langword="null"/>。</param>
    /// <param name="cancellationToken">取消。</param>
    /// <returns>規則；帳號已不存在時為 <see langword="null"/>。</returns>
    ValueTask<FolderNamingRules?> GetNamingRulesAsync(AccountId account, FolderId? parent, CancellationToken cancellationToken);

    /// <summary>
    /// 建立資料夾（使用標籤的帳號是標籤）。成功時集合已經寫入本機，呼叫端可以立即以傳回的識別碼使用它。
    /// 伺服器回應已經存在時，重新列出資料夾後視同成功並傳回那一個集合。
    /// </summary>
    /// <param name="account">帳號。</param>
    /// <param name="parent">上層的集合；建立在最上層時為 <see langword="null"/>。</param>
    /// <param name="name">名稱；前後的空白會修剪掉。</param>
    /// <param name="cancellationToken">取消。</param>
    /// <exception cref="ArgumentException">名稱不合規則（先以 <see cref="FolderNames.Check"/> 檢查）。</exception>
    /// <exception cref="InvalidOperationException">帳號或上層的集合不存在。</exception>
    ValueTask<FolderCommandResult> CreateAsync(AccountId account, FolderId? parent, string name, CancellationToken cancellationToken);

    /// <summary>
    /// 改變集合最後一段的名稱，前面的層級不變。成功時該集合與所有下層集合的路徑都已更新，
    /// 識別碼不變，所以日誌中以它為來源、目的地或標籤的操作不受影響。
    /// </summary>
    /// <param name="collection">要更名的集合。</param>
    /// <param name="name">新的名稱。</param>
    /// <param name="cancellationToken">取消。</param>
    /// <exception cref="ArgumentException">名稱不合規則。</exception>
    /// <exception cref="InvalidOperationException">集合不存在，或它是收件匣或有角色的集合。</exception>
    ValueTask<FolderCommandResult> RenameAsync(FolderId collection, string name, CancellationToken cancellationToken);

    /// <summary>
    /// 刪除集合。成功時本機的集合、其中的副本與標籤指派都已移除。
    /// 執行之前再檢查一次「有角色、有下層、被未結束的操作使用」三個條件（呼叫端開啟確認之前查過一次）。
    /// </summary>
    /// <param name="collection">要刪除的集合。</param>
    /// <param name="cancellationToken">取消。</param>
    /// <exception cref="InvalidOperationException">集合不存在，或它此刻不能刪除。</exception>
    ValueTask<FolderCommandResult> DeleteAsync(FolderId collection, CancellationToken cancellationToken);

    /// <summary>
    /// 指定或取消指定資料夾的用途，只改本機：原本持有該角色的集合改為一般，角色來源記為使用者指定，
    /// 所以之後的偵測不會覆蓋它。取消指定（傳入 <see cref="FolderRole.General"/>）之後，
    /// 偵測也不會把角色還給這個資料夾。
    /// </summary>
    /// <param name="collection">資料夾。</param>
    /// <param name="role">用途；<see cref="FolderRole.General"/> 表示取消指定。</param>
    /// <param name="cancellationToken">取消。</param>
    /// <exception cref="ArgumentException">角色是收件匣（收件匣由伺服器決定，不能指定）。</exception>
    /// <exception cref="InvalidOperationException">集合不存在、是標籤、是收件匣，或帳號使用標籤。</exception>
    ValueTask AssignRoleAsync(FolderId collection, FolderRole role, CancellationToken cancellationToken);

    /// <summary>
    /// 清空垃圾桶或垃圾郵件：寫入一個清空資料夾的操作，上界是檢查點的下一個 UID 減一。
    /// 不能復原，需要呼叫端先取得使用者的確認。
    /// </summary>
    /// <param name="collection">垃圾桶或垃圾郵件。</param>
    /// <param name="cancellationToken">寫入開始之前取消時不寫入。</param>
    /// <returns>結果；資料夾中沒有上界以內的郵件時沒有批次。</returns>
    /// <exception cref="InvalidOperationException">集合不存在、不是垃圾桶或垃圾郵件，或還沒有同步檢查點。</exception>
    ValueTask<OperationOutcome> EmptyAsync(FolderId collection, CancellationToken cancellationToken);

    /// <summary>
    /// 把一個資料夾窗格項目中每封本機已知的未讀郵件標為已讀；跨帳號檢視作用在範圍內每個帳號的對應集合。
    /// 一個批次，可以復原。
    /// </summary>
    /// <param name="target">資料夾窗格中的項目。</param>
    /// <param name="cancellationToken">寫入開始之前取消時不寫入。</param>
    /// <returns>結果；沒有未讀郵件時沒有批次。</returns>
    ValueTask<OperationOutcome> MarkAllReadAsync(FolderTarget target, CancellationToken cancellationToken);
}

/// <summary>建立或更名時的名稱規則。</summary>
/// <param name="Separator">帳號的階層分隔字元；伺服器沒有階層時為 <see langword="null"/>。</param>
/// <param name="Siblings">同一層已有的項目名稱。</param>
/// <param name="ParentPath">上層的完整路徑；最上層時為 <see langword="null"/>。</param>
public sealed record FolderNamingRules(char? Separator, IReadOnlyList<string> Siblings, string? ParentPath);

/// <summary>
/// 資料夾窗格中的一個項目，作為命令的作用對象。
/// </summary>
public sealed record FolderTarget
{
    private FolderTarget(FolderTargetKind kind, AccountId? account, FolderId? collection, MailboxViewKind? view)
    {
        Kind = kind;
        Account = account;
        Id = collection;
        View = view;
    }

    public FolderTargetKind Kind { get; }

    /// <summary>所屬帳號；跨帳號檢視為 <see langword="null"/>。</summary>
    public AccountId? Account { get; }

    /// <summary>集合；只有 <see cref="FolderTargetKind.Collection"/> 有值。</summary>
    public FolderId? Id { get; }

    /// <summary>跨帳號檢視的種類；只有 <see cref="FolderTargetKind.CrossAccountView"/> 有值。</summary>
    public MailboxViewKind? View { get; }

    /// <summary>帳號的一個資料夾或標籤。</summary>
    public static FolderTarget ForCollection(AccountId account, FolderId collection) =>
        new(FolderTargetKind.Collection, account, collection, null);

    /// <summary>帳號節點。</summary>
    public static FolderTarget ForAccount(AccountId account) => new(FolderTargetKind.Account, account, null, null);

    /// <summary>跨帳號的檢視。</summary>
    /// <exception cref="ArgumentException">種類是資料夾或標籤（那是集合，不是跨帳號檢視）。</exception>
    public static FolderTarget ForCrossAccountView(MailboxViewKind kind) =>
        kind is MailboxViewKind.Folder or MailboxViewKind.Label
            ? throw new ArgumentException("A folder or label view names a collection, not a cross-account view.", nameof(kind))
            : new(FolderTargetKind.CrossAccountView, null, null, kind);

    /// <summary>資料夾窗格中與這個檢視對應的項目。</summary>
    public static FolderTarget Of(MailboxView view)
    {
        ArgumentNullException.ThrowIfNull(view);
        return view.Kind is MailboxViewKind.Folder or MailboxViewKind.Label
            ? ForCollection(view.Account!.Value, view.Folder!.Value)
            : ForCrossAccountView(view.Kind);
    }
}
