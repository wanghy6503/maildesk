using System.Xml.Linq;
using MailDesk.Core.Mailbox;
using MailDesk.Core.Notifications;
using MailDesk.Presentation.Notifications;

namespace MailDesk.Presentation.Tests.Notifications;

/// <summary>
/// 新郵件通知的政策：哪些郵件要通知、一則還是合併、每則顯示什麼，以及已顯示的通知什麼時候要移除。
/// </summary>
public sealed class NewMailNotificationPolicyTests
{
    private static readonly NotificationPreferences AllOn = NotificationPreferences.Default;

    private readonly FakeNotificationTextConversion _conversion = new();

    [Fact]
    public void A_new_unread_message_in_the_inbox_from_someone_else_is_notified()
    {
        NewMailNotification notification = Assert.Single(Decide([NotificationFacts.New()]));

        Assert.Equal("m1", notification.Tag);
        Assert.Equal([new MessageId(1)], notification.Messages);
        Assert.Equal(NotificationFacts.Account, notification.Account);
        Assert.Equal(new ThreadId(100), notification.Thread);
        Assert.False(notification.IsMerged);
        Assert.True(notification.Sound);
    }

    [Fact]
    public void A_message_that_is_no_longer_in_the_inbox_or_no_longer_unread_is_not_notified()
    {
        Assert.Empty(Decide([NotificationFacts.New(isInInbox: false)]));
        Assert.Empty(Decide([NotificationFacts.New(isUnread: false)]));
    }

    [Fact]
    public void A_message_the_account_sent_itself_is_not_notified()
    {
        Assert.Empty(Decide([NotificationFacts.New(isFromOwnIdentity: true)]));
    }

    [Fact]
    public void The_local_archive_is_never_notified_even_when_importing_writes_new_arrivals()
    {
        Assert.Empty(Decide([NotificationFacts.New(isLocalArchive: true)]));
    }

    [Fact]
    public void The_global_switch_and_the_switch_of_that_account_both_have_to_be_on()
    {
        Assert.Empty(Decide([NotificationFacts.New()], AllOn with { Enabled = false }));

        var off = AllOn with
        {
            Accounts = new Dictionary<string, bool> { [NotificationPreferences.Key(NotificationFacts.Account)] = false },
        };
        Assert.Empty(Decide([NotificationFacts.New()], off));

        // 另一個帳號的開關不影響這個帳號
        var other = AllOn with { Accounts = new Dictionary<string, bool> { ["999"] = false } };
        Assert.Single(Decide([NotificationFacts.New()], other));
    }

    [Fact]
    public void Nothing_is_notified_during_the_hold_after_a_restore_or_when_this_run_shows_no_notifications()
    {
        Assert.Empty(Decide([NotificationFacts.New()], AllOn, isRestoreHeld: true));
        Assert.Empty(Decide([NotificationFacts.New()], AllOn, isSuppressed: true));
    }

    [Fact]
    public void Up_to_four_messages_get_one_notification_each_in_the_order_they_arrived()
    {
        IReadOnlyList<NewMailNotification> notifications = Decide(
            [.. Enumerable.Range(1, 4).Select(index => NotificationFacts.New(message: index, thread: 100 + index))]);

        Assert.Equal(4, notifications.Count);
        Assert.Equal(["m1", "m2", "m3", "m4"], notifications.Select(notification => notification.Tag));
    }

    [Fact]
    public void Five_messages_become_one_merged_notification_that_lists_the_first_three_senders()
    {
        IReadOnlyList<NewMailNotification> notifications = Decide(
        [
            .. Enumerable.Range(1, 5).Select(index =>
                NotificationFacts.New(message: index, thread: 100 + index, senderName: "Sender" + index)),
        ]);

        NewMailNotification merged = Assert.Single(notifications);
        Assert.True(merged.IsMerged);
        Assert.Equal("g1", merged.Tag);
        Assert.Equal(5, merged.Messages.Count);
        Assert.Null(merged.Account);
        Assert.Null(merged.Inbox);
        Assert.Equal(NotificationStrings.Get("Merged.Title").Replace("{0}", "5", StringComparison.Ordinal), merged.Title);
        string senders = Assert.Single(merged.Body);
        Assert.Equal("Sender1" + NotificationStrings.Get("ListSeparator") + "Sender2" + NotificationStrings.Get("ListSeparator") + "Sender3", senders);

        // 合併的通知只有按它本身的開啟，沒有按鈕
        Assert.Empty(merged.Actions);
    }

