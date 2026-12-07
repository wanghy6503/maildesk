using System.Globalization;
using MailDesk.Core.Mailbox;
using MailDesk.Core.Notifications;
using MailDesk.Presentation.Localization;

namespace MailDesk.Presentation.Notifications;

/// <summary>決定通知的當下的環境。</summary>
/// <param name="Preferences">使用者的設定。</param>
/// <param name="IsRestoreHeld">處於還原後的暫停；暫停中不顯示通知。</param>
/// <param name="IsSuppressed">
/// 這次執行完全不顯示通知：以範例資料執行，或以無人值守啟動。
/// </param>
public sealed record NotificationConditions(NotificationPreferences Preferences, bool IsRestoreHeld, bool IsSuppressed);

/// <summary>
/// 新郵件通知的政策：哪些郵件要通知、幾則通知、每則顯示什麼。純邏輯，只依輸入計算，不讀寫任何狀態。
/// </summary>
/// <remarks>
/// <para>
/// 郵件要通知的條件：在帳號的收件匣（使用標籤的帳號是帶收件匣標籤）、未讀、寄件者不是帳號的任何寄件身分、
/// 帳號的通知開啟、全域的通知開啟，而且不在還原後的暫停期間。
/// 「本次執行開始之後才到達」由呼叫端保證：只有訂閱期間收到的新到達郵件會送進來。
/// </para>
/// <para>
/// 到達後等 <see cref="ArrivalDelay"/> 再判斷由呼叫端負責，讓同一批到達的郵件的規則先處理完；
/// 規則把郵件移出收件匣或標為已讀時，這裡讀到的事實就已經不符合條件。
/// </para>
/// </remarks>
public static class NewMailNotificationPolicy
{
    /// <summary>到達之後等這麼久再判斷，讓規則先處理同一批郵件。</summary>
    public static readonly TimeSpan ArrivalDelay = TimeSpan.FromSeconds(1);

    /// <summary>同一批中達到這個封數時合併成一則通知。</summary>
    public const int MergeThreshold = 5;

    /// <summary>合併的通知最多列出這麼多位寄件者。</summary>
    public const int MergedSenders = 3;

    private static readonly StringTable Text = NotificationStrings.Table;

    /// <summary>
    /// 決定一批同時到達的郵件要顯示哪些通知。
    /// </summary>
    /// <param name="facts">這一批郵件在判斷當下的事實，依到達的順序；不符合條件的會被濾掉。</param>
    /// <param name="conditions">設定、還原後的暫停與這次執行是否完全不顯示通知。</param>
    /// <param name="conversion">主旨與摘要的台灣繁體顯示的轉換。</param>
    /// <returns>要顯示的通知，依到達的順序；沒有郵件符合條件時是空的。</returns>
    public static IReadOnlyList<NewMailNotification> Decide(
        IReadOnlyList<NewMailFacts> facts,
        NotificationConditions conditions,
        INotificationTextConversion conversion)
    {
        ArgumentNullException.ThrowIfNull(facts);
        ArgumentNullException.ThrowIfNull(conditions);
        ArgumentNullException.ThrowIfNull(conversion);
        NewMailFacts[] wanted = [.. facts.Where(message => Qualifies(message, conditions))];
        if (wanted.Length == 0)
        {
            return [];
        }

        bool sound = conditions.Preferences.Sound;
        NotificationPrivacy privacy = conditions.Preferences.Privacy;
        return wanted.Length >= MergeThreshold
            ? [Merged(wanted, privacy, sound)]
            : [.. wanted.Select(message => Single(message, privacy, sound, conversion))];
    }

    /// <summary>
    /// 一封已經顯示通知的郵件是否還要留著通知：被讀取、移出收件匣或刪除（事實已讀不到）時不留。
    /// 設定之後被關閉不移除已經顯示的通知：使用者看到的是當時成立的事實。
    /// </summary>
    public static bool StillShown(NewMailFacts facts)
    {
        ArgumentNullException.ThrowIfNull(facts);
        return facts.IsUnread && facts.IsInInbox;
    }

    private static bool Qualifies(NewMailFacts facts, NotificationConditions conditions) =>
        !conditions.IsSuppressed
        && !conditions.IsRestoreHeld
        && conditions.Preferences.Enabled
        && conditions.Preferences.IsEnabledFor(facts.Account)
        && !facts.IsLocalArchive
        && facts.IsInInbox
        && facts.IsUnread
        && !facts.IsFromOwnIdentity;

    private static NewMailNotification Single(
        NewMailFacts facts,
        NotificationPrivacy privacy,
        bool sound,
        INotificationTextConversion conversion)
    {
        string sender = NotificationText.SenderName(facts.Sender);
        if (sender.Length == 0)
        {
            sender = Text["UnknownSender"];
        }

        (string title, string[] body) = privacy switch
        {
            NotificationPrivacy.AccountOnly => (Text["NewMail"], new[] { facts.AccountName }),
            NotificationPrivacy.SenderOnly => (sender, [facts.AccountName]),
            _ => (sender, SubjectAndSummary(facts, conversion)),
        };

        List<NotificationAction> actions = [new NotificationAction(NotificationActions.MarkRead, Text["Action.MarkRead"])];
        if (facts.SupportsArchive)
        {
            actions.Add(new NotificationAction(NotificationActions.Archive, Text["Action.Archive"]));
        }

        return new NewMailNotification(
            SingleTag(facts.Message),
            [facts.Message],
            facts.Account,
            new MailboxView(facts.InboxIsLabel ? MailboxViewKind.Label : MailboxViewKind.Folder, facts.Account, facts.Inbox),
            facts.Thread,
            title,
            body,
            actions,
            sound);
    }

    private static string[] SubjectAndSummary(NewMailFacts facts, INotificationTextConversion conversion)
    {
        string subject = NotificationText.CleanSubject(facts.Subject);
        subject = subject.Length > 0 ? conversion.Convert(facts.Account, subject) : Text["NoSubject"];
        string summary = facts.Snippet is { Length: > 0 } snippet
            ? NotificationText.Summarize(conversion.Convert(facts.Account, snippet))
            : string.Empty;
        return summary.Length > 0 ? [subject, summary] : [subject];
    }

    private static NewMailNotification Merged(NewMailFacts[] facts, NotificationPrivacy privacy, bool sound)
    {
        // 隱私選項是「只有『新郵件』與帳號名稱」時，合併的通知也只列出帳號名稱，不列出寄件者
        IEnumerable<string> names = privacy == NotificationPrivacy.AccountOnly
            ? facts.Select(message => message.AccountName).Distinct(StringComparer.Ordinal)
            : facts.Select(message => NotificationText.SenderName(message.Sender))
                .Select(name => name.Length > 0 ? name : Text["UnknownSender"])
                .Distinct(StringComparer.Ordinal);
        return new NewMailNotification(
            MergedTag(facts[0].Message),
            [.. facts.Select(message => message.Message)],
            Account: null,
            Inbox: null,
            Thread: null,
            Text.Format("Merged.Title", facts.Length),
            [NotificationText.Join(names.Take(MergedSenders))],
            [],
            sound);
    }

    /// <summary>單封通知的識別字：同一封郵件再次送進來時取代原本的通知，不會出現兩則。</summary>
    internal static string SingleTag(MessageId message) =>
        "m" + message.Value.ToString(CultureInfo.InvariantCulture);

    /// <summary>合併的通知的識別字，以這一批第一封郵件的識別碼組成。</summary>
    internal static string MergedTag(MessageId first) =>
        "g" + first.Value.ToString(CultureInfo.InvariantCulture);
}
