using MailDesk.Core.Reminders;
using MailDesk.Core.Sending;
using MailDesk.Infrastructure.Storage;
using MailDesk.Infrastructure.Storage.Mail;

namespace MailDesk.Infrastructure.Reminders;

/// <summary>撰寫時「若沒有回覆就提醒我」的記錄，在凍結的交易中呼叫。</summary>
public static class ReminderRequests
{
    /// <summary>
    /// 在凍結的交易中為剛建立的寄送記錄提醒的要求：帳號、寄出的郵件的 Message-ID 與（回覆時的）來源郵件取自寄送。
    /// 要求在寄送被接受時生效；寄送在那之前被刪除（返回草稿、捨棄）時隨之刪除，都由資料庫的觸發程序處理。
    /// </summary>
    /// <exception cref="InvalidOperationException">寄送不存在。</exception>
    public static void Record(IWriteTransaction transaction, SubmissionId submission, ReminderRequest request, DateTimeOffset now)
    {
        ArgumentNullException.ThrowIfNull(transaction);
        ArgumentNullException.ThrowIfNull(request);
        int written = transaction.Execute(
            """
            INSERT INTO reminder_request (submission_id, account_id, header_message_id, source_message_id, delay_ms, due_at, created_at)
            SELECT id, account_id, header_message_id, CASE WHEN reply_kind = 'reply' THEN source_message_id END, @delay, @due, @now
            FROM submission WHERE id = @id
            """,
            ("@id", submission.Value),
            ("@delay", request.Delay is { } delay ? (long)delay.TotalMilliseconds : null),
            ("@due", request.DueAt?.ToUnixTimeMilliseconds()),
            ("@now", now.ToUnixTimeMilliseconds()));
        if (written != 1)
        {
            throw new InvalidOperationException("The submission of the reminder request does not exist.");
        }
    }
}
