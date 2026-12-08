using MailDesk.Core.Contacts;
using MailDesk.Infrastructure.Contacts.VCard;
using static MailDesk.Infrastructure.Tests.Contacts.VCard.VCardSamples;

namespace MailDesk.Infrastructure.Tests.Contacts.VCard;

/// <summary>
/// 以資源表示的群組卡片：vCard 4 的 KIND 與 Apple 的 X-ADDRESSBOOKSERVER 兩種形式的讀取、改名、加入與移出成員（其他屬性不變），
/// 以及新的群組卡片的產生與讀回。
/// </summary>
public sealed class VCardGroupsTests
{
    private const string AppleGroup =
        "BEGIN:VCARD\r\n" +
        "VERSION:3.0\r\n" +
        "PRODID:-//Apple Inc.//AddressBook 6.0//EN\r\n" +
        "N:朋友\r\n" +
        "FN:朋友\r\n" +
        "X-ADDRESSBOOKSERVER-KIND:group\r\n" +
        "X-ADDRESSBOOKSERVER-MEMBER:urn:uuid:4A1F3F56-0C3B-4C6F-9C45-1D2E3F4A5B6C\r\n" +
        "X-ADDRESSBOOKSERVER-MEMBER:urn:uuid:5b9c3e9a-1d2e-4f3a-8b4c-6d7e8f9a0b1c\r\n" +
        "X-ADDRESSBOOKSERVER-MEMBER:mailto:someone@example.com\r\n" +
        "REV:2026-12-01T08:00:00Z\r\n" +
        "UID:9F0E8D7C-6B5A-4948-3726-1504F3E2D1C0\r\n" +
        "END:VCARD\r\n";

    private const string KindGroup =
        "BEGIN:VCARD\r\n" +
        "VERSION:4.0\r\n" +
        "UID:urn:uuid:7d1c2b3a-4e5f-4a6b-8c7d-9e0f1a2b3c4d\r\n" +
        "KIND:group\r\n" +
        "FN:Project Team\r\n" +
        "MEMBER:urn:uuid:5b9c3e9a-1d2e-4f3a-8b4c-6d7e8f9a0b1c\r\n" +
        "MEMBER:urn:uuid:0e2a4c6e-8a0c-4e2a-9c4e-6a8c0e2a4c6e\r\n" +
        "CATEGORIES:work\r\n" +
        "X-CUSTOM:keep\r\n" +
        "END:VCARD\r\n";

    [Fact]
    public void An_apple_group_gives_its_name_and_the_uids_of_its_members()
    {
        VCardContact group = VCardContacts.Read(Parse(AppleGroup));

        Assert.True(group.IsGroup);
        Assert.Equal(VCardGroupForm.AddressBookServer, group.GroupForm);
        Assert.Equal("朋友", group.Card.DisplayName);
        Assert.Equal("9F0E8D7C-6B5A-4948-3726-1504F3E2D1C0", group.Uid);
        Assert.Equal(["4A1F3F56-0C3B-4C6F-9C45-1D2E3F4A5B6C", "5b9c3e9a-1d2e-4f3a-8b4c-6d7e8f9a0b1c"], group.MemberUids);
    }

    [Fact]
    public void A_kind_group_gives_its_name_and_the_uids_of_its_members()
    {
        VCardContact group = VCardContacts.Read(Parse(KindGroup));

        Assert.Equal(VCardGroupForm.Kind, group.GroupForm);
        Assert.Equal("Project Team", group.Card.DisplayName);
        Assert.Equal("7d1c2b3a-4e5f-4a6b-8c7d-9e0f1a2b3c4d", group.Uid);
        Assert.Equal(["5b9c3e9a-1d2e-4f3a-8b4c-6d7e8f9a0b1c", "0e2a4c6e-8a0c-4e2a-9c4e-6a8c0e2a4c6e"], group.MemberUids);
    }

