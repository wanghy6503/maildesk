using MailDesk.Core.Mailbox;
using MailDesk.Core.Operations;
using MailDesk.Presentation.Commands;
using MailDesk.Presentation.Feedback;
using MailDesk.Presentation.Tests.Operations;

namespace MailDesk.Presentation.Tests.LocalArchive;

/// <summary>
/// 介面對本機封存的郵件操作：刪除一律是永久刪除，所以先確認；需要伺服器角色的命令在作用對象都在本機封存時不可用並說明原因。
/// </summary>
public sealed class LocalArchiveOperationTests
{
    private static readonly AccountId Archive = new(9);
    private static readonly FolderId Imported = new(91);
    private static readonly MailboxView ImportedView = new(MailboxViewKind.Folder, Archive, Imported);

    private static readonly AccountFacts ArchiveFacts = new(Archive, usesLabels: false, canOperate: true, [new CollectionFacts(Imported, FolderRole.General, IsLabel: false)])
    {
        IsLocalArchive = true,
    };

    [Fact]
    public async Task Deleting_archived_mail_is_confirmed_as_a_permanent_delete()
    {
        using var harness = new OperationHarness(ImportedView, new FakeOperationFacts().With(ArchiveFacts, 1));

        Task<OperationOutcome?> run = harness.Service.RunAsync(new MailAction(MailActionKind.Delete), Ops.Ids(1), TestContext.Current.CancellationToken);

        Assert.Empty(harness.Operations.Calls);
        Assert.Single(harness.Confirmation.Shown);
        harness.Confirmation.Shown[0].Result.SetResult(new ConfirmationResult(ConfirmationChoice.Primary, false));
        await run;
        Assert.Single(harness.Operations.Calls);
    }

    [Theory]
    [InlineData(CommandIds.Archive)]
    [InlineData(CommandIds.MarkJunk)]
    [InlineData(CommandIds.Label)]
    [InlineData(CommandIds.RemoveFromView)]
    public void Commands_that_need_a_server_role_explain_that_the_archive_cannot_do_them(string command)
    {
        using var harness = new OperationHarness(ImportedView, new FakeOperationFacts().With(ArchiveFacts, 1));

        string? reason = harness.Availability.FindUnavailableReason(command, new CommandTarget(CommandTargetKind.SelectedConversations, [Ops.T(1)]));

        Assert.Equal(Ops.CommandText["Unavailable.LocalArchive"], reason);
    }

    [Theory]
    [InlineData(CommandIds.MarkRead)]
    [InlineData(CommandIds.ToggleStar)]
    [InlineData(CommandIds.Delete)]
    [InlineData(CommandIds.Move)]
    public void Marking_moving_and_deleting_stay_available(string command)
    {
        using var harness = new OperationHarness(ImportedView, new FakeOperationFacts().With(ArchiveFacts, 1));

        Assert.Null(harness.Availability.FindUnavailableReason(command, new CommandTarget(CommandTargetKind.SelectedConversations, [Ops.T(1)])));
    }
}
