using System.Text;
using MailDesk.Core.Accounts;
using MailDesk.Core.Sync;
using MailDesk.Infrastructure.Protocols.Imap;
using MailDesk.Infrastructure.Storage.Mail;
using MailDesk.ProtocolTesting.Replay;

namespace MailDesk.Integration.Tests.Protocols;

/// <summary>
/// 重播腳本中的 Gmail 風格對話：XOAUTH2 驗證（成功與權杖被拒）、使用標籤的帳號的資料夾與標籤分類，
/// 以及 X-GM-MSGID、X-GM-THRID、X-GM-LABELS 的解讀。帳號、權杖與識別碼都是虛構的。
/// </summary>
public sealed class ImapGmailReplayTests
{
    private const string Address = "alice@example.com";
    private const string Token = "fictional-access-token";

    private const string Greeting =
        """
        S: * OK Gimap ready for requests from 192.0.2.10 h7mb1234567abc
        C: <tag> CAPABILITY
        S: * CAPABILITY IMAP4rev1 UNSELECT IDLE NAMESPACE QUOTA ID XLIST CHILDREN X-GM-EXT-1 XYZZY SASL-IR AUTH=XOAUTH2 AUTH=PLAIN AUTH=PLAIN-CLIENTTOKEN AUTH=OAUTHBEARER
        S: <tag> OK Thats all she wrote! h7mb1234567abc
        """;

    private readonly CancellationToken _cancellationToken = TestContext.Current.CancellationToken;

    private static string XOAuth2 => Convert.ToBase64String(Encoding.ASCII.GetBytes($"user={Address}\u0001auth=Bearer {Token}\u0001\u0001"));