    [Fact]
    public void Categories_and_other_kinds_are_not_groups()
    {
        Assert.False(VCardContacts.Read(Parse(Apple30)).IsGroup);
        Assert.False(VCardContacts.Read(Parse("BEGIN:VCARD\r\nVERSION:4.0\r\nKIND:org\r\nFN:Contoso\r\nMEMBER:urn:uuid:x\r\nEND:VCARD\r\n")).IsGroup);
        Assert.Empty(VCardContacts.Read(Parse("BEGIN:VCARD\r\nVERSION:4.0\r\nKIND:org\r\nFN:Contoso\r\nMEMBER:urn:uuid:x\r\nEND:VCARD\r\n")).MemberUids);
    }

    [Fact]
    public void Renaming_an_apple_group_updates_fn_and_n_only()
    {
        VCardDocument group = Parse(AppleGroup);

        VCardDocument renamed = VCardGroups.Rename(group, " 家人 ");

        AssertDiff(group, renamed, ["N:朋友", "FN:朋友"], ["N:家人", "FN:家人"]);
        Assert.Equal("家人", VCardContacts.Read(renamed).Card.DisplayName);
    }

    [Fact]
    public void Renaming_a_kind_group_updates_fn_only()
    {
        VCardDocument group = Parse(KindGroup);

        AssertDiff(group, VCardGroups.Rename(group, "Release Team"), ["FN:Project Team"], ["FN:Release Team"]);
    }

    [Fact]
    public void Adding_members_appends_new_uids_after_the_last_member_and_skips_existing_ones()
    {
        VCardDocument group = Parse(AppleGroup);

        VCardDocument changed = VCardGroups.AddMembers(group, ["0E2A4C6E-8A0C-4E2A-9C4E-6A8C0E2A4C6E", "urn:uuid:4a1f3f56-0c3b-4c6f-9c45-1d2e3f4a5b6c", " "]);

        AssertDiff(group, changed, [], ["X-ADDRESSBOOKSERVER-MEMBER:urn:uuid:0E2A4C6E-8A0C-4E2A-9C4E-6A8C0E2A4C6E"]);
        string[] lines = Lines(changed);
        Assert.Equal("X-ADDRESSBOOKSERVER-MEMBER:mailto:someone@example.com", lines[Array.IndexOf(lines, "X-ADDRESSBOOKSERVER-MEMBER:urn:uuid:0E2A4C6E-8A0C-4E2A-9C4E-6A8C0E2A4C6E") - 1]);
        Assert.Equal(
            ["4A1F3F56-0C3B-4C6F-9C45-1D2E3F4A5B6C", "5b9c3e9a-1d2e-4f3a-8b4c-6d7e8f9a0b1c", "0E2A4C6E-8A0C-4E2A-9C4E-6A8C0E2A4C6E"],
            VCardContacts.Read(changed).MemberUids);
    }

    [Fact]
    public void Adding_members_to_a_kind_group_uses_member()
    {
        VCardDocument group = Parse(KindGroup);

        VCardDocument changed = VCardGroups.AddMembers(group, ["11111111-2222-4333-8444-555555555555"]);

        string[] lines = Lines(changed);
        Assert.Equal("MEMBER:urn:uuid:11111111-2222-4333-8444-555555555555", lines[Array.IndexOf(lines, "MEMBER:urn:uuid:0e2a4c6e-8a0c-4e2a-9c4e-6a8c0e2a4c6e") + 1]);
        AssertDiff(group, changed, [], ["MEMBER:urn:uuid:11111111-2222-4333-8444-555555555555"]);
    }

    [Fact]
    public void Removing_members_deletes_only_their_lines()
    {
        VCardDocument group = Parse(KindGroup);

        VCardDocument changed = VCardGroups.RemoveMembers(group, ["5B9C3E9A-1D2E-4F3A-8B4C-6D7E8F9A0B1C", "not-a-member"]);

        AssertDiff(group, changed, ["MEMBER:urn:uuid:5b9c3e9a-1d2e-4f3a-8b4c-6d7e8f9a0b1c"], []);
        Assert.Equal(["0e2a4c6e-8a0c-4e2a-9c4e-6a8c0e2a4c6e"], VCardContacts.Read(changed).MemberUids);
    }

