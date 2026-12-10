using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using MailDesk.Presentation.Localization;
using MailDesk.Presentation.Settings.Center;

namespace MailDesk.Presentation.Notifications;

/// <summary>
/// 設定中心「通知與提醒」分類的「通知」頁面：新郵件通知的全域開關、隱私選項與音效、行事曆提醒的開關，
/// 並在 Windows 關閉了 MailDesk 的通知時說明並提供開啟系統設定的連結。逐帳號的開關在帳號的詳細設定中。
/// </summary>
/// <remarks>變更立即保存，沒有「套用」按鈕。只能在介面執行緒上使用。</remarks>
public sealed class NotificationsPage : ObservableObject, ISettingsCenterPage
{
    /// <summary>頁面識別碼。</summary>
    public const string PageId = "notifications";

    /// <summary>可以搜尋的項目：全域開關。</summary>
    public const string EnabledItemId = "enabled";

    /// <summary>可以搜尋的項目：隱私選項。</summary>
    public const string PrivacyItemId = "privacy";

    /// <summary>可以搜尋的項目：音效。</summary>
    public const string SoundItemId = "sound";

    /// <summary>可以搜尋的項目：Windows 的通知設定。</summary>
    public const string SystemItemId = "system";

    /// <summary>可以搜尋的項目：行事曆提醒。</summary>
    public const string CalendarRemindersItemId = "calendarReminders";

    private static readonly StringTable Text = NotificationStrings.Table;

    private readonly INotificationSettings _settings;
    private readonly INotificationSystemState _system;
    private string? _message;

    /// <param name="settings">新郵件通知的設定。</param>
    /// <param name="system">Windows 目前是否允許 MailDesk 顯示通知，以及開啟系統的通知設定。</param>
    public NotificationsPage(INotificationSettings settings, INotificationSystemState system)
    {
        ArgumentNullException.ThrowIfNull(settings);
        ArgumentNullException.ThrowIfNull(system);
        _settings = settings;
        _system = system;
        OpenSystemSettingsCommand = new RelayCommand(OpenSystemSettings);
    }

    /// <summary>登錄時的資料：分類「通知與提醒」、順序 100、標題與可以搜尋的項目。</summary>
    public static SettingsCenterPageDescriptor Descriptor { get; } = new(
        PageId,
        SettingsCategory.NotificationsAndReminders,
        100,
        () => Text["PageTitle"],
        () =>
        [
            new SettingsSearchEntry(EnabledItemId, Text["EnabledItemTitle"], Text["EnabledItemDescription"], Keywords("EnabledItemKeywords")),
            new SettingsSearchEntry(PrivacyItemId, Text["PrivacyItemTitle"], Text["PrivacyItemDescription"], Keywords("PrivacyItemKeywords")),
            new SettingsSearchEntry(SoundItemId, Text["SoundItemTitle"], Text["SoundItemDescription"], Keywords("SoundItemKeywords")),
            new SettingsSearchEntry(CalendarRemindersItemId, Text["CalendarRemindersItemTitle"], Text["CalendarRemindersItemDescription"], Keywords("CalendarRemindersItemKeywords")),
            new SettingsSearchEntry(SystemItemId, Text["SystemItemTitle"], Text["SystemItemDescription"], Keywords("SystemItemKeywords")),
        ]);

    public string Id => PageId;

    /// <summary>顯示新郵件通知。</summary>
    public bool Enabled
    {
        get => _settings.Current.Enabled;
        set => Save(_settings.Current with { Enabled = value });
    }

    /// <summary>通知顯示寄件者、主旨與摘要。</summary>
    public bool IsSenderSubjectAndSummary
    {
        get => _settings.Current.Privacy == NotificationPrivacy.SenderSubjectAndSummary;
        set => SetPrivacy(value, NotificationPrivacy.SenderSubjectAndSummary);
    }

    /// <summary>通知只顯示寄件者。</summary>
    public bool IsSenderOnly
    {
        get => _settings.Current.Privacy == NotificationPrivacy.SenderOnly;
        set => SetPrivacy(value, NotificationPrivacy.SenderOnly);
    }

    /// <summary>通知只顯示「新郵件」與帳號名稱。</summary>
    public bool IsAccountOnly
    {
        get => _settings.Current.Privacy == NotificationPrivacy.AccountOnly;
        set => SetPrivacy(value, NotificationPrivacy.AccountOnly);
    }

    /// <summary>通知發出預設音效。</summary>
    public bool Sound
    {
        get => _settings.Current.Sound;
        set => Save(_settings.Current with { Sound = value });
    }

    /// <summary>以通知提醒行事曆中的事件。</summary>
    public bool CalendarReminders
    {
        get => _settings.Current.CalendarReminders;
        set => Save(_settings.Current with { CalendarReminders = value });
    }

    /// <summary>Windows 關閉了 MailDesk 的通知時的說明；沒有關閉時為 <see langword="null"/>。</summary>
    public string? SystemDisabledNote => _system.AreNotificationsAllowed ? null : Text["SystemDisabled"];

    /// <summary>開啟 Windows 的通知設定；只有在 Windows 關閉了通知時才需要。</summary>
    public IRelayCommand OpenSystemSettingsCommand { get; }

    /// <summary>上一個動作的結果；沒有時為 <see langword="null"/>。</summary>
    public string? Message
    {
        get => _message;
        private set => SetProperty(ref _message, value);
    }

    public Task LoadAsync()
    {
        OnPropertyChanged(nameof(SystemDisabledNote));
        return Task.CompletedTask;
    }

    public Task<bool> ConfirmLeaveAsync() => Task.FromResult(true);

    public void Dispose()
    {
    }

    private static string[] Keywords(string key) =>
        Text[key].Split(';', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);

    private void SetPrivacy(bool selected, NotificationPrivacy privacy)
    {
        if (selected)
        {
            Save(_settings.Current with { Privacy = privacy });
        }
    }

    private void OpenSystemSettings() =>
        Message = _system.OpenSystemSettings() ? null : Text["SystemSettingsFailed"];

    private void Save(NotificationPreferences preferences)
    {
        _settings.Save(preferences);
        OnPropertyChanged(nameof(Enabled));
        OnPropertyChanged(nameof(IsSenderSubjectAndSummary));
        OnPropertyChanged(nameof(IsSenderOnly));
        OnPropertyChanged(nameof(IsAccountOnly));
        OnPropertyChanged(nameof(Sound));
        OnPropertyChanged(nameof(CalendarReminders));
    }
}
