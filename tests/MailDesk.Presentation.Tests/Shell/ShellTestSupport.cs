using System.Text.Json;
using MailDesk.Core.Settings;
using MailDesk.Presentation.Shell;

namespace MailDesk.Presentation.Tests.Shell;

/// <summary>
/// 記憶體中的設定儲存。以 JSON 來回轉換，區段的內容因此與檔案版一樣是獨立的複本，
/// 寫入之後再修改原物件不會影響已保存的值。
/// </summary>
internal sealed class InMemorySettingsStore : ISettingsStore
{
    private readonly Dictionary<string, string> _sections = new(StringComparer.Ordinal);

    public SettingsRecovery? Recovery => null;

    /// <summary>每個區段被寫入的次數；用來確認沒有發生不必要的保存。</summary>
    public Dictionary<string, int> Writes { get; } = new(StringComparer.Ordinal);

    public T Read<T>(string section, T defaultValue) =>
        _sections.TryGetValue(section, out string? json) ? JsonSerializer.Deserialize<T>(json)! : defaultValue;

    public void Write<T>(string section, T value)
    {
        _sections[section] = JsonSerializer.Serialize(value);
        Writes[section] = Writes.GetValueOrDefault(section) + 1;
    }
}

internal static class ShellTestValues
{
    /// <summary>與設計系統的版面 token 同一組數值。</summary>
    public static PaneLimits Limits => new(
        FolderMinWidth: 200,
        FolderMaxWidth: 320,
        FolderDefaultWidth: 240,
        ListMinWidth: 320,
        ListMaxWidth: 560,
        ListDefaultWidth: 380,
        ReadingMinHeight: 240,
        ListMinHeight: 200);

    public static LayoutBreakpoints Breakpoints => new(Wide: 1200, Medium: 900);
}
