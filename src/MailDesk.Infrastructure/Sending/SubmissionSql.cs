using System.Text.Encodings.Web;
using System.Text.Json;
using System.Text.Unicode;
using MailDesk.Core.Mailbox;
using MailDesk.Core.Sending;
using MailDesk.Infrastructure.Storage.Mail;
using Microsoft.Data.Sqlite;

namespace MailDesk.Infrastructure.Sending;

/// <summary>寄送資料表中的列舉值名稱與 JSON 欄位的格式。</summary>
internal static class SubmissionSql
{
    public const string Scheduled = "scheduled";
    public const string Queued = "queued";
    public const string Submitting = "submitting";
    public const string Unknown = "unknown";
    public const string Attention = "attention";
    public const string Accepted = "accepted";

    public const string CopyNotStarted = "not_started";
    public const string CopyNotNeeded = "not_needed";
    public const string CopyDone = "done";

    /// <summary>結果待確認的寄送已要求核對、還沒有結果。</summary>
    public const string ReconcileRequested = "requested";

    /// <summary>核對在寄件備份中找不到郵件。</summary>
    public const string ReconcileNotFound = "not_found";

    public const string ScheduleMissedReason = "schedule_missed";

    /// <summary>設定檔由備份還原時還沒寄出的寄送。</summary>
    public const string RestoredReason = "restored";

    public const string SchedulePending = "pending";
    public const string ScheduleMissed = "missed";
    public const string ScheduleCancelled = "cancelled";

    // 中日韓文字不轉成 \u 跳脫，資料庫中的文字可以直接閱讀；HTML 的特殊字元仍會跳脫
    private static readonly JsonWriterOptions WriterOptions = new() { Encoder = JavaScriptEncoder.Create(UnicodeRanges.All) };

    /// <summary>在唯讀連線的讀取交易中讀出所有結果列。</summary>
    public static List<T> Query<T>(
        SqliteConnection connection,
        SqliteTransaction transaction,
        string sql,
        Func<SqliteDataReader, T> map,
        params (string Name, object? Value)[] parameters)
    {
        using SqliteCommand command = connection.CreateCommand();
        command.Transaction = transaction;
#pragma warning disable CA2100 // 只有寄送程式中的常數 SQL，值一律以參數傳遞
        command.CommandText = sql;
#pragma warning restore CA2100
        foreach ((string name, object? value) in parameters)
        {
            command.Parameters.AddWithValue(name, value ?? DBNull.Value);
        }

        using SqliteDataReader reader = command.ExecuteReader();
        var rows = new List<T>();
        while (reader.Read())
        {
            rows.Add(map(reader));
        }

        return rows;
    }

    public static string Name(SubmissionState state) => state switch
    {
        SubmissionState.Scheduled => Scheduled,
        SubmissionState.Queued => Queued,
        SubmissionState.Submitting => Submitting,
        SubmissionState.OutcomeUnknown => Unknown,
        SubmissionState.NeedsAttention => Attention,
        SubmissionState.Accepted => Accepted,
        _ => throw new ArgumentOutOfRangeException(nameof(state), state, null),
    };

    public static SubmissionState ParseState(string name) => name switch
    {
        Scheduled => SubmissionState.Scheduled,
        Queued => SubmissionState.Queued,
        Submitting => SubmissionState.Submitting,
        Unknown => SubmissionState.OutcomeUnknown,
        Attention => SubmissionState.NeedsAttention,
        Accepted => SubmissionState.Accepted,
        _ => throw new InvalidOperationException($"Unknown submission state '{name}'."),
    };

