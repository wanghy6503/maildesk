using System.Globalization;
using MailDesk.Core.Sending;
using MailDesk.Presentation.Localization;
using MailDesk.Presentation.Sending;

namespace MailDesk.Presentation.Outbox;

/// <summary>待寄匣的一組。</summary>
public enum OutboxGroup
{
    /// <summary>等待：排程中、待送出、提交中。</summary>
    Waiting,

    /// <summary>需要處理：結果待確認、需要處理，以及寄件副本失敗的已接受寄送。</summary>
    Attention,

    /// <summary>完成：已接受（寄件副本沒有失敗）。</summary>
    Done,
}

/// <summary>待寄匣的分組、狀態文字與詳細區的說明；全部只依讀取到的寄送決定，不推測狀態。</summary>
internal static class OutboxText
{
    private static StringTable Text => OutboxStrings.Table;

    /// <summary>寄送屬於哪一組。</summary>
    public static OutboxGroup GroupOf(OutboxEntry entry) => entry.State switch
    {
        SubmissionState.Scheduled or SubmissionState.Queued or SubmissionState.Submitting => OutboxGroup.Waiting,
        SubmissionState.OutcomeUnknown or SubmissionState.NeedsAttention => OutboxGroup.Attention,
        _ => entry.Copy.State == SentCopyState.Failed ? OutboxGroup.Attention : OutboxGroup.Done,
    };

    public static string GroupTitle(OutboxGroup group) => Text["Group." + group];

    /// <summary>
    /// 清單與詳細區的狀態文字：倒數的剩餘秒數（無條件進位，最少 0）、延後寄送的時間、離線時的等待連線、
    /// 需要處理的原因與已接受時寄件副本的進度。
    /// </summary>
    public static string Status(OutboxEntry entry, DateTimeOffset now, TimeZoneInfo zone, bool offline) => entry.State switch
    {
        SubmissionState.Scheduled => entry.Schedule switch
        {
            { IsDelayed: true } schedule => Text.Format("Status.Delayed", Time(schedule.DueAt, now, zone)),
            { } schedule => Text.Format("Status.Countdown", CountdownSeconds(schedule.DueAt, now)),
            null => Text["Status.ScheduledUnknown"],
        },
        SubmissionState.Queued => Text[offline ? "Status.QueuedOffline" : "Status.Queued"],
        SubmissionState.Submitting => Text["Status.Submitting"],
        SubmissionState.OutcomeUnknown => Text["Status.OutcomeUnknown"],
        SubmissionState.NeedsAttention => Text.Format(
            "Status.NeedsAttention",
            entry.AttentionReason is { } reason ? SendingText.AttentionReason(reason) : SendingText.ErrorReason(entry.LastError?.Reason)),
        _ => Text.Format("Status.Accepted", CopyProgress(entry.Copy.State)),
    };

    /// <summary>倒數的剩餘秒數：無條件進位，最少 0。</summary>
    public static int CountdownSeconds(DateTimeOffset dueAt, DateTimeOffset now) =>
        Math.Max(0, (int)Math.Ceiling((dueAt - now).TotalSeconds));

    /// <summary>需要每秒更新狀態文字：排程中的送出前倒數。</summary>
    public static bool IsCountingDown(OutboxEntry entry) =>
        entry.State == SubmissionState.Scheduled && entry.Schedule is { IsDelayed: false };

    /// <summary>每列的時間：排程中是預定的時間，已接受是接受的時間，其他是凍結的時間。</summary>
    public static string RowTime(OutboxEntry entry, DateTimeOffset now, TimeZoneInfo zone) => Time(
        entry.State == SubmissionState.Scheduled && entry.Schedule is { } schedule ? schedule.DueAt
            : entry.AcceptedAt ?? entry.CreatedAt,
        now,
        zone);

    /// <summary>今天的時間只顯示時刻，其他日子顯示日期與時刻。</summary>
    public static string Time(DateTimeOffset value, DateTimeOffset now, TimeZoneInfo zone)
    {
        DateTimeOffset local = TimeZoneInfo.ConvertTime(value, zone);
        DateTimeOffset today = TimeZoneInfo.ConvertTime(now, zone);
        return local.ToString(local.Date == today.Date ? "t" : "g", CultureInfo.CurrentCulture);
    }

    /// <summary>詳細區的完整時間：日期與時刻。</summary>
    public static string FullTime(DateTimeOffset value, TimeZoneInfo zone) =>
        TimeZoneInfo.ConvertTime(value, zone).ToString("g", CultureInfo.CurrentCulture);

    /// <summary>清單的收件者摘要：一位或兩位時列出名稱（沒有名稱時是位址），更多時列出前兩位與總人數。</summary>
    public static string Recipients(OutboxEntry entry)
    {
        List<string> names = [.. entry.Recipients.Select(address => string.IsNullOrWhiteSpace(address.DisplayName) ? address.Address : address.DisplayName.Trim())];
        return names.Count switch
        {
            0 => Text["NoRecipients"],
            1 => names[0],
            2 => Text.Format("Recipients.Two", names[0], names[1]),
            _ => Text.Format("Recipients.More", names[0], names[1], names.Count),
        };
    }

    public static string AllRecipients(OutboxEntry entry) => entry.Recipients.Count == 0
        ? Text["NoRecipients"]
        : string.Join(Text["ListSeparator"], entry.Recipients.Select(address =>
            string.IsNullOrWhiteSpace(address.DisplayName) ? address.Address : address.DisplayName.Trim() + " <" + address.Address + ">"));

