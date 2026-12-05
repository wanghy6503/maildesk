using System.Globalization;
using System.Text.Encodings.Web;
using System.Text.Json;
using System.Text.Unicode;
using MailDesk.Core.Compose;
using MailDesk.Core.Compose.Drafts;
using MailDesk.Core.Mail;
using MailDesk.Core.Mailbox;

namespace MailDesk.Infrastructure.Storage.Drafts;

/// <summary>草稿資料表中的列舉值名稱、識別的正規化與 JSON 欄位的格式。</summary>
internal static class DraftSql
{
    public const string Editing = "editing";
    public const string Discarded = "discarded";
    public const string Submitted = "submitted";

    public const string Adding = "adding";
    public const string Ready = "ready";
    public const string Failed = "failed";

    /// <summary>
    /// 草稿可能在伺服器上有副本：記錄了副本、已開始上傳（回覆可能遺失），或記錄為已同步。
    /// 這樣的草稿捨棄或寄出之後留給草稿同步刪除伺服器上的副本，本機不自行刪除。
    /// </summary>
    public const string HasServerCopy = "(remote_uid IS NOT NULL OR remote_state IN ('uploading', 'synced'))";

    // 中日韓文字不轉成 \u 跳脫，資料庫中的文字可以直接閱讀
    private static readonly JsonWriterOptions WriterOptions = new() { Encoder = JavaScriptEncoder.Create(UnicodeRanges.All) };

    public static string Name(DraftKind kind) => kind switch
    {
        DraftKind.New => "new",
        DraftKind.Reply => "reply",
        DraftKind.ReplyAll => "reply_all",
        DraftKind.Forward => "forward",
        DraftKind.ForwardAsAttachment => "forward_attachment",
        DraftKind.Resend => "resend",
        _ => throw new ArgumentOutOfRangeException(nameof(kind), kind, null),
    };

    public static DraftKind Kind(string name) => name switch
    {
        "new" => DraftKind.New,
        "reply" => DraftKind.Reply,
        "reply_all" => DraftKind.ReplyAll,
        "forward" => DraftKind.Forward,
        "forward_attachment" => DraftKind.ForwardAsAttachment,
        "resend" => DraftKind.Resend,
        _ => throw new ArgumentOutOfRangeException(nameof(name), name, null),
    };

    public static string Name(DraftFormat format) => format == DraftFormat.Plain ? "plain" : "html";

    public static DraftFormat Format(string name) => name == "plain" ? DraftFormat.Plain : DraftFormat.Html;

    public static DraftState State(string name) => name switch
    {
        Editing => DraftState.Editing,
        Discarded => DraftState.Discarded,
        Submitted => DraftState.Submitted,
        _ => throw new ArgumentOutOfRangeException(nameof(name), name, null),
    };

    public static string Name(DraftAttachmentSource source) => source switch
    {
        DraftAttachmentSource.File => "file",
        DraftAttachmentSource.Message => "message",
        DraftAttachmentSource.Paste => "paste",
        DraftAttachmentSource.Asset => "asset",
        _ => throw new ArgumentOutOfRangeException(nameof(source), source, null),
    };

    public static DraftAttachmentSource Source(string name) => name switch
    {
        "file" => DraftAttachmentSource.File,
        "message" => DraftAttachmentSource.Message,
        "paste" => DraftAttachmentSource.Paste,
        "asset" => DraftAttachmentSource.Asset,
        _ => throw new ArgumentOutOfRangeException(nameof(name), name, null),
    };

    public static string Name(DraftAttachmentFailure failure) => failure switch
    {
        DraftAttachmentFailure.ReadFailed => "read_failed",
        DraftAttachmentFailure.TooLarge => "too_large",
        DraftAttachmentFailure.SourceUnavailable => "source_unavailable",
        _ => throw new ArgumentOutOfRangeException(nameof(failure), failure, null),
    };

    public static DraftAttachmentFailure? Failure(string? name) => name switch
    {
        null => null,
        "too_large" => DraftAttachmentFailure.TooLarge,
        "source_unavailable" => DraftAttachmentFailure.SourceUnavailable,
        _ => DraftAttachmentFailure.ReadFailed,
    };

    public static DraftAttachmentState AttachmentState(string name) => name switch
    {
        Ready => DraftAttachmentState.Ready,
        Failed => DraftAttachmentState.Failed,
        _ => DraftAttachmentState.Adding,
    };

    /// <summary>識別去掉角括號與空白（與郵件的 Message-ID 相同的正規化）；空的時為 <see langword="null"/>。</summary>
    public static string? NormalizeId(string? value)
    {
        string normalized = MessageIdentity.NormalizeMessageId(value);
        return normalized.Length > 0 ? normalized : null;
    }

    /// <summary>正規化的識別加回角括號，給讀取契約與推導使用。</summary>
    public static string Bracketed(string normalized) => "<" + normalized + ">";

    /// <summary>Content-ID 去掉前後空白與一對角括號。</summary>
    public static string? NormalizeContentId(string? contentId)
    {
        string trimmed = contentId?.Trim() ?? string.Empty;
        if (trimmed.Length >= 2 && trimmed[0] == '<' && trimmed[^1] == '>')
        {
            trimmed = trimmed[1..^1].Trim();
        }

        return trimmed.Length > 0 ? trimmed : null;
    }