    [Fact]
    public async Task Gmail_folders_become_three_synced_folders_and_labels_and_summaries_carry_the_gmail_identifiers()
    {
        string script = Greeting + "\n" +
            $$"""
            C: <tag> AUTHENTICATE XOAUTH2 {{XOAuth2}}
            S: * CAPABILITY IMAP4rev1 UNSELECT IDLE NAMESPACE QUOTA ID XLIST CHILDREN X-GM-EXT-1 UIDPLUS COMPRESS=DEFLATE ENABLE MOVE CONDSTORE ESEARCH UTF8=ACCEPT LIST-EXTENDED LIST-STATUS LITERAL- SPECIAL-USE APPENDLIMIT=35651584
            S: <tag> OK alice@example.com authenticated (Success)
            C: <tag> NAMESPACE
            S: * NAMESPACE (("" "/")) NIL NIL
            S: <tag> OK Success
            C: <tag> LIST "" "INBOX" RETURN (SUBSCRIBED CHILDREN)
            S: * LIST (\HasNoChildren \Subscribed) "/" "INBOX"
            S: <tag> OK Success
            C: <tag> LIST (SPECIAL-USE) "" "*" RETURN (SUBSCRIBED CHILDREN)
            S: * LIST (\All \HasNoChildren \Subscribed) "/" "[Gmail]/All Mail"
            S: * LIST (\Drafts \HasNoChildren \Subscribed) "/" "[Gmail]/Drafts"
            S: * LIST (\HasNoChildren \Important \Subscribed) "/" "[Gmail]/Important"
            S: * LIST (\HasNoChildren \Sent \Subscribed) "/" "[Gmail]/Sent Mail"
            S: * LIST (\HasNoChildren \Junk \Subscribed) "/" "[Gmail]/Spam"
            S: * LIST (\Flagged \HasNoChildren \Subscribed) "/" "[Gmail]/Starred"
            S: * LIST (\HasNoChildren \Subscribed \Trash) "/" "[Gmail]/Trash"
            S: <tag> OK Success
            C: <tag> LIST "" "[Gmail]" RETURN (SUBSCRIBED CHILDREN)
            S: * LIST (\HasChildren \Noselect) "/" "[Gmail]"
            S: <tag> OK Success

            # 列出所有項目並以 LIST-STATUS 一併取得狀態
            C: <tag> LIST "" "*" RETURN (SUBSCRIBED CHILDREN STATUS (MESSAGES UIDNEXT UIDVALIDITY UNSEEN HIGHESTMODSEQ))
            S: * LIST (\HasNoChildren \Subscribed) "/" "INBOX"
            S: * STATUS "INBOX" (MESSAGES 1 UIDNEXT 3 UIDVALIDITY 7 UNSEEN 1 HIGHESTMODSEQ 4242)
            S: * LIST (\HasNoChildren \Subscribed) "/" "&XAhoSA-"
            S: * STATUS "&XAhoSA-" (MESSAGES 1 UIDNEXT 2 UIDVALIDITY 9 UNSEEN 1 HIGHESTMODSEQ 4242)
            S: * LIST (\HasNoChildren \Subscribed) "/" "Receipts"
            S: * STATUS "Receipts" (MESSAGES 1 UIDNEXT 2 UIDVALIDITY 10 UNSEEN 0 HIGHESTMODSEQ 4242)
            S: * LIST (\HasChildren \Noselect) "/" "[Gmail]"
            S: * LIST (\All \HasNoChildren \Subscribed) "/" "[Gmail]/All Mail"
            S: * STATUS "[Gmail]/All Mail" (MESSAGES 2 UIDNEXT 3 UIDVALIDITY 11 UNSEEN 1 HIGHESTMODSEQ 4242)
            S: * LIST (\Drafts \HasNoChildren \Subscribed) "/" "[Gmail]/Drafts"
            S: * STATUS "[Gmail]/Drafts" (MESSAGES 0 UIDNEXT 1 UIDVALIDITY 12 UNSEEN 0 HIGHESTMODSEQ 4242)
            S: * LIST (\HasNoChildren \Important \Subscribed) "/" "[Gmail]/Important"
            S: * STATUS "[Gmail]/Important" (MESSAGES 1 UIDNEXT 2 UIDVALIDITY 13 UNSEEN 1 HIGHESTMODSEQ 4242)
            S: * LIST (\HasNoChildren \Sent \Subscribed) "/" "[Gmail]/Sent Mail"
            S: * STATUS "[Gmail]/Sent Mail" (MESSAGES 0 UIDNEXT 1 UIDVALIDITY 14 UNSEEN 0 HIGHESTMODSEQ 4242)
            S: * LIST (\HasNoChildren \Junk \Subscribed) "/" "[Gmail]/Spam"
            S: * STATUS "[Gmail]/Spam" (MESSAGES 0 UIDNEXT 1 UIDVALIDITY 15 UNSEEN 0 HIGHESTMODSEQ 4242)
            S: * LIST (\Flagged \HasNoChildren \Subscribed) "/" "[Gmail]/Starred"
            S: * STATUS "[Gmail]/Starred" (MESSAGES 0 UIDNEXT 1 UIDVALIDITY 16 UNSEEN 0 HIGHESTMODSEQ 4242)
            S: * LIST (\HasNoChildren \Subscribed \Trash) "/" "[Gmail]/Trash"
            S: * STATUS "[Gmail]/Trash" (MESSAGES 0 UIDNEXT 1 UIDVALIDITY 17 UNSEEN 0 HIGHESTMODSEQ 4242)
            S: <tag> OK Success

            C: <tag> EXAMINE "[Gmail]/All Mail" (CONDSTORE)
            S: * FLAGS (\Answered \Flagged \Draft \Deleted \Seen $NotPhishing $Phishing)
            S: * OK [PERMANENTFLAGS ()] Flags permitted.
            S: * OK [UIDVALIDITY 11] UIDs valid.
            S: * 2 EXISTS
            S: * 0 RECENT
            S: * OK [UIDNEXT 3] Predicted next UID.
            S: * OK [HIGHESTMODSEQ 4242]
            S: <tag> OK [READ-ONLY] [Gmail]/All Mail selected. (Success)

            # 兩封信屬於同一個討論串；標籤名稱以 modified UTF-7 編碼，"&XAhoSA-" 是「專案」
            C: <tag> UID FETCH 1:2 (UID FLAGS INTERNALDATE RFC822.SIZE ENVELOPE BODYSTRUCTURE MODSEQ X-GM-MSGID X-GM-THRID X-GM-LABELS BODY.PEEK[HEADER.FIELDS (LIST-UNSUBSCRIBE LIST-UNSUBSCRIBE-POST REFERENCES)])
            S: * 1 FETCH (X-GM-THRID 1802345678901234567 X-GM-MSGID 1802345678901234567 X-GM-LABELS (\Inbox \Important "&XAhoSA-") UID 1 MODSEQ (4100) INTERNALDATE "01-Dec-2026 09:00:00 +0000" FLAGS (\Seen) RFC822.SIZE 2048 ENVELOPE ("Tue, 01 Dec 2026 09:00:00 +0000" "Quarterly plan" (("Carol" NIL "carol" "example.net")) (("Carol" NIL "carol" "example.net")) (("Carol" NIL "carol" "example.net")) ((NIL NIL "bob" "example.org")("Alice" NIL "alice" "example.com")) NIL NIL NIL "<plan-1@example.net>") BODYSTRUCTURE (("TEXT" "PLAIN" ("CHARSET" "UTF-8") NIL NIL "QUOTED-PRINTABLE" 120 4 NIL NIL NIL NIL)("TEXT" "HTML" ("CHARSET" "UTF-8") NIL NIL "QUOTED-PRINTABLE" 300 8 NIL NIL NIL NIL) "ALTERNATIVE" ("BOUNDARY" "b1") NIL NIL NIL) BODY[HEADER.FIELDS (LIST-UNSUBSCRIBE LIST-UNSUBSCRIBE-POST REFERENCES)] {2}
            S|
            S|
            S: )
            S: * 2 FETCH (X-GM-THRID 1802345678901234567 X-GM-MSGID 1802345699000000001 X-GM-LABELS (Receipts \Starred) UID 2 MODSEQ (4200) INTERNALDATE "01-Dec-2026 10:00:00 +0000" FLAGS (\Flagged) RFC822.SIZE 512 ENVELOPE ("Tue, 01 Dec 2026 10:00:00 +0000" "Re: Quarterly plan" (("Alice" NIL "alice" "example.com")) (("Alice" NIL "alice" "example.com")) (("Alice" NIL "alice" "example.com")) (("Carol" NIL "carol" "example.net")) NIL NIL "<plan-1@example.net>" "<plan-2@example.com>") BODYSTRUCTURE ("TEXT" "PLAIN" ("CHARSET" "US-ASCII") NIL NIL "7BIT" 20 1 NIL NIL NIL NIL) BODY[HEADER.FIELDS (LIST-UNSUBSCRIBE LIST-UNSUBSCRIBE-POST REFERENCES)] {36}
            S| References: <plan-1@example.net>
            S|
            S|
            S: )
            S: <tag> OK Success

            C: <tag> UID FETCH 1:2 (UID FLAGS MODSEQ X-GM-LABELS)
            S: * 1 FETCH (UID 1 MODSEQ (4100) FLAGS (\Seen) X-GM-LABELS (\Inbox \Important "&XAhoSA-"))
            S: * 2 FETCH (UID 2 MODSEQ (4200) FLAGS (\Flagged) X-GM-LABELS (Receipts \Starred))
            S: <tag> OK Success

            C: <tag> LOGOUT
            S: * BYE LOGOUT Requested
            S: <tag> OK 73 good day (Success)
            """;
        await using ScriptedImapServer server = ScriptedImapServer.Start(ImapScript.Parse(script));
        var credentials = new TestCredentialSource("unused", Token);
        AccountConnectionSettings settings = ProtocolTestSupport.OAuthSettings("imap.gmail.com", 993, "smtp.gmail.com", 465, Address);
        FolderListing listing;
        FolderServerState allMail;
        FetchResult<FullMessageSummary> summaries;
        FetchResult<FlagSummary> flags;
        ServerCapabilities capabilities;

        await using (ImapSession session = await ProtocolTestSupport.Imap(credentials, ProtocolTestSupport.RedirectTo(server.Host, server.Port)).ConnectAsync(settings, _cancellationToken))
        {
            capabilities = session.Capabilities;
            listing = await session.ListFoldersAsync(_cancellationToken);
            allMail = await session.ExamineAsync("[Gmail]/All Mail", _cancellationToken);
            summaries = await session.FetchSummariesAsync(new UidRange(1, 2), _cancellationToken);
            flags = await session.FetchFlagsAsync(new UidRange(1, 2), cancellationToken: _cancellationToken);
        }

        await server.Completion;

        Assert.True(capabilities.GmailExtensions);
        Assert.True(capabilities.CondStore);
        Assert.False(capabilities.QResync);
        Assert.True(listing.UsesLabels);
        Assert.Equal(
            [
                ("INBOX", FolderTreatment.Label, CollectionRole.Inbox, (GmailSystemLabel?)GmailSystemLabel.Inbox),
                ("專案", FolderTreatment.Label, CollectionRole.General, null),
                ("Receipts", FolderTreatment.Label, CollectionRole.General, null),
                ("[Gmail]/All Mail", FolderTreatment.Synced, CollectionRole.All, null),
                ("[Gmail]/Drafts", FolderTreatment.Label, CollectionRole.Drafts, GmailSystemLabel.Drafts),
                ("[Gmail]/Important", FolderTreatment.Label, CollectionRole.General, GmailSystemLabel.Important),
                ("[Gmail]/Sent Mail", FolderTreatment.Label, CollectionRole.Sent, GmailSystemLabel.Sent),
                ("[Gmail]/Spam", FolderTreatment.Synced, CollectionRole.Junk, null),
                ("[Gmail]/Starred", FolderTreatment.Ignored, CollectionRole.General, null),
                ("[Gmail]/Trash", FolderTreatment.Synced, CollectionRole.Trash, null),
            ],
            listing.Folders.Select(f => (f.Path, f.Treatment, f.Role, f.SystemLabel)));
        Assert.Equal(new FolderServerState(11, 3, false, 4242, 2, 1), listing.Folders[3].Status);
        Assert.Equal(new FolderServerState(11, 3, false, 4242, 2, null), allMail);

        Assert.True(summaries.IsComplete);
        FullMessageSummary first = summaries.Items[0];
        Assert.Equal(1_802_345_678_901_234_567UL, first.GmailMessageId);
        Assert.Equal(1_802_345_678_901_234_567UL, first.GmailThreadId);
        Assert.Equal(
            [(GmailLabelKind.System, (GmailSystemLabel?)GmailSystemLabel.Inbox, (string?)null), (GmailLabelKind.System, GmailSystemLabel.Important, null), (GmailLabelKind.Named, null, "專案")],
            first.Labels!.Select(l => (l.Kind, l.SystemLabel, l.Path)));
        Assert.Equal(4100UL, first.ModSeq);
        Assert.Equal(new DateTimeOffset(2026, 12, 1, 9, 0, 0, TimeSpan.Zero), first.InternalDate);
        Assert.Equal(2048, first.Size);
        Assert.Equal(ImapFlagSet.Seen, first.Flags);
        Assert.Equal("Quarterly plan", first.Envelope?.Subject);
        Assert.Equal(
            [new EnvelopeAddress(null, "bob@example.org"), new EnvelopeAddress("Alice", "alice@example.com")],
            first.Envelope?.To);
        Assert.Equal(["1", "2"], first.Body!.Children.Select(p => p.PartSpecifier));
        Assert.Equal("ALTERNATIVE", first.Body.MediaSubtype);
        Assert.Equal([new HeaderParameter("BOUNDARY", "b1")], first.Body.Parameters);
        Assert.Equal(120, first.Body.Children[0].Octets);
        Assert.Equal(4, first.Body.Children[0].Lines);
        Assert.Equal("QUOTED-PRINTABLE", first.Body.Children[0].ContentTransferEncoding);
        Assert.Empty(first.References);
        Assert.Null(first.ListUnsubscribe);

        FullMessageSummary second = summaries.Items[1];
        Assert.Equal(1_802_345_699_000_000_001UL, second.GmailMessageId);
        Assert.Equal(first.GmailThreadId, second.GmailThreadId);
        Assert.Equal(
            [(GmailLabelKind.Named, (GmailSystemLabel?)null, (string?)"Receipts"), (GmailLabelKind.Skipped, null, null)],
            second.Labels!.Select(l => (l.Kind, l.SystemLabel, l.Path)));
        Assert.Equal(["plan-1@example.net"], second.References);
        Assert.Equal("plan-1@example.net", second.Envelope?.InReplyTo);
        Assert.Equal("1", second.Body?.PartSpecifier);
        Assert.False(second.Body?.IsMultipart);

        Assert.Equal([1u, 2u], flags.ExistingUids.Order());
        Assert.Equal(["Receipts", "\\Starred"], flags.Items[1].Labels!.Select(l => l.Value));
        Assert.Equal(ImapFlagSet.Flagged, flags.Items[1].Flags);
    }

