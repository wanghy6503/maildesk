using MailDesk.Presentation.Commands;

namespace MailDesk.Presentation.Ai.Triage;

/// <summary>智慧整理的命令綁定。</summary>
public static class SmartTriageCommands
{
    /// <summary>
    /// 綁定 <c>ai.briefing.open</c>：開啟每日簡報的視窗。命令登錄為需要 AI（尚未設定時以「尚未設定 AI」說明不可用），
    /// 所以這裡不再檢查；沒有智慧整理（以範例資料啟動）時命令仍有執行者，以 <paramref name="showUnavailableReason"/> 說明「尚未設定 AI」。
    /// </summary>
    /// <param name="registry">命令登錄表。</param>
    /// <param name="openBriefing">開啟每日簡報；沒有智慧整理時為 <see langword="null"/>。</param>
    /// <param name="showUnavailableReason">說明命令不可用的原因（短暫通知）。</param>
    public static void Bind(CommandRegistry registry, Action? openBriefing, Action<string> showUnavailableReason)
    {
        ArgumentNullException.ThrowIfNull(registry);
        ArgumentNullException.ThrowIfNull(showUnavailableReason);
        registry.Bind(CommandIds.AiBriefingOpen, _ =>
        {
            if (openBriefing is null)
            {
                showUnavailableReason(AiStrings.Get("NotConfigured"));
                return;
            }

            openBriefing();
        });
    }
}