    [Fact]
    public void Only_the_messages_that_still_qualify_are_counted_towards_the_merge()
    {
        // 規則在這一秒內把其中兩封移出收件匣或標為已讀：剩下三封，所以不合併
        IReadOnlyList<NewMailNotification> notifications = Decide(
        [
            NotificationFacts.New(message: 1, thread: 101),
            NotificationFacts.New(message: 2, thread: 102, isInInbox: false),
            NotificationFacts.New(message: 3, thread: 103, isUnread: false),
            NotificationFacts.New(message: 4, thread: 104),
            NotificationFacts.New(message: 5, thread: 105),
        ]);

        Assert.Equal(["m1", "m4", "m5"], notifications.Select(notification => notification.Tag));
    }

    [Fact]
    public void A_single_notification_shows_the_sender_the_subject_and_the_summary_by_default()
    {
        NewMailNotification notification = Assert.Single(Decide([NotificationFacts.New(subject: "會議紀錄", snippet: "明天見")]));

        Assert.Equal("Alice", notification.Title);
        Assert.Equal(["[轉]會議紀錄", "[轉]明天見"], notification.Body);
        Assert.Equal(["會議紀錄", "明天見"], _conversion.Converted);
    }

    [Fact]
    public void The_sender_only_option_shows_the_sender_and_the_account_name_and_converts_nothing()
    {
        NewMailNotification notification = Assert.Single(
            Decide([NotificationFacts.New(accountName: "Work")], AllOn with { Privacy = NotificationPrivacy.SenderOnly }));

        Assert.Equal("Alice", notification.Title);
        Assert.Equal(["Work"], notification.Body);
        Assert.Empty(_conversion.Converted);
    }

    [Fact]
    public void The_account_only_option_shows_new_mail_and_the_account_name()
    {
        NewMailNotification notification = Assert.Single(
            Decide([NotificationFacts.New(accountName: "Work")], AllOn with { Privacy = NotificationPrivacy.AccountOnly }));

        Assert.Equal(NotificationStrings.Get("NewMail"), notification.Title);
        Assert.Equal(["Work"], notification.Body);
    }

    [Fact]
    public void The_account_only_option_also_keeps_the_senders_out_of_a_merged_notification()
    {
        IReadOnlyList<NewMailNotification> notifications = Decide(
            [.. Enumerable.Range(1, 5).Select(index => NotificationFacts.New(message: index, thread: 100 + index, accountName: "Work"))],
            AllOn with { Privacy = NotificationPrivacy.AccountOnly });

        NewMailNotification merged = Assert.Single(notifications);
        Assert.Equal(["Work"], merged.Body);
    }

    [Fact]
    public void A_message_without_a_subject_says_so_and_one_without_a_downloaded_body_has_no_summary()
    {
        NewMailNotification notification = Assert.Single(Decide([NotificationFacts.New(subject: "  ", snippet: null)]));

        Assert.Equal([NotificationStrings.Get("NoSubject")], notification.Body);
    }

    [Fact]
    public void A_sender_without_a_display_name_shows_the_address_and_one_without_either_is_named_as_unknown()
    {
        NewMailNotification named = Assert.Single(Decide([NotificationFacts.New(senderName: "")]));
        Assert.Equal("alice@example.com", named.Title);

        NewMailNotification unknown = Assert.Single(Decide([NotificationFacts.New(senderName: "", senderAddress: "")]));
        Assert.Equal(NotificationStrings.Get("UnknownSender"), unknown.Title);
    }

    [Fact]
    public void The_subject_loses_its_control_characters_and_repeated_spaces()
    {
        Assert.Equal("One Two Three", NotificationText.CleanSubject("  One\r\n\tTwo   Three  "));
    }

