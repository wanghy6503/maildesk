using System.Text;
using Dapper;
using Ical.Net.CalendarComponents;
using Ical.Net.DataTypes;
using MailDesk.Core.Compose;
using MailDesk.Core.Invites;
using MailDesk.Core.Mailbox;
using MailDesk.Infrastructure.Storage.Mail;
using MimeKit;
using static MailDesk.Infrastructure.Tests.Invites.InviteSamples;
using IcalCalendar = Ical.Net.Calendar;

namespace MailDesk.Infrastructure.Tests.Invites;

/// <summary>
/// 郵件中的邀請：偵測（內文中的與附件重複時只算一份）、下載與解析失敗、我的答案（本機記錄與檔案中的答覆）、
/// 回覆的對象與寄件身分、送出回覆（MIME 結構、只有我的與會者、收件者是主辦人、經凍結進入寄送的管線、答案的記錄與再次修改）、
/// 較新的版本與取消的提示，以及匯出。
/// </summary>
public sealed class MessageInvitesTests : IAsyncLifetime
{
    private InviteFixture _fixture = null!;

    private static CancellationToken Token => TestContext.Current.CancellationToken;

    public async ValueTask InitializeAsync() => _fixture = await InviteFixture.CreateAsync();

    public async ValueTask DisposeAsync() => await _fixture.DisposeAsync();

    [Fact]
    public async Task An_invite_in_the_body_is_downloaded_parsed_and_can_be_replied_to_as_an_attendee()
    {
        StoredMessage message = await _fixture.ReceiveAsync(Request());

        MessageInvite invite = Assert.IsType<MessageInvite>(await _fixture.Invites.GetAsync(message.Id, Token));

        Assert.Equal("產品週會", invite.Invite.Summary);
        Assert.Equal(InviteMethod.Request, invite.Invite.Method);
        Assert.Null(invite.Answer);
        Assert.Equal(InviteReplyBlock.None, invite.ReplyBlock);
        Assert.Equal(new InviteReplyTarget(new EmailAddress("王主辦", "organizer@example.org"), _fixture.Account.Identity, "me@example.com", IsAttendee: true), invite.ReplyTarget);
        Assert.Null(invite.Newer);
    }

    [Fact]
    public async Task The_same_invite_in_the_body_and_as_an_attachment_is_one_invite_from_the_body()
    {
        StoredMessage message = await _fixture.ReceiveAsync(Request(), attachment: true);

        Assert.NotNull(await _fixture.Invites.GetAsync(message.Id, Token));

        // 內文中的部分優先：附件不需要下載
        Assert.Null(_fixture.Compose.Scalar<string?>("SELECT content_hash FROM message_part WHERE message_id = @id AND section = '3'", new { id = message.Id.Value }));
        Assert.NotNull(_fixture.Compose.Scalar<string?>("SELECT content_hash FROM message_part WHERE message_id = @id AND section = '2'", new { id = message.Id.Value }));
    }

    [Fact]
    public async Task An_invite_only_attached_as_an_ics_file_is_found()
    {
        StoredMessage message = await _fixture.ReceiveAsync(Request(), attachment: true, inline: false);

        Assert.Equal("產品週會", (await _fixture.Invites.GetAsync(message.Id, Token))?.Invite.Summary);
    }

    [Fact]
    public async Task A_damaged_calendar_or_one_that_cannot_be_downloaded_gives_no_invite()
    {
        StoredMessage damaged = await _fixture.ReceiveAsync("BEGIN:VCALENDAR\r\nthis is not finished");
        StoredMessage offline = await _fixture.ReceiveAsync(Request());
        _fixture.Compose.Server.Online = false;

        Assert.Null(await _fixture.Invites.GetAsync(damaged.Id, Token));
        Assert.Null(await _fixture.Invites.GetAsync(offline.Id, Token));
        Assert.Null(await _fixture.Invites.GetAsync(new MessageId(999_999), Token));
    }

    [Fact]
    public async Task My_answer_in_the_file_is_the_answer_until_I_reply()
    {
        string accepted = InviteSamples.Calendar("REQUEST", Event("u@example.org", 1, "20261201T010000Z", "DTSTART;TZID=Asia/Taipei:20261210T090000", "ORGANIZER:mailto:organizer@example.org", "ATTENDEE;PARTSTAT=TENTATIVE:mailto:me@example.com"));
        StoredMessage message = await _fixture.ReceiveAsync(accepted);

        Assert.Equal(InviteAnswer.Tentative, (await _fixture.Invites.GetAsync(message.Id, Token))?.Answer);
    }

