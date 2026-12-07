using MailDesk.Core.Mailbox;
using MailDesk.Desktop.Integration;
using MailDesk.Desktop.Notifications;
using MailDesk.Presentation.Notifications;
using Microsoft.Extensions.Logging.Abstractions;

namespace MailDesk.WebView.Tests.Integration;

/// <summary>
/// 新郵件通知在真實系統上的驗證：寫入這位使用者真正的應用程式識別註冊、顯示一則真正的通知，最後移除通知與註冊。
/// 會在這台電腦上顯示通知並寫入註冊，只在使用者在場時明確執行。
/// </summary>
public sealed class NotificationSystemTests
{
    [Fact(Explicit = true)]
    public void Showing_a_real_notification_puts_it_in_the_notification_centre_and_removing_it_cleans_up()
    {
        string executable = Path.ChangeExtension(typeof(WindowsNotificationPresenter).Assembly.Location, ".exe");
        string profile = Path.Combine(Path.GetTempPath(), "MailDesk.SystemTests", Guid.NewGuid().ToString("N"));
        var identity = new AppIdentity(
            executable,
            profile,
            Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "MailDesk"));
        var registry = new WindowsUserRegistry(string.Empty);
        var registration = new AppUserModelRegistration(registry, identity, NullLogger<AppUserModelRegistration>.Instance);
        if (registry.KeyExists(registration.Key))
        {
            Assert.Skip("This profile already has a notification identity on this computer; the test would replace it.");
        }

        using var presenter = new WindowsNotificationPresenter(
            identity,
            registration,
            _ => true,
            NullLogger<WindowsNotificationPresenter>.Instance);
        try
        {
            presenter.Show(new NewMailNotification(
                "m1",
                [new MessageId(1)],
                new AccountId(1),
                new MailboxView(MailboxViewKind.UnifiedInbox),
                new ThreadId(1),
                "Alice",
                ["Subject", "Summary"],
                [new NotificationAction(NotificationActions.MarkRead, "Mark as read")],
                Sound: true));

            // 使用者在場時確認：通知出現、顯示的名稱是 MailDesk，而且 Windows 允許 MailDesk 的通知
            Assert.True(presenter.AreNotificationsAllowed);
            Assert.Equal("MailDesk", registry.GetString(registration.Key, AppUserModelRegistration.DisplayNameValue));

            presenter.RemoveAll();
        }
        finally
        {
            registration.Remove();
        }
    }
}
