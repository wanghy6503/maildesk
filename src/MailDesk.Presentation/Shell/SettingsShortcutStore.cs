using MailDesk.Core.Settings;
using MailDesk.Presentation.Commands;

namespace MailDesk.Presentation.Shell;

/// <summary>快捷鍵設定保存在設定檔的 <see cref="SectionName"/> 區段。</summary>
public sealed class SettingsShortcutStore(ISettingsStore store) : IShortcutSettingsStore
{
    public const string SectionName = "shortcuts";

    public ShortcutSettings Load() => store.Read(SectionName, new ShortcutSettings());

    public void Save(ShortcutSettings settings) => store.Write(SectionName, settings);
}
