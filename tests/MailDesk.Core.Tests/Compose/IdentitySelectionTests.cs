using MailDesk.Core.Compose;
using MailDesk.Core.Mailbox;
using static MailDesk.Core.Tests.Compose.ComposeFixtures;

namespace MailDesk.Core.Tests.Compose;

public sealed class IdentitySelectionTests
{
    [Fact]
    public void Alias_whose_address_and_name_both_match_is_chosen_immediately()
    {
        // 第一位收件者只有名稱符合 Sales Team（候選），第二位位址與名稱都符合 Help Desk，完整符合優先
        SourceMessage source = Source(to: [A("other@example.net", "Sales Team"), A("support@example.com", "Help Desk")]);

        Assert.Equal(WorkSupport, IdentitySelection.ForReplyOrForward(source, AllIdentities));
    }

    [Fact]
    public void Address_match_with_a_different_name_is_a_candidate()
    {
        SourceMessage source = Source(to: [A("SALES@example.com", "Someone else")]);

        Assert.Equal(WorkAlias, IdentitySelection.ForReplyOrForward(source, AllIdentities));
    }

    [Fact]
    public void Name_match_with_a_different_address_is_a_candidate()
    {
        SourceMessage source = Source(to: [A("unknown@example.net", "Help Desk")]);

        Assert.Equal(WorkSupport, IdentitySelection.ForReplyOrForward(source, AllIdentities));
    }

    [Fact]
    public void First_candidate_wins_when_nothing_matches_fully()
    {
        SourceMessage source = Source(to: [A("x@example.net", "Help Desk")], cc: [A("sales@example.com")]);

        Assert.Equal(WorkSupport, IdentitySelection.ForReplyOrForward(source, AllIdentities));
    }

    [Fact]
    public void Plus_tag_address_matches_an_alias_by_equivalence()
    {
        SourceMessage source = Source(to: [A("Sales+promo@Example.com")]);

        Assert.Equal(WorkAlias, IdentitySelection.ForReplyOrForward(source, AllIdentities));
    }

    [Fact]
    public void Recipients_without_names_do_not_match_aliases_without_names()
    {
        SendingIdentity nameless = WorkAlias with { DisplayName = string.Empty };
        SourceMessage source = Source(to: [A("bob@example.net")]);

        Assert.Equal(WorkAccount, IdentitySelection.ForReplyOrForward(source, [WorkAccount, nameless]));
    }

    [Fact]
    public void Account_identity_is_used_when_no_alias_matches()
    {
        SourceMessage source = Source(to: [A("me@example.com", "Me"), A("bob@example.net", "Bob")]);

        Assert.Equal(WorkAccount, IdentitySelection.ForReplyOrForward(source, AllIdentities));
    }

    [Fact]
    public void Identities_of_other_accounts_are_never_chosen()
    {
        SourceMessage source = Source(to: [A("me@example.org", "Me at home")]);

        Assert.Equal(WorkAccount, IdentitySelection.ForReplyOrForward(source, AllIdentities));
    }

    [Fact]
    public void Resend_uses_the_identity_of_the_source_sender()
    {
        Assert.Equal(WorkAlias, IdentitySelection.ForResend(Source(from: A("Sales@example.com")), AllIdentities));
        Assert.Equal(WorkAlias, IdentitySelection.ForResend(Source(from: A("sales+x@example.com")), AllIdentities));
        Assert.Equal(WorkAccount, IdentitySelection.ForResend(Source(from: A("someone@example.net")), AllIdentities));
    }

    [Fact]
    public void New_message_in_a_single_account_view_uses_that_account_identity()
    {
        Assert.Equal(HomeAccount, IdentitySelection.ForNewMessage(AllIdentities, Home, WorkAlias.Id));
    }

    [Fact]
    public void New_message_with_only_one_account_uses_its_account_identity()
    {
        Assert.Equal(WorkAccount, IdentitySelection.ForNewMessage([WorkAccount, WorkAlias], viewAccount: null, defaultIdentity: null));
    }

    [Fact]
    public void New_message_in_a_unified_view_uses_the_default_identity()
    {
        Assert.Equal(WorkAlias, IdentitySelection.ForNewMessage(AllIdentities, viewAccount: null, WorkAlias.Id));
    }

    [Fact]
    public void New_message_with_several_accounts_and_no_default_has_no_identity()
    {
        Assert.Null(IdentitySelection.ForNewMessage(AllIdentities, viewAccount: null, defaultIdentity: null));
        Assert.Null(IdentitySelection.ForNewMessage(AllIdentities, viewAccount: null, new IdentityId(999)));
        Assert.Null(IdentitySelection.ForNewMessage(AllIdentities, new AccountId(3), defaultIdentity: null));
    }
}