    [Fact]
    public void The_summary_is_the_first_hundred_and_twenty_characters_and_never_splits_a_character()
    {
        Assert.Equal(120, NotificationText.SummaryLength);
        Assert.Equal(120, NotificationText.Summarize(new string('a', 200)).Length);
        Assert.Equal(new string('a', 100), NotificationText.Summarize(new string('a', 100)));

        // 第 120 個字元是一個代理對的前半：截在它之前，不留下半個字元
        string pairs = new string('a', 119) + "\U0001F600" + new string('b', 10);
        Assert.Equal(119, NotificationText.Summarize(pairs).Length);
    }

    [Fact]
    public void An_archive_action_is_offered_only_when_the_account_has_somewhere_to_archive_to()
    {
        NewMailNotification supported = Assert.Single(Decide([NotificationFacts.New()]));
        Assert.Equal(
            [NotificationActions.MarkRead, NotificationActions.Archive],
            supported.Actions.Select(action => action.Id));

        NewMailNotification unsupported = Assert.Single(Decide([NotificationFacts.New(supportsArchive: false)]));
        Assert.Equal([NotificationActions.MarkRead], unsupported.Actions.Select(action => action.Id));
    }

    [Fact]
    public void A_label_using_account_points_the_notification_at_its_inbox_label()
    {
        NewMailNotification labels = Assert.Single(Decide([NotificationFacts.New(inboxIsLabel: true)]));
        Assert.Equal(MailboxViewKind.Label, labels.Inbox!.Kind);
        Assert.Equal(NotificationFacts.Inbox, labels.Inbox.Folder);

        NewMailNotification folders = Assert.Single(Decide([NotificationFacts.New()]));
        Assert.Equal(MailboxViewKind.Folder, folders.Inbox!.Kind);
    }

    [Fact]
    public void Turning_the_sound_off_makes_the_notification_silent()
    {
        NewMailNotification notification = Assert.Single(Decide([NotificationFacts.New()], AllOn with { Sound = false }));
        Assert.False(notification.Sound);
    }

    [Fact]
    public void Every_piece_of_text_is_escaped_when_the_notification_becomes_xml()
    {
        NewMailNotification notification = Assert.Single(
            Decide([NotificationFacts.New(senderName: "A & B", subject: "<script>", snippet: "\"quoted\"")]));

        string xml = NotificationToastXml.Build(notification);

        Assert.DoesNotContain("<script>", xml, StringComparison.Ordinal);
        XElement toast = XElement.Parse(xml);
        Assert.Equal(
            ["A & B", "[轉]<script>", "[轉]\"quoted\""],
            toast.Element("visual")!.Element("binding")!.Elements("text").Select(text => text.Value));
    }

    [Fact]
    public void The_notification_xml_carries_no_images_so_nothing_remote_is_fetched()
    {
        string xml = NotificationToastXml.Build(Assert.Single(Decide([NotificationFacts.New()])));

        XElement toast = XElement.Parse(xml);
        Assert.Empty(toast.Descendants("image"));
        Assert.Empty(toast.Elements("audio"));
    }

    [Fact]
    public void A_silent_notification_says_so_in_its_xml()
    {
        string xml = NotificationToastXml.Build(Assert.Single(Decide([NotificationFacts.New()], AllOn with { Sound = false })));

        Assert.Equal("true", XElement.Parse(xml).Element("audio")!.Attribute("silent")!.Value);
    }

    [Fact]
    public void A_shown_notification_stays_until_its_message_is_read_or_leaves_the_inbox()
    {
        Assert.True(NewMailNotificationPolicy.StillShown(NotificationFacts.New()));
        Assert.False(NewMailNotificationPolicy.StillShown(NotificationFacts.New(isUnread: false)));
        Assert.False(NewMailNotificationPolicy.StillShown(NotificationFacts.New(isInInbox: false)));
    }

    private IReadOnlyList<NewMailNotification> Decide(
        NewMailFacts[] facts,
        NotificationPreferences? preferences = null,
        bool isRestoreHeld = false,
        bool isSuppressed = false) =>
        NewMailNotificationPolicy.Decide(
            facts,
            new NotificationConditions(preferences ?? AllOn, isRestoreHeld, isSuppressed),
            _conversion);
}
