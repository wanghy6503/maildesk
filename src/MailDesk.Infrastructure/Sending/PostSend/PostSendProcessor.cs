using MailDesk.Core.Mailbox;
using MailDesk.Core.Operations;
using MailDesk.Core.Sending;
using MailDesk.Infrastructure.Storage;
using MailDesk.Infrastructure.Storage.Mail;
using MailDesk.Infrastructure.Storage.Operations;
using Microsoft.Extensions.Logging;

namespace MailDesk.Infrastructure.Sending.PostSend;

/// <summary>
/// 送出後的處理：已接受的寄送記下的來源郵件，回覆與全部回覆標上已回覆、轉寄與以附件轉寄標上已轉寄；送出動作是寄送並封存時
/// 封存來源郵件的討論串（以沒有資料夾的檢視為準，只處理收件匣中的副本）。每一項都是來源為自動、不加入復原堆疊的批次，
/// 經過與使用者的動作相同的策略與操作日誌，由帳號的同步執行者送到伺服器。
/// </summary>
/// <remarks>
/// 批次與「送出後的處理已完成」在同一個交易中寫入，所以當機之後不會漏做也不會做兩次；來源郵件已被清除時直接標記完成。
/// 日誌只記錄寄送與郵件的識別碼，不記錄位址與主旨。
/// </remarks>
public sealed partial class PostSendProcessor
{
    private const string PendingSql = "SELECT EXISTS (SELECT 1 FROM submission WHERE account_id = @account AND post_send_pending = 1)";

    // 沒有資料夾的檢視：封存只搬收件匣中的副本（使用標籤的帳號是去掉收件匣標籤），已歸檔到其他資料夾的副本不動
    private static readonly MailboxView NoFolderView = new(MailboxViewKind.AllMail);

    private readonly IStorageReader _reader;
    private readonly IStorageWriter _writer;
    private readonly SubmissionStore _submissions;
    private readonly MailOperations _operations;
    private readonly ILogger<PostSendProcessor> _logger;

    /// <param name="reader">唯讀的資料庫讀取；沒有待處理的寄送時只讀取。</param>
    /// <param name="writer">寫入者。</param>
    /// <param name="submissions">寄送的狀態機：讀出與完成送出後的處理。</param>
    /// <param name="operations">郵件操作的入口：在同一個交易中套用策略並寫入日誌。</param>
    /// <param name="logger">日誌。</param>
    public PostSendProcessor(IStorageReader reader, IStorageWriter writer, SubmissionStore submissions, MailOperations operations, ILogger<PostSendProcessor> logger)
    {
        ArgumentNullException.ThrowIfNull(reader);
        ArgumentNullException.ThrowIfNull(writer);
        ArgumentNullException.ThrowIfNull(submissions);
        ArgumentNullException.ThrowIfNull(operations);
        ArgumentNullException.ThrowIfNull(logger);
        _reader = reader;
        _writer = writer;
        _submissions = submissions;
        _operations = operations;
        _logger = logger;
    }

    /// <summary>處理帳號中所有送出後還沒處理的寄送。沒有待處理的寄送時不開寫入交易。</summary>
    /// <returns>完成的寄送數。</returns>
    public async Task<int> ProcessAsync(AccountId account, CancellationToken cancellationToken)
    {
        bool pending = await _reader.ReadAsync(
            (connection, transaction) => SubmissionSql.Query(connection, transaction, PendingSql, r => r.Boolean(0), ("@account", account.Value))[0],
            cancellationToken).ConfigureAwait(false);
        if (!pending)
        {
            return 0;
        }

        return await _writer.ExecuteAsync(WritePriority.Interactive, ChangeOrigin.LocalAction, transaction => Process(transaction, account), cancellationToken).ConfigureAwait(false);
    }

    /// <summary>在呼叫端的寫入交易中處理帳號中所有送出後還沒處理的寄送，依建立的順序。</summary>
    /// <returns>完成的寄送數。</returns>
    public int Process(IWriteTransaction transaction, AccountId account)
    {
        ArgumentNullException.ThrowIfNull(transaction);
        int completed = 0;
        foreach (PostSendWork work in _submissions.ReadPostSendWork(transaction, account))
        {
            if (work.SourceMessage is { } source && ThreadOf(transaction, source) is { } thread)
            {
                if (work.ReplyKind is { } kind)
                {
                    MailActionKind mark = kind == SubmissionReplyKind.Reply ? MailActionKind.MarkAnswered : MailActionKind.MarkForwarded;
                    OperationOutcome outcome = _operations.Perform(transaction, new MailAction(mark, message: source), NoFolderView, [thread], OperationSource.Automatic);
                    LogApplied(work.Submission.Value, source.Value, mark, outcome.Batch is not null);
                }

                if (work.Action == SendAction.SendAndArchive)
                {
                    OperationOutcome outcome = _operations.Perform(transaction, new MailAction(MailActionKind.Archive), NoFolderView, [thread], OperationSource.Automatic);
                    LogApplied(work.Submission.Value, source.Value, MailActionKind.Archive, outcome.Batch is not null);
                }
            }
            else
            {
                LogSourceGone(work.Submission.Value);
            }

            if (_submissions.CompletePostSend(transaction, work.Submission))
            {
                completed++;
            }
        }

        return completed;
    }

    /// <summary>來源郵件所在的討論串；郵件已被清除（或成為孤兒）時為 <see langword="null"/>。</summary>
    private static ThreadId? ThreadOf(IWriteTransaction transaction, MessageId message) =>
        transaction.Int64OrNull("SELECT thread_id FROM message WHERE id = @id AND orphaned_at IS NULL", ("@id", message.Value)) is { } thread
            ? new ThreadId(thread)
            : null;

    [LoggerMessage(Level = LogLevel.Information, Message = "Submission {Submission}: post-send {Action} on message {Message} (batch written: {Written})")]
    private partial void LogApplied(long submission, long message, MailActionKind action, bool written);

    [LoggerMessage(Level = LogLevel.Information, Message = "Submission {Submission}: the source message no longer exists; post-send work completed without changes")]
    private partial void LogSourceGone(long submission);
}