    public static string Name(SubmissionAttentionReason reason) => reason switch
    {
        SubmissionAttentionReason.SenderDeleted => "sender_deleted",
        SubmissionAttentionReason.AccountDisabled => "account_disabled",
        SubmissionAttentionReason.OutgoingSettingsChanged => "outgoing_settings_changed",
        SubmissionAttentionReason.RecipientsRejected => "recipients_rejected",
        SubmissionAttentionReason.MessageTooLarge => "message_too_large",
        SubmissionAttentionReason.SenderRejected => "sender_rejected",
        SubmissionAttentionReason.AuthenticationMethodDisabled => "authentication_method_disabled",
        SubmissionAttentionReason.CertificateUntrusted => "certificate_untrusted",
        SubmissionAttentionReason.ServerRejected => "server_rejected",
        SubmissionAttentionReason.TooManyTemporaryFailures => "too_many_temporary_failures",
        SubmissionAttentionReason.ScheduleMissed => ScheduleMissedReason,
        SubmissionAttentionReason.Restored => RestoredReason,
        _ => throw new ArgumentOutOfRangeException(nameof(reason), reason, null),
    };

    public static SubmissionAttentionReason ParseAttentionReason(string name) => name switch
    {
        "sender_deleted" => SubmissionAttentionReason.SenderDeleted,
        "account_disabled" => SubmissionAttentionReason.AccountDisabled,
        "outgoing_settings_changed" => SubmissionAttentionReason.OutgoingSettingsChanged,
        "recipients_rejected" => SubmissionAttentionReason.RecipientsRejected,
        "message_too_large" => SubmissionAttentionReason.MessageTooLarge,
        "sender_rejected" => SubmissionAttentionReason.SenderRejected,
        "authentication_method_disabled" => SubmissionAttentionReason.AuthenticationMethodDisabled,
        "certificate_untrusted" => SubmissionAttentionReason.CertificateUntrusted,
        "server_rejected" => SubmissionAttentionReason.ServerRejected,
        "too_many_temporary_failures" => SubmissionAttentionReason.TooManyTemporaryFailures,
        ScheduleMissedReason => SubmissionAttentionReason.ScheduleMissed,
        RestoredReason => SubmissionAttentionReason.Restored,
        _ => throw new InvalidOperationException($"Unknown attention reason '{name}'."),
    };

    public static string Name(SendAction action) => action switch
    {
        SendAction.Send => "send",
        SendAction.SendAndArchive => "send_and_archive",
        _ => throw new ArgumentOutOfRangeException(nameof(action), action, null),
    };

    public static SendAction ParseSendAction(string name) => name switch
    {
        "send" => SendAction.Send,
        "send_and_archive" => SendAction.SendAndArchive,
        _ => throw new InvalidOperationException($"Unknown send action '{name}'."),
    };

    public static string Name(SubmissionReplyKind kind) => kind switch
    {
        SubmissionReplyKind.Reply => "reply",
        SubmissionReplyKind.Forward => "forward",
        _ => throw new ArgumentOutOfRangeException(nameof(kind), kind, null),
    };

    public static SubmissionReplyKind ParseReplyKind(string name) => name switch
    {
        "reply" => SubmissionReplyKind.Reply,
        "forward" => SubmissionReplyKind.Forward,
        _ => throw new InvalidOperationException($"Unknown reply kind '{name}'."),
    };

    public static string Name(SentCopyPolicy policy) => policy switch
    {
        SentCopyPolicy.ServerSaves => "server_saves",
        SentCopyPolicy.CheckThenAppend => "check_then_append",
        _ => throw new ArgumentOutOfRangeException(nameof(policy), policy, null),
    };

    public static SentCopyPolicy ParseCopyPolicy(string name) => name switch
    {
        "server_saves" => SentCopyPolicy.ServerSaves,
        "check_then_append" => SentCopyPolicy.CheckThenAppend,
        _ => throw new InvalidOperationException($"Unknown sent copy policy '{name}'."),
    };

    public static string Name(SentCopyState state) => state switch
    {
        SentCopyState.NotStarted => CopyNotStarted,
        SentCopyState.NotNeeded => CopyNotNeeded,
        SentCopyState.Pending => "pending",
        SentCopyState.Checking => "checking",
        SentCopyState.Appending => "appending",
        SentCopyState.OutcomeUnknown => "unknown",
        SentCopyState.Done => CopyDone,
        SentCopyState.Failed => "failed",
        _ => throw new ArgumentOutOfRangeException(nameof(state), state, null),
    };

