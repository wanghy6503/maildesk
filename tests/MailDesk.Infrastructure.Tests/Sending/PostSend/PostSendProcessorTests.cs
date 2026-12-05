using Dapper;
using MailDesk.Core.Compose;
using MailDesk.Core.Mailbox;
using MailDesk.Core.Operations;
using MailDesk.Core.Sending;
using MailDesk.Infrastructure.Sending.PostSend;
using MailDesk.Infrastructure.Storage.Mail;
using MailDesk.Infrastructure.Storage.Operations;
using MailDesk.Infrastructure.Tests.Storage.Mail;
using Microsoft.Extensions.Logging.Abstractions;

namespace MailDesk.Infrastructure.Tests.Sending.PostSend;

/// <summary>
/// 送出後的處理：回覆標上已回覆、轉寄標上已轉寄、寄送並封存把來源討論串移出收件匣；每一項是來源為自動的批次，
/// 與「送出後的處理已完成」在同一個交易中寫入。來源郵件已被清除時直接完成；沒有待處理的寄送時不寫入。
/// </summary>
public sealed class PostSendProcessorTests : IDisposable
{
    private readonly SendingFixture _fixture = new();
    private readonly PostSendProcessor _processor;

    public PostSendProcessorTests()
    {
        var operations = new MailOperations(_fixture.Writer, new OperationLog(_fixture.Time), new MailActionPlanner());
        _processor = new PostSendProcessor(_fixture.Reader, _fixture.Writer, _fixture.Store, operations, NullLogger<PostSendProcessor>.Instance);
    }

    private static CancellationToken Token => TestContext.Current.CancellationToken;

    public void Dispose() => _fixture.Dispose();

    public static TheoryData<SubmissionReplyKind, string> Marks => new()
    {
        { SubmissionReplyKind.Reply, "answered" },
        { SubmissionReplyKind.Forward, "forwarded" },
    };

    [Theory]
    [MemberData(nameof(Marks))]
    public async Task A_reply_or_forward_marks_every_copy_of_its_source_in_an_automatic_batch(SubmissionReplyKind kind, string flag)
    {
        Source source = await SourceAsync();
        SubmissionId submission = await AcceptedAsync(source, kind, SendAction.Send);

        Assert.Equal(1, await _processor.ProcessAsync(source.Account, Token));

        List<(string Source, string Action, string Kind, string Flag, long Value, long Folder)> operations = await OperationsAsync();
        Assert.Equal(
            [
                ("automatic", flag == "answered" ? nameof(MailActionKind.MarkAnswered) : nameof(MailActionKind.MarkForwarded), "set_flag", flag, 1L, source.Inbox.Value),
                ("automatic", flag == "answered" ? nameof(MailActionKind.MarkAnswered) : nameof(MailActionKind.MarkForwarded), "set_flag", flag, 1L, source.Work.Value),
            ],
            operations);
        Assert.Equal(0L, await _fixture.ScalarAsync<long>("SELECT post_send_pending FROM submission WHERE id = @id", new { id = submission.Value }));

        // 已經處理過的不再處理：沒有待處理的寄送，不再寫入批次
        Assert.Equal(0, await _processor.ProcessAsync(source.Account, Token));
        Assert.Equal(2, (await OperationsAsync()).Count);
    }

    [Fact]
    public async Task Send_and_archive_marks_the_source_and_archives_only_the_inbox_copies_of_its_thread()
    {
        Source source = await SourceAsync();
        await AcceptedAsync(source, SubmissionReplyKind.Reply, SendAction.SendAndArchive);

        await _processor.ProcessAsync(source.Account, Token);

        List<(string Source, string Action, string Kind, string Flag, long Value, long Folder)> operations = await OperationsAsync();
        Assert.Equal(3, operations.Count);
        (string batchSource, string action, string kindName, _, _, long folder) = operations[2];
        Assert.Equal(("automatic", nameof(MailActionKind.Archive), "move", source.Inbox.Value), (batchSource, action, kindName, folder));
        Assert.Equal(source.Archive.Value, await _fixture.ScalarAsync<long>("SELECT destination_id FROM operation WHERE kind = 'move'"));

        // 歸檔在一般資料夾的副本不被搬進封存
        Assert.Equal(1L, await _fixture.ScalarAsync<long>("SELECT count(*) FROM operation_target t JOIN operation o ON o.id = t.operation_id WHERE o.kind = 'move'"));
    }

    [Fact]
    public async Task Automatic_post_send_batches_are_not_undoable()
    {
        Source source = await SourceAsync();
        await AcceptedAsync(source, SubmissionReplyKind.Forward, SendAction.SendAndArchive);

        await _processor.ProcessAsync(source.Account, Token);

        Assert.Equal(["automatic"], await _fixture.QueryAsync<string>("SELECT DISTINCT source FROM operation_batch"));
    }

