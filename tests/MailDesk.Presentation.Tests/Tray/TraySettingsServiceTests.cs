using MailDesk.Presentation.Tests.Shell;
using MailDesk.Presentation.Tray;

namespace MailDesk.Presentation.Tests.Tray;

/// <summary>系統匣偏好的擁有者：預設值、保存、變更事件，以及「只在圖示顯示時才縮到系統匣」。</summary>
public sealed class TraySettingsServiceTests
{
    private readonly InMemorySettingsStore _store = new();

    [Fact]
    public void By_default_the_icon_is_shown_and_closing_the_main_window_minimises_to_the_tray()
    {
        var settings = new TraySettingsService(_store);

        Assert.True(settings.IsIconVisible);
        Assert.Equal(CloseMainWindowBehaviour.MinimiseToTray, settings.Current.CloseMainWindow);
        Assert.Equal(UnreadBadgeSource.InboxUnread, settings.BadgeCount);
        Assert.True(settings.MinimisesToTrayOnClose);
        Assert.False(settings.Current.RunningInTrayNoticeShown);

        // 讀取預設值不寫入設定檔
        Assert.False(_store.Writes.ContainsKey(TrayPreferences.SectionName));
    }

    [Fact]
    public void Closing_the_main_window_exits_whenever_the_tray_icon_is_off()
    {
        var settings = new TraySettingsService(_store);

        settings.SetShowIcon(false);

        Assert.False(settings.MinimisesToTrayOnClose);

        // 偏好本身沒有改變：重新開啟圖示之後又回到縮到系統匣
        Assert.Equal(CloseMainWindowBehaviour.MinimiseToTray, settings.Current.CloseMainWindow);
        settings.SetShowIcon(true);
        Assert.True(settings.MinimisesToTrayOnClose);
    }

    [Fact]
    public void Every_change_is_saved_once_and_raises_the_changed_event()
    {
        var settings = new TraySettingsService(_store);
        int changes = 0;
        settings.Changed += (_, _) => changes++;

        settings.SetCloseMainWindow(CloseMainWindowBehaviour.Exit);
        settings.SetBadgeCount(UnreadBadgeSource.None);

        // 同樣的值不再寫入，也不再引發事件
        settings.SetCloseMainWindow(CloseMainWindowBehaviour.Exit);

        Assert.Equal(2, changes);
        Assert.Equal(2, _store.Writes[TrayPreferences.SectionName]);
        Assert.Equal(CloseMainWindowBehaviour.Exit, new TraySettingsService(_store).Current.CloseMainWindow);
        Assert.Equal(UnreadBadgeSource.None, new TraySettingsService(_store).BadgeCount);
    }

    [Fact]
    public void The_notice_that_MailDesk_is_still_running_is_shown_once_and_remembered()
    {
        var settings = new TraySettingsService(_store);

        Assert.True(settings.TakeRunningInTrayNotice());
        Assert.False(settings.TakeRunningInTrayNotice());

        // 下次啟動也不再顯示
        Assert.False(new TraySettingsService(_store).TakeRunningInTrayNotice());
    }
}