    public static SentCopyState ParseCopyState(string name) => name switch
    {
        CopyNotStarted => SentCopyState.NotStarted,
        CopyNotNeeded => SentCopyState.NotNeeded,
        "pending" => SentCopyState.Pending,
        "checking" => SentCopyState.Checking,
        "appending" => SentCopyState.Appending,
        "unknown" => SentCopyState.OutcomeUnknown,
        CopyDone => SentCopyState.Done,
        "failed" => SentCopyState.Failed,
        _ => throw new InvalidOperationException($"Unknown sent copy state '{name}'."),
    };

    /// <summary>信封：<c>{"from": 位址, "recipients": [位址, ...]}</c>。</summary>
    public static string Envelope(SubmissionEnvelope envelope)
    {
        using var buffer = new MemoryStream();
        using (var writer = new Utf8JsonWriter(buffer, WriterOptions))
        {
            writer.WriteStartObject();
            writer.WriteString("from", envelope.From);
            writer.WriteStartArray("recipients");
            foreach (string recipient in envelope.Recipients)
            {
                writer.WriteStringValue(recipient);
            }

            writer.WriteEndArray();
            writer.WriteEndObject();
        }

        return System.Text.Encoding.UTF8.GetString(buffer.ToArray());
    }

    public static SubmissionEnvelope Envelope(string json)
    {
        using var document = JsonDocument.Parse(json);
        JsonElement root = document.RootElement;
        string from = root.GetProperty("from").GetString() ?? string.Empty;
        List<string> recipients = [.. root.GetProperty("recipients").EnumerateArray().Select(item => item.GetString() ?? string.Empty)];
        return new SubmissionEnvelope(from, recipients);
    }

    /// <summary>收件者清單：與郵件位址相同的 <c>[{"name", "address"}]</c>。</summary>
    public static string Recipients(IEnumerable<EmailAddress> recipients) => MailJson.List(recipients);

    public static List<EmailAddress> Recipients(string json)
    {
        using var document = JsonDocument.Parse(json);
        var list = new List<EmailAddress>();
        foreach (JsonElement item in document.RootElement.EnumerateArray())
        {
            string? name = item.TryGetProperty("name", out JsonElement n) && n.ValueKind == JsonValueKind.String ? n.GetString() : null;
            string address = item.TryGetProperty("address", out JsonElement a) && a.ValueKind == JsonValueKind.String ? a.GetString()! : string.Empty;
            list.Add(new EmailAddress(name, address));
        }

        return list;
    }

    /// <summary>被拒的收件者：<c>[{"address", "code", "message"}]</c>；沒有時是 <see langword="null"/>（欄位存 NULL）。</summary>
    public static string? Rejected(IReadOnlyList<RejectedRecipient> rejected)
    {
        if (rejected.Count == 0)
        {
            return null;
        }

        using var buffer = new MemoryStream();
        using (var writer = new Utf8JsonWriter(buffer, WriterOptions))
        {
            writer.WriteStartArray();
            foreach (RejectedRecipient recipient in rejected)
            {
                writer.WriteStartObject();
                writer.WriteString("address", recipient.Address);
                writer.WriteString("code", recipient.Code);
                writer.WriteString("message", recipient.Message);
                writer.WriteEndObject();
            }

            writer.WriteEndArray();
        }

        return System.Text.Encoding.UTF8.GetString(buffer.ToArray());
    }

    public static IReadOnlyList<RejectedRecipient> Rejected(string? json)
    {
        if (json is null)
        {
            return [];
        }

        using var document = JsonDocument.Parse(json);
        return
        [
            .. document.RootElement.EnumerateArray().Select(item => new RejectedRecipient(
                item.GetProperty("address").GetString() ?? string.Empty,
                item.GetProperty("code").GetString() ?? string.Empty,
                item.TryGetProperty("message", out JsonElement message) && message.ValueKind == JsonValueKind.String ? message.GetString() : null)),
        ];
    }
}