    [Fact]
    public async Task Replying_sends_a_reply_to_the_organizer_through_freezing_and_records_the_answer_which_can_be_changed()
    {
        StoredMessage message = await _fixture.ReceiveAsync(Request(sequence: 2));

        InviteReplyResult accepted = await _fixture.Invites.ReplyAsync(new InviteReplyRequest(message.Id, InviteAnswer.Accepted, "已接受：產品週會", "林雨晴已接受這個邀請。"), Token);

        Assert.Equal(InviteReplyStatus.Queued, accepted.Status);
        Assert.Equal(("accepted", "meeting-1@example.org", 2L, accepted.Submission!.Value.Value), _fixture.Response(message.Id));
        Assert.Equal(InviteAnswer.Accepted, (await _fixture.Invites.GetAsync(message.Id, Token))?.Answer);
        Assert.Equal("queued", _fixture.Freeze.Submission(accepted.Submission.Value).State);

        InviteReplyResult declined = await _fixture.Invites.ReplyAsync(new InviteReplyRequest(message.Id, InviteAnswer.Declined, "已拒絕：產品週會", "林雨晴已拒絕這個邀請。"), Token);

        Assert.Equal(InviteReplyStatus.Queued, declined.Status);
        Assert.NotEqual(accepted.Submission, declined.Submission);
        Assert.Equal(("declined", "meeting-1@example.org", 2L, declined.Submission!.Value.Value), _fixture.Response(message.Id));
        Assert.Equal(InviteAnswer.Declined, (await _fixture.Invites.GetAsync(message.Id, Token))?.Answer);
    }

    [Fact]
    public async Task The_reply_is_an_alternative_of_the_text_and_an_itip_reply_with_only_my_attendee()
    {
        StoredMessage message = await _fixture.ReceiveAsync(Request(sequence: 2));

        InviteReplyResult result = await _fixture.Invites.ReplyAsync(new InviteReplyRequest(message.Id, InviteAnswer.Tentative, "暫定：產品週會", "林雨晴暫定參加這個邀請。"), Token);

        using MimeMessage reply = _fixture.Snapshot(result.Submission!.Value);
        Assert.Equal("暫定：產品週會", reply.Subject);
        Assert.Equal("me@example.com", Assert.Single(reply.From.Mailboxes).Address);
        Assert.Equal("organizer@example.org", Assert.Single(reply.To.Mailboxes).Address);
        Assert.Empty(reply.Cc);
        Assert.Equal("invite1@example.org", reply.InReplyTo);
        Assert.Equal(["invite1@example.org"], reply.References);
        Multipart alternative = Assert.IsType<MultipartAlternative>(reply.Body);
        Assert.Equal(["text/plain", "text/calendar"], alternative.Select(part => part.ContentType.MimeType));
        Assert.Equal("林雨晴暫定參加這個邀請。", ((TextPart)alternative[0]).Text.TrimEnd());
        TextPart calendarPart = (TextPart)alternative[1];
        Assert.Equal("REPLY", calendarPart.ContentType.Parameters["method"]);

        IcalCalendar calendar = IcalCalendar.Load(calendarPart.Text)!;
        Assert.Equal("REPLY", calendar.Method);
        CalendarEvent item = Assert.Single(calendar.Events);
        Assert.Equal("meeting-1@example.org", item.Uid);
        Assert.Equal(2, item.Sequence);
        Assert.Equal("mailto:organizer@example.org", item.Organizer!.Value!.OriginalString);
        Attendee attendee = Assert.Single(item.Attendees);
        Assert.Equal("mailto:me@example.com", attendee.Value!.OriginalString);
        Assert.Equal("TENTATIVE", attendee.ParticipationStatus);
        Assert.Equal(_fixture.Compose.Time.GetUtcNow().UtcDateTime, item.DtStamp!.AsUtc);
    }

    [Fact]
    public async Task No_draft_is_left_in_the_drafts_after_replying()
    {
        StoredMessage message = await _fixture.ReceiveAsync(Request());

        await _fixture.Invites.ReplyAsync(new InviteReplyRequest(message.Id, InviteAnswer.Accepted, "已接受：產品週會", "已接受。"), Token);

        Assert.Equal(0, _fixture.Compose.Scalar<long>("SELECT count(*) FROM draft WHERE state = 'editing'"));
        Assert.Equal(0, _fixture.Compose.Scalar<long>("SELECT count(*) FROM message WHERE identity_key LIKE 'd:%'"));
        Assert.Equal(1, _fixture.Compose.Scalar<long>("SELECT count(*) FROM draft WHERE state = 'submitted'"));
        _fixture.Compose.AssertConsistent();
    }

