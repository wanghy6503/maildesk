using System.Collections.Immutable;
using System.Text.Json.Serialization;

namespace MailDesk.Presentation.Commands;

/// <summary>
/// 使用者的快捷鍵設定，保存在設定檔中。按鍵以文字形式保存（例如 <c>Ctrl+Shift+P</c>、<c>G I</c>），
/// 單一項目無法辨識時只忽略那一項，不影響其他設定。
/// </summary>
public sealed record ShortcutSettings
{
    public ShortcutTemplate Template { get; init; } = ShortcutTemplate.Outlook;

    /// <summary>「單鍵快捷鍵」的明確設定；<see langword="null"/> 表示依範本的預設值。</summary>
    public bool? SingleKeyShortcuts { get; init; }

    /// <summary>以命令識別字為索引鍵的自訂綁定，取代範本中該命令的所有綁定；空的清單表示該命令沒有任何綁定。</summary>
    public IReadOnlyDictionary<string, IReadOnlyList<string>> CustomBindings { get; init; } =
        ImmutableDictionary<string, IReadOnlyList<string>>.Empty;

    [JsonIgnore]
    public bool SingleKeyShortcutsEnabled => SingleKeyShortcuts ?? ShortcutTemplates.SingleKeyShortcutsByDefault(Template);
}

/// <summary>快捷鍵設定的讀寫。實際的檔案保存由設定模組提供。</summary>
public interface IShortcutSettingsStore
{
    ShortcutSettings Load();

    void Save(ShortcutSettings settings);
}

/// <summary>保存在記憶體的設定，供測試與尚未接上設定檔時使用。</summary>
public sealed class InMemoryShortcutSettingsStore(ShortcutSettings? initial = null) : IShortcutSettingsStore
{
    private ShortcutSettings _settings = initial ?? new ShortcutSettings();

    public ShortcutSettings Load() => _settings;

    public void Save(ShortcutSettings settings) => _settings = settings;
}
