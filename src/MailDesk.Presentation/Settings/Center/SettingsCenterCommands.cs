using MailDesk.Presentation.Commands;

namespace MailDesk.Presentation.Settings.Center;

/// <summary>「設定」命令（<see cref="CommandIds.Settings"/>）的執行者。</summary>
public static class SettingsCenterCommands
{
    /// <summary>綁定「設定」命令：開啟（或啟用）設定中心。沒有設定中心時（只組合部分外殼的測試）命令不做任何事。</summary>
    public static void Bind(CommandRegistry registry, ISettingsCenterLauncher? launcher)
    {
        ArgumentNullException.ThrowIfNull(registry);
        registry.Bind(CommandIds.Settings, _ => launcher?.Open());
    }
}
