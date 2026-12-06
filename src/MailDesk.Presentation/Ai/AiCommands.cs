using MailDesk.Presentation.Commands;

namespace MailDesk.Presentation.Ai;

/// <summary>AI 的命令綁定。</summary>
public static class AiCommands
{
    /// <summary>
    /// 綁定「AI 設定」：開啟 AI 管理視窗。沒有 AI（以範例資料啟動，沒有設定服務）時以 <paramref name="showUnavailableReason"/> 說明原因，命令仍有執行者。
    /// </summary>
    /// <param name="registry">命令登錄表。</param>
    /// <param name="launcher">AI 管理視窗；以範例資料啟動時為 <see langword="null"/>。</param>
    /// <param name="showUnavailableReason">說明命令不可用的原因（短暫通知）。</param>
    public static void Bind(CommandRegistry registry, IAiSettingsLauncher? launcher, Action<string> showUnavailableReason)
    {
        ArgumentNullException.ThrowIfNull(registry);
        ArgumentNullException.ThrowIfNull(showUnavailableReason);
        registry.Bind(CommandIds.AiSettings, _ =>
        {
            if (launcher is null)
            {
                showUnavailableReason(AiStrings.Get("Settings.Unavailable"));
                return;
            }

            launcher.Open();
        });
    }
}