    [Fact]
    public void A_new_kind_group_is_written_in_version_4_and_reads_back()
    {
        VCardDocument group = VCardGroups.Create(
            "Project Team",
            ["5b9c3e9a-1d2e-4f3a-8b4c-6d7e8f9a0b1c", "urn:uuid:0e2a4c6e-8a0c-4e2a-9c4e-6a8c0e2a4c6e", "5B9C3E9A-1D2E-4F3A-8B4C-6D7E8F9A0B1C"],
            VCardGroupForm.Kind,
            VCardVersion.Version40,
            FixedRandom);

        Assert.Equal(
            "BEGIN:VCARD\r\n" +
            "VERSION:4.0\r\n" +
            "PRODID:-//MailDesk//Contacts//EN\r\n" +
            $"UID:urn:uuid:{FixedUuid}\r\n" +
            "KIND:group\r\n" +
            "FN:Project Team\r\n" +
            "MEMBER:urn:uuid:5b9c3e9a-1d2e-4f3a-8b4c-6d7e8f9a0b1c\r\n" +
            "MEMBER:urn:uuid:0e2a4c6e-8a0c-4e2a-9c4e-6a8c0e2a4c6e\r\n" +
            "END:VCARD\r\n",
            group.ToText());
        VCardContact read = VCardContacts.Read(Reparse(group));
        Assert.Equal(VCardGroupForm.Kind, read.GroupForm);
        Assert.Equal(FixedUuid, read.Uid);
        Assert.Equal(["5b9c3e9a-1d2e-4f3a-8b4c-6d7e8f9a0b1c", "0e2a4c6e-8a0c-4e2a-9c4e-6a8c0e2a4c6e"], read.MemberUids);
    }

    [Fact]
    public void A_new_apple_group_is_written_in_version_3_with_n_and_reads_back()
    {
        VCardDocument group = VCardGroups.Create("朋友", ["4A1F3F56-0C3B-4C6F-9C45-1D2E3F4A5B6C"], VCardGroupForm.AddressBookServer, VCardVersion.Version30, FixedRandom);

        Assert.Equal(
            "BEGIN:VCARD\r\n" +
            "VERSION:3.0\r\n" +
            "PRODID:-//MailDesk//Contacts//EN\r\n" +
            $"UID:{FixedUuid}\r\n" +
            "X-ADDRESSBOOKSERVER-KIND:group\r\n" +
            "FN:朋友\r\n" +
            "N:朋友;;;;\r\n" +
            "X-ADDRESSBOOKSERVER-MEMBER:urn:uuid:4A1F3F56-0C3B-4C6F-9C45-1D2E3F4A5B6C\r\n" +
            "END:VCARD\r\n",
            group.ToText());
        VCardContact read = VCardContacts.Read(Reparse(group));
        Assert.Equal(VCardGroupForm.AddressBookServer, read.GroupForm);
        Assert.Equal("朋友", read.Card.DisplayName);
        Assert.Equal(["4A1F3F56-0C3B-4C6F-9C45-1D2E3F4A5B6C"], read.MemberUids);
    }

    [Fact]
    public void Member_changes_need_a_group_card_that_can_be_written()
    {
        Assert.Throws<ArgumentException>(() => VCardGroups.AddMembers(Parse(Apple30), ["x"]));
        VCardDocument old = Parse("BEGIN:VCARD\r\nVERSION:2.1\r\nFN:Old\r\nX-ADDRESSBOOKSERVER-KIND:group\r\nEND:VCARD\r\n");
        Assert.True(VCardContacts.Read(old).IsGroup);
        Assert.Throws<NotSupportedException>(() => VCardGroups.Rename(old, "New"));
        Assert.Throws<NotSupportedException>(() => VCardGroups.RemoveMembers(old, ["x"]));
    }

    [Fact]
    public void Editing_a_group_card_as_a_contact_keeps_its_members()
    {
        VCardDocument group = Parse(KindGroup);
        ContactCard card = VCardContacts.Read(group).Card;

        VCardDocument changed = VCardContacts.Apply(group, card, card with { Note = "Weekly sync" });

        AssertDiff(group, changed, [], ["NOTE:Weekly sync"]);
        Assert.Equal(VCardContacts.Read(group).MemberUids, VCardContacts.Read(changed).MemberUids);
    }
}
