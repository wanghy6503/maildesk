using System.Collections.Frozen;
using System.Globalization;
using System.Text.Json.Serialization;
using MailDesk.Core.Mailbox;
using MailDesk.Core.Settings;

namespace MailDesk.Presentation.Notifications;

/// <summary>新郵件通知顯示多少內容。</summary>
[JsonConverter(typeof(JsonStringEnumConverter<NotificationPrivacy>))]
public enum NotificationPrivacy
{
    /// <summary>寄件者、主旨與摘要；預設值。</summary>
    SenderSubjectAndSummary,

    /// <summary>只有寄件者與帳號名稱。</summary>
    SenderOnly,

    /// <summary>只有「新郵件」與帳號名稱。</summary>
    AccountOnly,
}

/// <summary>
/// 新郵件通知與行事曆提醒的偏好，保存在設定的 <see cref="SectionName"/> 區段。全域開關、音效與行事曆提醒預設開啟，
/// 隱私選項的預設是列舉的第一個成員；逐帳號的開關以帳號識別碼為鍵，沒有列出的帳號是開啟。
/// </summary>
public sealed record NotificationPreferences
{
    /// <summary>設定檔中的區段名稱。</summary>
    public const string SectionName = "notifications";

    /// <summary>全部是預設值。</summary>
    public static NotificationPreferences Default { get; } = new();

    /// <summary>全域開關。</summary>
    public bool Enabled { get; init; } = true;

    /// <summary>單封通知顯示多少內容。</summary>
    public NotificationPrivacy Privacy { get; init; }

    /// <summary>通知是否發出預設音效。</summary>
    public bool Sound { get; init; } = true;

    /// <summary>行事曆提醒：以通知提醒自己的行事曆中的事件。隱私選項與音效同樣套用。</summary>
    public bool CalendarReminders { get; init; } = true;

    /// <summary>
    /// 逐帳號的開關，鍵是帳號識別碼的十進位字串；沒有列出的帳號是開啟。
    /// 設定檔中無法辨識的鍵在讀取時略過。
    /// </summary>
    public IReadOnlyDictionary<string, bool> Accounts { get; init; } = FrozenDictionary<string, bool>.Empty;

    /// <summary>這個帳號的通知是否開啟（全域開關不在內）。</summary>
    public bool IsEnabledFor(AccountId account) =>
        !Accounts.TryGetValue(Key(account), out bool enabled) || enabled;

    /// <summary>帳號在設定檔中的鍵。</summary>
    public static string Key(AccountId account) => account.Value.ToString(CultureInfo.InvariantCulture);
}

/// <summary>
/// 新郵件通知的設定：讀寫與變更通知，整個應用程式一個。設定中心的通知頁面、帳號的詳細設定與通知的政策都經由它。
/// </summary>
/// <remarks>所有成員都可以在任何執行緒上呼叫；<see cref="Changed"/> 在改變設定的那個執行緒上引發。</remarks>
public interface INotificationSettings
{
    /// <summary>目前的設定。不可變；改變時換成新的物件。</summary>
    NotificationPreferences Current { get; }

    /// <summary>設定改變之後引發；與目前相同的寫入不引發。</summary>
    event EventHandler? Changed;

    /// <summary>保存新的設定。與目前相同時不做任何事。保存失敗時擲出例外，記憶體中的設定維持原狀。</summary>
    void Save(NotificationPreferences preferences);
}

/// <summary><see cref="INotificationSettings"/> 的實作：保存在設定檔，記憶體中保留一份不可變的快照。</summary>
public sealed class NotificationSettingsService : INotificationSettings
{
    private readonly ISettingsStore _settings;
    private readonly Lock _gate = new();
    private NotificationPreferences _current;

    /// <param name="settings">設定檔。</param>
    public NotificationSettingsService(ISettingsStore settings)
    {
        ArgumentNullException.ThrowIfNull(settings);
        _settings = settings;
        _current = Clean(settings.Read(NotificationPreferences.SectionName, NotificationPreferences.Default));
    }

    public event EventHandler? Changed;

    public NotificationPreferences Current
    {
        get
        {
            lock (_gate)
            {
                return _current;
            }
        }
    }

    public void Save(NotificationPreferences preferences)
    {
        ArgumentNullException.ThrowIfNull(preferences);
        NotificationPreferences next = Clean(preferences);
        lock (_gate)
        {
            if (Same(_current, next))
            {
                return;
            }

            _settings.Write(NotificationPreferences.SectionName, next);
            _current = next;
        }

        Changed?.Invoke(this, EventArgs.Empty);
    }

    /// <summary>移除帳號的逐帳號設定（帳號被移除時）。沒有這個帳號的設定時不做任何事。</summary>
    public void Forget(AccountId account)
    {
        NotificationPreferences current = Current;
        if (!current.Accounts.ContainsKey(NotificationPreferences.Key(account)))
        {
            return;
        }

        Save(current with
        {
            Accounts = current.Accounts.Where(entry => entry.Key != NotificationPreferences.Key(account))
                .ToFrozenDictionary(entry => entry.Key, entry => entry.Value, StringComparer.Ordinal),
        });
    }

    /// <summary>設定一個帳號的開關。</summary>
    public void SetAccountEnabled(AccountId account, bool enabled)
    {
        NotificationPreferences current = Current;
        var accounts = new Dictionary<string, bool>(current.Accounts, StringComparer.Ordinal)
        {
            [NotificationPreferences.Key(account)] = enabled,
        };
        Save(current with { Accounts = accounts.ToFrozenDictionary(StringComparer.Ordinal) });
    }

    /// <summary>設定檔中不是定義的隱私選項、鍵不是帳號識別碼的項目都退回預設值或略過。</summary>
    private static NotificationPreferences Clean(NotificationPreferences? preferences)
    {
        if (preferences is null)
        {
            return NotificationPreferences.Default;
        }

        Dictionary<string, bool> accounts = [];
        foreach ((string key, bool enabled) in preferences.Accounts ?? FrozenDictionary<string, bool>.Empty)
        {
            if (long.TryParse(key, NumberStyles.None, CultureInfo.InvariantCulture, out long id) && id > 0)
            {
                accounts[id.ToString(CultureInfo.InvariantCulture)] = enabled;
            }
        }

        return preferences with
        {
            Privacy = Enum.IsDefined(preferences.Privacy) ? preferences.Privacy : NotificationPrivacy.SenderSubjectAndSummary,
            Accounts = accounts.ToFrozenDictionary(StringComparer.Ordinal),
        };
    }

    private static bool Same(NotificationPreferences first, NotificationPreferences second) =>
        first.Enabled == second.Enabled
        && first.Privacy == second.Privacy
        && first.Sound == second.Sound
        && first.CalendarReminders == second.CalendarReminders
        && first.Accounts.Count == second.Accounts.Count
        && first.Accounts.All(entry => second.Accounts.TryGetValue(entry.Key, out bool value) && value == entry.Value);
}