    [Fact]
    public async Task An_alias_that_is_an_attendee_replies_and_otherwise_the_account_address_replies_and_says_so()
    {
        IdentityId alias = await _fixture.AliasAsync("sales@example.com");
        string toAlias = InviteSamples.Calendar("REQUEST", Event("u@example.org", 0, "20261201T010000Z", "DTSTART;TZID=Asia/Taipei:20261210T090000", "ORGANIZER:mailto:organizer@example.org", "ATTENDEE:mailto:SALES@example.com"));
        string toGroup = InviteSamples.Calendar("REQUEST", Event("v@example.org", 0, "20261201T010000Z", "DTSTART;TZID=Asia/Taipei:20261210T090000", "ORGANIZER:mailto:organizer@example.org", "ATTENDEE:mailto:team@example.net"));
        StoredMessage aliasMessage = await _fixture.ReceiveAsync(toAlias);
        StoredMessage groupMessage = await _fixture.ReceiveAsync(toGroup);

        InviteReplyTarget? aliasTarget = (await _fixture.Invites.GetAsync(aliasMessage.Id, Token))?.ReplyTarget;
        InviteReplyTarget? groupTarget = (await _fixture.Invites.GetAsync(groupMessage.Id, Token))?.ReplyTarget;

        Assert.Equal((alias, "sales@example.com", true), (aliasTarget!.Identity, aliasTarget.IdentityAddress, aliasTarget.IsAttendee));
        Assert.Equal((_fixture.Account.Identity, "me@example.com", false), (groupTarget!.Identity, groupTarget.IdentityAddress, groupTarget.IsAttendee));

        InviteReplyResult result = await _fixture.Invites.ReplyAsync(new InviteReplyRequest(groupMessage.Id, InviteAnswer.Accepted, "已接受：x", "已接受。"), Token);
        using MimeMessage reply = _fixture.Snapshot(result.Submission!.Value);
        Assert.Equal("me@example.com", Assert.Single(reply.From.Mailboxes).Address);
        Attendee attendee = Assert.Single(Assert.Single(IcalCalendar.Load(((TextPart)((Multipart)reply.Body!)[1]).Text)!.Events).Attendees);
        Assert.Equal("mailto:me@example.com", attendee.Value!.OriginalString);
    }

    [Fact]
    public async Task Invites_that_cannot_be_replied_to_say_why_and_a_reply_is_refused()
    {
        StoredMessage cancelled = await _fixture.ReceiveAsync(InviteSamples.Calendar("CANCEL", Event("c@example.org", 1)));
        StoredMessage reply = await _fixture.ReceiveAsync(InviteSamples.Calendar("REPLY", Event("r@example.org")));
        StoredMessage noOrganizer = await _fixture.ReceiveAsync(InviteSamples.Calendar("REQUEST", Event("n@example.org", 0, "20261201T010000Z", "DTSTART;TZID=Asia/Taipei:20261210T090000", "ATTENDEE:mailto:me@example.com")));
        StoredMessage mine = await _fixture.ReceiveAsync(InviteSamples.Calendar("REQUEST", Event("m@example.org", 0, "20261201T010000Z", "DTSTART;TZID=Asia/Taipei:20261210T090000", "ORGANIZER:mailto:Me@Example.com", "ATTENDEE:mailto:bob@example.net")));

        Assert.Equal(InviteReplyBlock.Cancelled, (await _fixture.Invites.GetAsync(cancelled.Id, Token))?.ReplyBlock);
        Assert.Equal(InviteReplyBlock.NotARequest, (await _fixture.Invites.GetAsync(reply.Id, Token))?.ReplyBlock);
        Assert.Equal(InviteReplyBlock.NoOrganizer, (await _fixture.Invites.GetAsync(noOrganizer.Id, Token))?.ReplyBlock);
        Assert.Equal(InviteReplyBlock.OrganizerIsMe, (await _fixture.Invites.GetAsync(mine.Id, Token))?.ReplyBlock);
        Assert.Null((await _fixture.Invites.GetAsync(mine.Id, Token))?.ReplyTarget);

        InviteReplyResult refused = await _fixture.Invites.ReplyAsync(new InviteReplyRequest(cancelled.Id, InviteAnswer.Accepted, "已接受：x", "已接受。"), Token);
        Assert.Equal(new InviteReplyResult(InviteReplyStatus.NotReplyable), refused);
        Assert.Null(_fixture.Response(cancelled.Id));
        Assert.Equal(0, _fixture.Compose.Scalar<long>("SELECT count(*) FROM submission"));
    }

