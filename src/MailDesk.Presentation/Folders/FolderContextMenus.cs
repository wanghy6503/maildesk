using MailDesk.Core.Operations;
using MailDesk.Presentation.Commands;

namespace MailDesk.Presentation.Folders;

/// <summary>
/// 資料夾窗格的右鍵選單：右鍵或鍵盤（右鍵選單鍵、Shift+F10）在一個項目上要求選單時，讓它成為命令的作用對象、
/// 讀取它的事實，再以當下的可用性展開成項目。外殼只負責把項目放進選單並開啟。
/// </summary>
/// <remarks>只能在介面執行緒上呼叫。呼叫之前外殼要讓導覽擁有焦點（最近的內容區域是導覽），命令才以這個項目為作用對象。</remarks>
public sealed class FolderContextMenus
{
    private readonly FolderCommandTargets _targets;
    private readonly FolderCommandStatus _status;
    private readonly CommandDispatcher _commands;
    private readonly Func<Keymap> _keymap;

    /// <param name="targets">命令的作用對象。</param>
    /// <param name="status">命令的可用性；展開之前以它讀取項目的事實。</param>
    /// <param name="commands">命令；選單的項目由它展開並執行。</param>
    /// <param name="keymap">目前生效的綁定；選單的快捷鍵文字取自它。</param>
    public FolderContextMenus(FolderCommandTargets targets, FolderCommandStatus status, CommandDispatcher commands, Func<Keymap> keymap)
    {
        ArgumentNullException.ThrowIfNull(targets);
        ArgumentNullException.ThrowIfNull(status);
        ArgumentNullException.ThrowIfNull(commands);
        ArgumentNullException.ThrowIfNull(keymap);
        _targets = targets;
        _status = status;
        _commands = commands;
        _keymap = keymap;
    }

    /// <summary>
    /// 一個節點的選單項目：對這種項目不適用的命令不放，適用但此刻不可用的顯示為停用並帶原因。
    /// </summary>
    /// <param name="node">資料夾窗格中的節點（跨帳號檢視、資料夾或標籤、帳號）。</param>
    /// <param name="cancellationToken">取消。</param>
    /// <returns>項目；節點不是資料夾窗格的項目、項目已不存在或沒有資料夾與標籤管理時是空的。</returns>
    public async Task<IReadOnlyList<CommandMenuItem>> ExpandAsync(object node, CancellationToken cancellationToken)
    {
        if (FolderCommandTargets.Of(node) is not { } target)
        {
            return [];
        }

        _targets.Focused = target;
        FolderCommandFacts? facts = await _status.RefreshAsync(target, cancellationToken);
        return facts is null ? [] : FolderMenus.For(facts).Expand(_commands, _keymap());
    }
}
