using MailDesk.Core.Operations;
using MailDesk.Presentation.Commands;

namespace MailDesk.Presentation.Folders;

/// <summary>資料夾窗格的右鍵選單。項目的圖示、快捷鍵與可用性在展開時取自登錄表。</summary>
public static class FolderMenus
{
    private static readonly (string CommandId, FolderCommandKind Kind)[] Groups =
    [
        (CommandIds.FolderMarkAllRead, FolderCommandKind.MarkAllRead),
        (CommandMenu.Separator, default),
        (CommandIds.FolderCreate, FolderCommandKind.Create),
        (CommandIds.FolderRename, FolderCommandKind.Rename),
        (CommandIds.FolderDelete, FolderCommandKind.Delete),
        (CommandMenu.Separator, default),
        (CommandIds.FolderEmpty, FolderCommandKind.Empty),
        (CommandIds.FolderAssignRole, FolderCommandKind.AssignRole),
    ];

    /// <summary>
    /// 一個項目的右鍵選單：全部標為已讀；新增資料夾、重新命名、刪除資料夾；清空、指定用途；匯入 EML（本機封存）、匯出資料夾；移除帳號。
    /// 對這種項目不適用的命令不放（帳號節點只有新增資料夾與移除帳號，跨帳號檢視只有全部標為已讀，標籤沒有清空與指定用途，
    /// 只有資料夾與標籤可以匯出，只有本機封存可以匯入），
    /// 適用但此刻不可用的命令仍然放進選單，展開時顯示為停用並可取得原因。
    /// </summary>
    /// <param name="facts">項目的事實；呼叫端在開啟選單之前讀取。</param>
    public static CommandMenu For(FolderCommandFacts facts)
    {
        ArgumentNullException.ThrowIfNull(facts);
        var entries = new List<string>();
        foreach ((string commandId, FolderCommandKind kind) in Groups)
        {
            if (commandId == CommandMenu.Separator)
            {
                // 分隔線只放在兩組命令之間，不放在開頭、結尾或連續兩條
                if (entries.Count > 0 && entries[^1] != CommandMenu.Separator)
                {
                    entries.Add(CommandMenu.Separator);
                }
            }
            else if (FolderCommandAvailability.Applies(kind, facts))
            {
                entries.Add(commandId);
            }
        }

        if (entries.Count > 0 && entries[^1] == CommandMenu.Separator)
        {
            entries.RemoveAt(entries.Count - 1);
        }

        // 檔案：資料夾與標籤可以匯出；本機封存（帳號與它的資料夾）可以匯入 EML 檔
        bool export = facts.Target == FolderTargetKind.Collection;
        if (export || facts.IsLocalArchive)
        {
            if (entries.Count > 0)
            {
                entries.Add(CommandMenu.Separator);
            }

            if (facts.IsLocalArchive)
            {
                entries.Add(CommandIds.FolderImportEml);
            }

            if (export)
            {
                entries.Add(CommandIds.FolderExport);
            }
        }

        // 帳號節點：移除帳號放在最後，與其他命令分開（執行時先確認）
        if (facts.Target == FolderTargetKind.Account)
        {
            if (entries.Count > 0)
            {
                entries.Add(CommandMenu.Separator);
            }

            entries.Add(CommandIds.FolderRemoveAccount);
        }

        return new CommandMenu(entries);
    }
}
