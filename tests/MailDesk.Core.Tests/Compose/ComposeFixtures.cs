using System.Globalization;
using MailDesk.Core.Compose;
using MailDesk.Core.Mailbox;

namespace MailDesk.Core.Tests.Compose;

/// <summary>撰寫測試共用的資料：兩個帳號、各自的身分，以及建立來源郵件的方法。</summary>
internal static class ComposeFixtures
{
    public static readonly AccountId Work = new(1);
    public static readonly AccountId Home = new(2);

    public static readonly SendingIdentity WorkAccount = new(new IdentityId(10), Work, "me@example.com", "Me", null, new SignatureId(100), true, 0, 1);
    public static readonly SendingIdentity WorkAlias = new(new IdentityId(11), Work, "sales@example.com", "Sales Team", null, null, false, 1, 1);
    public static readonly SendingIdentity WorkSupport = new(new IdentityId(12), Work, "support@example.com", "Help Desk", null, null, false, 2, 1);
    public static readonly SendingIdentity HomeAccount = new(new IdentityId(20), Home, "me@example.org", "Me at home", null, null, true, 0, 1);

    public static readonly IReadOnlyList<SendingIdentity> AllIdentities = [WorkAccount, WorkAlias, WorkSupport, HomeAccount];

    public static MyAddresses Me => MyAddresses.From(AllIdentities);

    public static readonly ComposeFormatting English = new(
        "On {0}, {1} wrote:",
        "---------- Forwarded message ----------",
        "From",
        "Date",
        "Subject",
        "To",
        "Cc",
        "yyyy-MM-dd HH:mm",
        CultureInfo.InvariantCulture,
        TimeZoneInfo.CreateCustomTimeZone("Test+8", TimeSpan.FromHours(8), "Test+8", "Test+8"),
        "message");

    public static EmailAddress A(string address, string? name = null) => new(name, address);

    public static SourceMessage Source(
        EmailAddress? from = null,
        IReadOnlyList<EmailAddress>? to = null,
        IReadOnlyList<EmailAddress>? cc = null,
        IReadOnlyList<EmailAddress>? replyTo = null,
        string subject = "Quarterly report",
        string? messageId = "<source@example.net>",
        IReadOnlyList<string>? references = null,
        AccountId? account = null) =>
        new(
            new MessageId(500),
            new ThreadId(70),
            account ?? Work,
            messageId,
            references ?? [],
            from ?? A("alice@example.net", "Alice"),
            to ?? [A("me@example.com", "Me")],
            cc ?? [],
            replyTo ?? [],
            subject,
            new DateTimeOffset(2026, 3, 4, 1, 30, 0, TimeSpan.Zero));

    public static string[] Addresses(IEnumerable<EmailAddress> addresses) => [.. addresses.Select(address => address.Address)];
}
