using MailDesk.Core.Settings;
using MailDesk.Presentation.Diagnostics;
using MailDesk.Presentation.Feedback;

namespace MailDesk.Presentation.Attention;

/// <summary>
/// 啟動時改用預設值的設定檔：一個可以略過的項目，說明原因與原本的設定另存的位置；主要的動作開啟設定中心的「診斷」頁。
/// 略過的紀錄只保存原因（不保存路徑）；之後的啟動設定檔正常時紀錄清除，再發生時再出現。
/// </summary>
public static class SettingsRecoveryAttention
{
    /// <summary>登記項目的來源名稱。</summary>
    public const string Source = "settings";

    /// <summary>項目的種類。</summary>
    public const string Kind = "settings.recovery";

    /// <summary>項目的實體（設定檔只有一個）。</summary>
    public const string Entity = "profile";

    /// <summary>依設定檔的狀態登記或清除項目；啟動時呼叫一次。</summary>
    /// <param name="attention">登記項目的地方。</param>
    /// <param name="settings">設定檔；<see cref="ISettingsStore.Recovery"/> 說明啟動時是否改用了預設值。</param>
    /// <param name="openSettings">開啟設定中心的頁面與項目。</param>
    /// <param name="time">發生的時間（啟動的時刻）。</param>
    public static void Publish(AttentionService attention, ISettingsStore settings, Action<string, string?> openSettings, TimeProvider time)
    {
        ArgumentNullException.ThrowIfNull(attention);
        ArgumentNullException.ThrowIfNull(settings);
        ArgumentNullException.ThrowIfNull(openSettings);
        ArgumentNullException.ThrowIfNull(time);
        if (settings.Recovery is not { } recovery)
        {
            attention.Replace(Source, []);
            return;
        }

        attention.Replace(
            Source,
            [
                new AttentionItem(
                    Kind,
                    Entity,
                    AttentionStrings.Get("Settings.Title"),
                    AttentionStrings.Format("Settings.Description." + recovery.Reason, recovery.BackupPath),
                    time.GetUtcNow(),
                    AttentionSeverity.Warning,
                    AttentionPriority.Normal,
                    AttentionAction.Of(
                        AttentionStrings.Get("Health.Action"),
                        () => openSettings(DiagnosticsSettingsPages.PageId, DiagnosticsSettingsPages.HealthCheckItem)))
                {
                    DismissState = recovery.Reason.ToString(),
                },
            ]);
    }
}
