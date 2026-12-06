using MailDesk.Presentation.Commands;

namespace MailDesk.Presentation.Ai.Reading;

/// <summary>閱讀助手的命令綁定。</summary>
public static class AiReadingAssistantCommands
{
    /// <summary>
    /// 綁定 <c>ai.assistant.toggle</c>：開啟或關閉閱讀區右側的助手。命令登錄為需要 AI（尚未設定時以「尚未設定 AI」說明不可用），
    /// 所以這裡不再檢查；沒有助手（以範例資料啟動）時命令仍有執行者，以 <paramref name="showUnavailableReason"/> 說明「尚未設定 AI」。
    /// </summary>
    /// <param name="registry">命令登錄表。</param>
    /// <param name="toggle">開啟或關閉助手（外殼負責焦點的移動與返回）；沒有助手時為 <see langword="null"/>。</param>
    /// <param name="showUnavailableReason">說明命令不可用的原因（短暫通知）。</param>
    public static void Bind(CommandRegistry registry, Action? toggle, Action<string> showUnavailableReason)
    {
        ArgumentNullException.ThrowIfNull(registry);
        ArgumentNullException.ThrowIfNull(showUnavailableReason);
        registry.Bind(CommandIds.AiAssistantToggle, _ =>
        {
            if (toggle is null)
            {
                showUnavailableReason(AiStrings.Get("NotConfigured"));
                return;
            }

            toggle();
        });
    }
}
