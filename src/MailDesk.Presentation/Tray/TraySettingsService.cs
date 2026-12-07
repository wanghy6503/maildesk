using MailDesk.Core.Settings;

namespace MailDesk.Presentation.Tray;

/// <summary>
/// 系統匣與工作列偏好的擁有者：讀取目前的值、保存變更，並在變更後引發 <see cref="Changed"/>。
/// 設定中心的頁面、系統匣圖示、工作列徽章與關閉主視窗的行為都只經由它取得設定。
/// </summary>
/// <remarks>只能在介面執行緒上使用。</remarks>
public sealed class TraySettingsService
{
    private readonly ISettingsStore _settings;
    private TrayPreferences _current;

    /// <param name="settings">設定的讀寫；建立時讀入一次，之後每次變更都寫回。</param>
    public TraySettingsService(ISettingsStore settings)
    {
        ArgumentNullException.ThrowIfNull(settings);
        _settings = settings;
        _current = settings.Read(TrayPreferences.SectionName, TrayPreferences.Default) ?? TrayPreferences.Default;
    }

    /// <summary>任何一項偏好改變之後引發。</summary>
    public event EventHandler? Changed;

    /// <summary>目前的偏好。</summary>
    public TrayPreferences Current => _current;

    /// <summary>系統匣是否顯示圖示。</summary>
    public bool IsIconVisible => _current.ShowIcon;

    /// <summary>
    /// 關閉主視窗時是不是縮到系統匣。只有在圖示顯示時才可能；圖示關閉時關閉主視窗一律結束應用程式。
    /// </summary>
    public bool MinimisesToTrayOnClose => _current is { ShowIcon: true, CloseMainWindow: CloseMainWindowBehaviour.MinimiseToTray };

    /// <summary>徽章與提示文字的未讀計數定義。</summary>
    public UnreadBadgeSource BadgeCount => _current.BadgeCount;

    /// <summary>設定系統匣是否顯示圖示。</summary>
    public void SetShowIcon(bool show) => Update(_current with { ShowIcon = show });

    /// <summary>設定關閉主視窗時的行為。</summary>
    public void SetCloseMainWindow(CloseMainWindowBehaviour behaviour) => Update(_current with { CloseMainWindow = behaviour });

    /// <summary>設定徽章與提示文字的未讀計數定義。</summary>
    public void SetBadgeCount(UnreadBadgeSource source) => Update(_current with { BadgeCount = source });

    /// <summary>
    /// 主視窗第一次縮到系統匣時呼叫：第一次回傳 <see langword="true"/>（呼叫端顯示「仍在執行」的說明）並記住已顯示，
    /// 之後都回傳 <see langword="false"/>。
    /// </summary>
    public bool TakeRunningInTrayNotice()
    {
        if (_current.RunningInTrayNoticeShown)
        {
            return false;
        }

        Update(_current with { RunningInTrayNoticeShown = true });
        return true;
    }

    private void Update(TrayPreferences updated)
    {
        if (updated == _current)
        {
            return;
        }

        _current = updated;
        _settings.Write(TrayPreferences.SectionName, updated);
        Changed?.Invoke(this, EventArgs.Empty);
    }
}
