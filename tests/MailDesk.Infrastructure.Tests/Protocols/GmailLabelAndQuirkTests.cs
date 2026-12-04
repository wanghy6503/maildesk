using MailDesk.Infrastructure.Protocols;
using MailDesk.Infrastructure.Protocols.Imap;

namespace MailDesk.Infrastructure.Tests.Protocols;

public sealed class GmailLabelAndQuirkTests
{
    public static TheoryData<string, GmailLabelKind, GmailSystemLabel?, string?> Labels => new()
    {
        { "\\Inbox", GmailLabelKind.System, GmailSystemLabel.Inbox, null },
        { "\\INBOX", GmailLabelKind.System, GmailSystemLabel.Inbox, null },
        { "\\Sent", GmailLabelKind.System, GmailSystemLabel.Sent, null },
        { "\\Draft", GmailLabelKind.System, GmailSystemLabel.Drafts, null },
        { "\\Important", GmailLabelKind.System, GmailSystemLabel.Important, null },
        { "\\Starred", GmailLabelKind.Skipped, null, null },
        { "\\Trash", GmailLabelKind.Skipped, null, null },
        { "\\Spam", GmailLabelKind.Skipped, null, null },
        { "Receipts", GmailLabelKind.Named, null, "Receipts" },
        { "專案", GmailLabelKind.Named, null, "專案" },
        { "Clients/North", GmailLabelKind.Named, null, "Clients/North" },

        // 只有反斜線開頭的系統值才是系統標籤；與它們同名的使用者標籤是一般的標籤
        { "Inbox", GmailLabelKind.Named, null, "Inbox" },
        { "Important", GmailLabelKind.Named, null, "Important" },
    };

    public static TheoryData<string, string?, bool, bool, bool> Quirks => new()
    {
        { "imap.mail.me.com", "* OK [CAPABILITY IMAP4rev1] ready", true, false, false },
        { "p02-imap.mail.me.com.", null, true, false, false },
        { "IMAP.MAIL.ME.COM", null, true, false, false },
        { "mail.me.com", null, false, false, false },
        { "imap.mail.me.com.example.net", null, false, false, false },
        { "imap.mail.yahoo.com", null, false, false, true },
        { "imap.163.com", "* OK Coremail System IMap Server Ready(10.0.0.1)", false, true, false },
        { "imap.example.com", "* OK coremail ready", false, true, false },
        { "imap.gmail.com", "* OK Gimap ready for requests", false, false, false },
        { "127.0.0.1", "* OK [CAPABILITY IMAP4rev1 IDLE] Dovecot ready.", false, false, false },
    };

    [Theory]
    [MemberData(nameof(Labels))]
    public void Gmail_label_values_are_system_labels_skipped_values_or_label_paths(string value, GmailLabelKind kind, GmailSystemLabel? systemLabel, string? path)
    {
        GmailLabel label = GmailLabel.Classify(value);

        Assert.Equal(value, label.Value);
        Assert.Equal(kind, label.Kind);
        Assert.Equal(systemLabel, label.SystemLabel);
        Assert.Equal(path, label.Path);
    }

    [Theory]
    [InlineData("INBOX", true, "\\Inbox")]
    [InlineData("Receipts", false, "Receipts")]
    [InlineData("專案", false, "專案")]
    [InlineData("Clients/North", false, "Clients/North")]
    [InlineData("Inbox", false, "Inbox")]
    public void A_label_is_stored_as_the_inbox_system_label_or_its_path_and_reads_back_as_the_same_label(string path, bool inbox, string expected)
    {
        string value = GmailLabel.StoreValue(path, inbox);
        GmailLabel readBack = GmailLabel.Classify(value);

        Assert.Equal(expected, value);
        Assert.Equal(inbox ? GmailSystemLabel.Inbox : null, readBack.SystemLabel);
        Assert.Equal(inbox ? null : path, readBack.Path);
    }

    [Theory]
    [MemberData(nameof(Quirks))]
    public void Quirks_are_detected_from_the_incoming_host_and_the_greeting(
        string host, string? greeting, bool disableQuickResync, bool sendClientId, bool unreliableCopyUid)
    {
        ServerQuirks quirks = ServerQuirks.Detect(host, greeting);

        Assert.Equal(disableQuickResync, quirks.DisableQuickResync);
        Assert.Equal(sendClientId, quirks.SendClientId);
        Assert.Equal(unreliableCopyUid, quirks.UnreliableCopyUid);
    }
}