    /// <summary>草稿的收件者：<c>{"to": [...], "cc": [...], "bcc": [...]}</c>。</summary>
    public static string Addresses(DraftAddresses addresses) =>
        Write(writer =>
        {
            writer.WriteStartObject();
            WriteList(writer, "to", addresses.To);
            WriteList(writer, "cc", addresses.Cc);
            WriteList(writer, "bcc", addresses.Bcc);
            writer.WriteEndObject();
        });

    public static DraftAddresses ReadAddresses(string json)
    {
        using var document = JsonDocument.Parse(json);
        JsonElement root = document.RootElement;
        return new DraftAddresses(ReadList(root, "to"), ReadList(root, "cc"), ReadList(root, "bcc"));
    }

    public static string Strings(IEnumerable<string> values) =>
        Write(writer =>
        {
            writer.WriteStartArray();
            foreach (string value in values)
            {
                writer.WriteStringValue(value);
            }

            writer.WriteEndArray();
        });

    public static List<string> ReadStrings(string json)
    {
        using var document = JsonDocument.Parse(json);
        return [.. document.RootElement.EnumerateArray().Select(item => item.GetString() ?? string.Empty)];
    }

    /// <summary>來源郵件的標頭（推導與之後的互轉使用），來源被清除之後仍可以重建 <see cref="SourceMessage"/>。</summary>
    public static string SourceHeaders(SourceMessage source) =>
        Write(writer =>
        {
            writer.WriteStartObject();
            writer.WriteString("messageId", source.MessageIdHeader);
            writer.WritePropertyName("references");
            writer.WriteStartArray();
            foreach (string reference in source.References)
            {
                writer.WriteStringValue(reference);
            }

            writer.WriteEndArray();
            writer.WritePropertyName("from");
            if (source.From is { } from)
            {
                WriteAddress(writer, from);
            }
            else
            {
                writer.WriteNullValue();
            }

            WriteList(writer, "to", source.To);
            WriteList(writer, "cc", source.Cc);
            WriteList(writer, "replyTo", source.ReplyTo);
            writer.WriteString("subject", source.Subject);
            writer.WriteNumber("date", source.Date.ToUnixTimeMilliseconds());
            writer.WriteEndObject();
        });

    /// <summary>以保存的標頭重建來源郵件；識別碼取自參數（來源已被清除時呼叫端給 0）。</summary>
    public static SourceMessage ReadSourceHeaders(string json, MessageId message, ThreadId thread, AccountId account)
    {
        using var document = JsonDocument.Parse(json);
        JsonElement root = document.RootElement;
        EmailAddress? from = root.TryGetProperty("from", out JsonElement f) && f.ValueKind == JsonValueKind.Object ? ReadAddress(f) : null;
        return new SourceMessage(
            message,
            thread,
            account,
            root.TryGetProperty("messageId", out JsonElement id) && id.ValueKind == JsonValueKind.String ? id.GetString() : null,
            root.TryGetProperty("references", out JsonElement references) && references.ValueKind == JsonValueKind.Array
                ? [.. references.EnumerateArray().Select(item => item.GetString() ?? string.Empty)]
                : [],
            from,
            ReadList(root, "to"),
            ReadList(root, "cc"),
            ReadList(root, "replyTo"),
            root.TryGetProperty("subject", out JsonElement subject) && subject.ValueKind == JsonValueKind.String ? subject.GetString()! : string.Empty,
            DateTimeOffset.FromUnixTimeMilliseconds(root.TryGetProperty("date", out JsonElement date) && date.ValueKind == JsonValueKind.Number ? date.GetInt64() : 0));
    }

    public static string Ids(IEnumerable<long> values) =>
        "[" + string.Join(',', values.Select(v => v.ToString(CultureInfo.InvariantCulture))) + "]";

    private static string Write(Action<Utf8JsonWriter> write)
    {
        using var buffer = new MemoryStream();
        using (var writer = new Utf8JsonWriter(buffer, WriterOptions))
        {
            write(writer);
        }

        return System.Text.Encoding.UTF8.GetString(buffer.ToArray());
    }

    private static void WriteList(Utf8JsonWriter writer, string name, IEnumerable<EmailAddress> addresses)
    {
        writer.WritePropertyName(name);
        writer.WriteStartArray();
        foreach (EmailAddress address in addresses)
        {
            WriteAddress(writer, address);
        }

        writer.WriteEndArray();
    }

    private static void WriteAddress(Utf8JsonWriter writer, EmailAddress address)
    {
        writer.WriteStartObject();
        writer.WriteString("name", address.DisplayName);
        writer.WriteString("address", address.Address);
        writer.WriteEndObject();
    }

    private static List<EmailAddress> ReadList(JsonElement root, string name)
    {
        var list = new List<EmailAddress>();
        if (root.ValueKind != JsonValueKind.Object || !root.TryGetProperty(name, out JsonElement array) || array.ValueKind != JsonValueKind.Array)
        {
            return list;
        }

        foreach (JsonElement item in array.EnumerateArray())
        {
            if (item.ValueKind == JsonValueKind.Object)
            {
                list.Add(ReadAddress(item));
            }
        }

        return list;
    }

    private static EmailAddress ReadAddress(JsonElement item)
    {
        string? displayName = item.TryGetProperty("name", out JsonElement n) && n.ValueKind == JsonValueKind.String ? n.GetString() : null;
        string address = item.TryGetProperty("address", out JsonElement a) && a.ValueKind == JsonValueKind.String ? a.GetString()! : string.Empty;
        return new EmailAddress(displayName, address);
    }
}