    [Fact]
    public async Task A_rejected_access_token_gets_the_empty_reply_and_is_handed_back_to_the_credential_source()
    {
        string script = Greeting + "\n" +
            $$"""
            C: <tag> AUTHENTICATE XOAUTH2 {{XOAuth2}}
            S: + eyJzdGF0dXMiOiI0MDAiLCJzY2hlbWVzIjoiQmVhcmVyIiwic2NvcGUiOiJodHRwczovL21haWwuZ29vZ2xlLmNvbS8ifQ==
            C:
            S: <tag> NO [AUTHENTICATIONFAILED] Invalid credentials (Failure)
            """;
        await using ScriptedImapServer server = ScriptedImapServer.Start(ImapScript.Parse(script));
        var credentials = new TestCredentialSource("unused", Token);
        AccountConnectionSettings settings = ProtocolTestSupport.OAuthSettings("imap.gmail.com", 993, "smtp.gmail.com", 465, Address);

        MailErrorException error = await Assert.ThrowsAsync<MailErrorException>(() =>
            ProtocolTestSupport.Imap(credentials, ProtocolTestSupport.RedirectTo(server.Host, server.Port)).ConnectAsync(settings, _cancellationToken));
        await server.Completion;

        Assert.Equal(MailErrorReason.CredentialRejected, error.Error.Reason);
        Assert.Equal("AUTHENTICATE NO [AUTHENTICATIONFAILED]", error.Error.Diagnostic);
        (MailService service, MailCredential rejected) = Assert.Single(credentials.Rejected);
        Assert.Equal(MailService.Incoming, service);
        Assert.Equal(Token, Assert.IsType<AccessTokenCredential>(rejected).AccessToken);
        Assert.DoesNotContain(Token, error.ToString(), StringComparison.Ordinal);
    }

    [Fact]
    public async Task A_temporarily_unavailable_server_at_sign_in_is_a_server_error_and_keeps_the_token()
    {
        string script = Greeting + "\n" +
            $$"""
            C: <tag> AUTHENTICATE XOAUTH2 {{XOAuth2}}
            S: <tag> NO [UNAVAILABLE] Temporary System Error
            """;
        await using ScriptedImapServer server = ScriptedImapServer.Start(ImapScript.Parse(script));
        var credentials = new TestCredentialSource("unused", Token);
        AccountConnectionSettings settings = ProtocolTestSupport.OAuthSettings("imap.gmail.com", 993, "smtp.gmail.com", 465, Address);

        MailErrorException error = await Assert.ThrowsAsync<MailErrorException>(() =>
            ProtocolTestSupport.Imap(credentials, ProtocolTestSupport.RedirectTo(server.Host, server.Port)).ConnectAsync(settings, _cancellationToken));
        await server.Completion;

        Assert.Equal(MailErrorReason.ServerUnavailable, error.Error.Reason);
        Assert.Empty(credentials.Rejected);
    }
}