    [Fact]
    public async Task A_source_that_was_purged_completes_the_work_without_any_operation()
    {
        Source source = await SourceAsync();
        SubmissionId submission = await AcceptedAsync(source, SubmissionReplyKind.Reply, SendAction.SendAndArchive);
        await _fixture.WriteAsync(t => t.Connection.Execute("DELETE FROM message WHERE id = @id", new { id = source.Message.Value }, t.Transaction));

        Assert.Equal(1, await _processor.ProcessAsync(source.Account, Token));

        Assert.Empty(await OperationsAsync());
        Assert.Equal(0L, await _fixture.ScalarAsync<long>("SELECT post_send_pending FROM submission WHERE id = @id", new { id = submission.Value }));
    }

    [Fact]
    public async Task A_source_already_marked_needs_no_operation_but_the_work_is_completed()
    {
        Source source = await SourceAsync(answered: true);
        await AcceptedAsync(source, SubmissionReplyKind.Reply, SendAction.Send);

        Assert.Equal(1, await _processor.ProcessAsync(source.Account, Token));

        Assert.Empty(await OperationsAsync());
    }

    [Fact]
    public async Task Work_of_other_accounts_is_left_for_their_own_sync_actor()
    {
        Source source = await SourceAsync();
        await AcceptedAsync(source, SubmissionReplyKind.Reply, SendAction.Send);
        AccountId other = await _fixture.AddAccountAsync(address: "other@example.com");

        Assert.Equal(0, await _processor.ProcessAsync(other, Token));
        Assert.Equal(1L, await _fixture.ScalarAsync<long>("SELECT post_send_pending FROM submission"));
    }

    /// <summary>來源郵件：帳號的收件匣（UID 1）與一般資料夾（UID 2）各有一份，帳號另有封存資料夾。</summary>
    private async Task<Source> SourceAsync(bool answered = false) =>
        await _fixture.WriteAsync(t =>
        {
            AccountId account = _fixture.Mail.AddAccount(t, new NewAccount("me@example.com", "Me", AccountProvider.Imap));
            FolderId inbox = _fixture.Mail.UpsertCollection(t, account, CollectionKind.Folder, "INBOX", "/", CollectionRole.Inbox);
            FolderId archive = _fixture.Mail.UpsertCollection(t, account, CollectionKind.Folder, "Archive", "/", CollectionRole.Archive);
            FolderId work = _fixture.Mail.UpsertCollection(t, account, CollectionKind.Folder, "Work", "/", CollectionRole.General);
            StoredMessage stored = _fixture.Mail.WriteMessage(t, account, TestMail.Message("<source@example.org>", from: "bob@example.org"));
            PlacementFlagSet flags = PlacementFlagSet.Seen | (answered ? PlacementFlagSet.Answered : PlacementFlagSet.None);
            _fixture.Mail.UpsertPlacement(t, stored.Id, inbox, 5, 1, flags);
            _fixture.Mail.UpsertPlacement(t, stored.Id, work, 5, 2, flags);
            return new Source(account, stored.Id, inbox, archive, work);
        });

    /// <summary>回覆或轉寄這封來源郵件的寄送，已被伺服器接受。</summary>
    private async Task<SubmissionId> AcceptedAsync(Source source, SubmissionReplyKind kind, SendAction action)
    {
        IdentityId identity = await _fixture.AccountIdentityAsync(source.Account);
        DraftId draft = await _fixture.AddDraftAsync(source.Account, identity);
        SubmissionId submission = await _fixture.CreateAsync(SendingFixture.Request(source.Account, identity, draft) with
        {
            SourceMessage = source.Message,
            ReplyKind = kind,
            Action = action,
        });
        await _fixture.StartAsync(submission);
        await _fixture.Service.RecordResultAsync(submission, new SubmissionAccepted(null));
        return submission;
    }

    /// <summary>日誌中的操作：(批次的來源, 批次的動作, 種類, 旗標, 目標值, 資料夾)，依建立的順序。</summary>
    private Task<List<(string Source, string Action, string Kind, string Flag, long Value, long Folder)>> OperationsAsync() =>
        _fixture.QueryAsync<(string, string, string, string, long, long)>(
            """
            SELECT b.source, b.action, o.kind, coalesce(o.flag, ''), coalesce(o.value, 0), o.folder_id
            FROM operation o JOIN operation_batch b ON b.id = o.batch_id ORDER BY o.id
            """);

    private sealed record Source(AccountId Account, MessageId Message, FolderId Inbox, FolderId Archive, FolderId Work);
}