    [Fact]
    public async Task A_disabled_account_has_no_identity_to_reply_with()
    {
        StoredMessage message = await _fixture.ReceiveAsync(Request());
        await _fixture.Compose.WriteAsync(t => t.Connection.Execute("UPDATE account SET enabled = 0 WHERE id = @id", new { id = _fixture.Account.Id.Value }, t.Transaction));

        Assert.Equal(InviteReplyBlock.NoIdentity, (await _fixture.Invites.GetAsync(message.Id, Token))?.ReplyBlock);
    }

    [Fact]
    public async Task A_newer_version_in_the_same_conversation_is_pointed_to()
    {
        StoredMessage original = await _fixture.ReceiveAsync(Request(sequence: 1));
        StoredMessage update = await _fixture.ReceiveAsync(Request(sequence: 2), inReplyTo: "<invite1@example.org>");

        MessageInvite? older = await _fixture.Invites.GetAsync(original.Id, Token);
        MessageInvite? newest = await _fixture.Invites.GetAsync(update.Id, Token);

        Assert.Equal(new InviteNewerVersion(update.Id, update.Thread, IsCancellation: false), older?.Newer);
        Assert.Null(newest?.Newer);
    }

    [Fact]
    public async Task A_newer_version_from_the_same_organizer_in_another_conversation_is_pointed_to()
    {
        StoredMessage original = await _fixture.ReceiveAsync(Request(sequence: 0), subject: "邀請：產品週會");
        StoredMessage restamped = await _fixture.ReceiveAsync(Request(sequence: 0, stamp: "20261203T010000Z"), subject: "更新的邀請：產品週會（改地點）");

        Assert.NotEqual(original.Thread, restamped.Thread);
        Assert.Equal(new InviteNewerVersion(restamped.Id, restamped.Thread, IsCancellation: false), (await _fixture.Invites.GetAsync(original.Id, Token))?.Newer);
    }

    [Fact]
    public async Task A_later_cancellation_is_pointed_to_as_a_cancellation()
    {
        StoredMessage original = await _fixture.ReceiveAsync(Request(sequence: 1));
        StoredMessage cancel = await _fixture.ReceiveAsync(InviteSamples.Calendar("CANCEL", Event("meeting-1@example.org", 2)), inReplyTo: "<invite1@example.org>");

        Assert.Equal(new InviteNewerVersion(cancel.Id, cancel.Thread, IsCancellation: true), (await _fixture.Invites.GetAsync(original.Id, Token))?.Newer);
    }

    [Fact]
    public async Task Older_versions_replies_other_events_and_other_organizers_elsewhere_are_not_newer()
    {
        StoredMessage current = await _fixture.ReceiveAsync(Request(sequence: 3));
        await _fixture.ReceiveAsync(Request(sequence: 2), inReplyTo: "<invite1@example.org>");
        await _fixture.ReceiveAsync(InviteSamples.Calendar("REPLY", Event("meeting-1@example.org", 5)), inReplyTo: "<invite1@example.org>");
        await _fixture.ReceiveAsync(Request(uid: "other@example.org", sequence: 9), inReplyTo: "<invite1@example.org>");
        string otherOrganizer = InviteSamples.Calendar("REQUEST", Event("meeting-1@example.org", 7, "20261201T010000Z", "DTSTART;TZID=Asia/Taipei:20261210T090000", "ORGANIZER:mailto:someone@example.net"));
        await _fixture.ReceiveAsync(otherOrganizer, from: "someone@example.net", subject: "無關的郵件");

        Assert.Null((await _fixture.Invites.GetAsync(current.Id, Token))?.Newer);
    }

    [Fact]
    public async Task Exporting_writes_the_calendar_file_unchanged()
    {
        string calendar = Request();
        StoredMessage message = await _fixture.ReceiveAsync(calendar);
        using var destination = new MemoryStream();

        Assert.True(await _fixture.Invites.ExportAsync(message.Id, destination, Token));

        Assert.Equal(Encoding.UTF8.GetBytes(calendar), destination.ToArray());
    }

    [Fact]
    public async Task Exporting_a_message_without_an_invite_writes_nothing()
    {
        StoredMessage message = await _fixture.ReceiveAsync("not a calendar");
        using var destination = new MemoryStream();

        Assert.False(await _fixture.Invites.ExportAsync(message.Id, destination, Token));
        Assert.Equal(0, destination.Length);
    }
}
