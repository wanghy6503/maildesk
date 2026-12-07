using MailDesk.Core.Snooze;
using MailDesk.Presentation.Settings.Center;

namespace MailDesk.Presentation.Settings.Pages;

/// <summary>
/// 設定中心「通知與提醒」的「稍後處理」頁：稍後處理期間收到別人的新郵件時提早喚回（只存在這台電腦）。
/// 以範例資料啟動時沒有稍後處理，項目顯示為停用並說明。
/// </summary>
public sealed class SnoozePage : SettingsPage
{
    public const string PageId = "snooze";

    public const string WakeOnReplyItem = "wakeOnReply";

    private readonly ISnoozeService? _snooze;

    /// <param name="snooze">稍後處理的服務（設定的擁有者）；以範例資料啟動時沒有。</param>
    /// <param name="reportFailure">非預期的失敗（記錄用）。</param>
    public SnoozePage(ISnoozeService? snooze, Action<Exception>? reportFailure = null)
        : base(null, reportFailure)
    {
        _snooze = snooze;
    }

    /// <summary>分類「通知與提醒」、順序 200（通知之後）。</summary>
    public static SettingsCenterPageDescriptor Descriptor { get; } = new(
        PageId,
        SettingsCategory.NotificationsAndReminders,
        200,
        () => SettingsStrings.Get("Snooze.Page"),
        () => [Entry(WakeOnReplyItem, "Snooze.WakeOnReply")]);

    public override string Id => PageId;

    /// <summary>可以設定（以範例資料啟動時不行）。</summary>
    public bool Available => _snooze is not null;

    /// <summary>不能設定時的說明；可以設定時為 <see langword="null"/>。</summary>
    public string? Note => _snooze is null ? SampleDataUnavailableText : null;

    /// <summary>收到別人的新郵件時提早喚回。</summary>
    public bool WakeOnReply
    {
        get => _snooze?.WakesOnReply ?? false;
        set
        {
            if (_snooze is { } snooze && snooze.WakesOnReply != value)
            {
                Run(() => snooze.SetWakesOnReply(value));
                OnPropertyChanged(nameof(WakeOnReply));
            }
        }
    }
}