    public static string Subject(OutboxEntry entry) =>
        string.IsNullOrWhiteSpace(entry.Subject) ? Text["NoSubject"] : entry.Subject;

    /// <summary>不允許時以命令結果帶回的目前狀態說明；提交中特別說明「已經開始寄送」。</summary>
    public static string NotAllowed(SubmissionAction action, SubmissionState? current) => current switch
    {
        SubmissionState.Submitting => Text.Format("NotAllowed.Started", ActionLabel(action)),
        { } state => Text.Format("NotAllowed", ActionLabel(action), Text["State." + state]),
        null => Text["NotFound"],
    };

    public static string ActionLabel(SubmissionAction action) => Text["Action." + action];

    /// <summary>詳細區「提交」這一行的說明：結果不明與核對的進度、需要處理的原因、重試、最後的錯誤、被拒的收件者與伺服器的回應。</summary>
    public static IReadOnlyList<string> SubmissionLines(OutboxEntry entry, TimeZoneInfo zone, bool paused)
    {
        var lines = new List<string>();
        switch (entry.State)
        {
            case SubmissionState.OutcomeUnknown:
                lines.Add(Text["Detail.OutcomeUnknown"]);
                switch (entry.Reconciliation)
                {
                    case { State: ReconciliationState.Requested }:
                        lines.Add(Text["Detail.ReconcileRequested"]);
                        break;
                    case { State: ReconciliationState.NotFound } found:
                        lines.Add(Text["Detail.ReconcileNotFound"]);
                        if (found.CheckedAt is { } checkedAt)
                        {
                            lines.Add(Text.Format("Detail.ReconcileCheckedAt", FullTime(checkedAt, zone)));
                        }

                        break;
                }

                break;
            case SubmissionState.NeedsAttention when entry.AttentionReason is { } reason && Help(reason, entry, zone) is { } help:
                lines.Add(help);
                break;
            case SubmissionState.Queued when entry.NextAttemptAt is { } next && entry.Attempts > 0:
                lines.Add(Text.Format("Detail.Retrying", entry.Attempts, FullTime(next, zone)));
                break;
            case SubmissionState.Accepted when entry.AcceptedAt is { } acceptedAt:
                lines.Add(Text.Format("Detail.Accepted", FullTime(acceptedAt, zone)));
                break;
        }

        if (paused && entry.State is SubmissionState.Scheduled or SubmissionState.Queued)
        {
            lines.Add(Text["Detail.Paused"]);
        }

        if (entry.LastError is { } error)
        {
            string reasonText = SendingText.ErrorReason(error.Reason);
            lines.Add(error.Code is { Length: > 0 } code
                ? Text.Format("Detail.LastErrorWithCode", reasonText, code)
                : Text.Format("Detail.LastError", reasonText));
        }

        if (entry.RejectedRecipients.Count > 0)
        {
            lines.Add(Text["Detail.Rejected"]);
            foreach (RejectedRecipient rejected in entry.RejectedRecipients)
            {
                string reply = string.IsNullOrWhiteSpace(rejected.Message) ? rejected.Code : rejected.Code + " " + rejected.Message.Trim();
                lines.Add(Text.Format("Detail.RejectedRecipient", rejected.Address, reply));
            }
        }

        if (!string.IsNullOrWhiteSpace(entry.ServerResponse))
        {
            lines.Add(Text.Format("Detail.ServerResponse", entry.ServerResponse.Trim()));
        }

        return lines;
    }

    /// <summary>詳細區「寄件副本」這一行的狀態。</summary>
    public static string CopyState(SentCopyState state) => Text["CopyState." + state];

    /// <summary>詳細區「寄件副本」這一行的說明：最後的錯誤，與失敗時重試副本不會重新寄送的說明。</summary>
    public static IReadOnlyList<string> CopyLines(SentCopyStatus copy)
    {
        var lines = new List<string>();
        if (copy.LastError is { } error && copy.State is not (SentCopyState.Done or SentCopyState.NotNeeded))
        {
            lines.Add(Text.Format("Detail.LastError", CopyError(error.Reason)));
        }

        if (copy.State == SentCopyState.Failed)
        {
            lines.Add(Text["Detail.CopyFailedHelp"]);
        }

        return lines;
    }

    private static string CopyProgress(SentCopyState state) => state switch
    {
        SentCopyState.Done or SentCopyState.NotNeeded => Text["Copy.Saved"],
        SentCopyState.Failed => Text["Copy.Failed"],
        _ => Text["Copy.Saving"],
    };

    private static string CopyError(string reason) => reason switch
    {
        "NoSentFolder" or "SnapshotMissing" or "NotSavedByServer" => Text["CopyError." + reason],
        _ => Text["CopyError.Other"],
    };

    private static string? Help(SubmissionAttentionReason reason, OutboxEntry entry, TimeZoneInfo zone) => reason switch
    {
        SubmissionAttentionReason.SenderDeleted
            or SubmissionAttentionReason.AccountDisabled
            or SubmissionAttentionReason.OutgoingSettingsChanged
            or SubmissionAttentionReason.Restored => Text["Detail.Help." + reason],

        // 錯過的排程在一段時間後被清理，屆時讀不到原本的時間
        SubmissionAttentionReason.ScheduleMissed => entry.Schedule is { } schedule
            ? Text.Format("Detail.Help.ScheduleMissed", FullTime(schedule.DueAt, zone))
            : Text["Detail.Help.ScheduleMissedUnknown"],
        _ => null,
    };
}
