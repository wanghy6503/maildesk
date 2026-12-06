using MailDesk.Core.Ai.Proposals;
using MailDesk.Presentation.Commands;

namespace MailDesk.Presentation.Ai.Proposals;

/// <summary>
/// 開啟提案清單視窗（一個獨立視窗，與規則的管理視窗相同的形式），由桌面程式實作。整個程序同時最多一個；
/// 已開啟時啟用它並選取要求的提案。只能在介面執行緒上呼叫。
/// </summary>
public interface IAiProposalsLauncher
{
    /// <summary>開啟（或啟用）提案清單。</summary>
    /// <param name="proposal">要選取的提案；<see langword="null"/> 時選取第一個待確認的提案。</param>
    void Open(AiProposalId? proposal = null);
}

/// <summary>提案的命令綁定。</summary>
public static class AiProposalCommands
{
    /// <summary>
    /// 綁定 <c>ai.proposals.open</c>：開啟提案清單視窗。沒有提案清單（以範例資料啟動，沒有郵件資料庫）時以
    /// <paramref name="showUnavailableReason"/> 說明原因，命令仍有執行者。
    /// </summary>
    /// <param name="registry">命令登錄表。</param>
    /// <param name="launcher">提案清單；以範例資料啟動時為 <see langword="null"/>。</param>
    /// <param name="showUnavailableReason">說明命令不可用的原因（短暫通知）。</param>
    public static void Bind(CommandRegistry registry, IAiProposalsLauncher? launcher, Action<string> showUnavailableReason)
    {
        ArgumentNullException.ThrowIfNull(registry);
        ArgumentNullException.ThrowIfNull(showUnavailableReason);
        registry.Bind(CommandIds.AiProposalsOpen, _ =>
        {
            if (launcher is null)
            {
                showUnavailableReason(AiProposalStrings.Get("Unavailable"));
                return;
            }

            launcher.Open();
        });
    }
}
