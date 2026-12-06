using System.Text;
using System.Text.Json;
using MailDesk.Core.Ai.Proposals;
using MailDesk.Core.Compose;
using MailDesk.Core.Mailbox;

namespace MailDesk.Infrastructure.Ai.Proposals;

/// <summary>
/// 提案的參數與結果在資料表中的 JSON。格式依種類固定：
/// 搬移 <c>{"destination":n}</c>；標籤 <c>{"add":[n],"remove":[n]}</c>；稍後處理 <c>{"until":毫秒,"offset":分鐘}</c>；
/// 新的草稿與寄送要求 <c>{"account":n,"to":[],"cc":[],"bcc":[],"subject":"","body":""}</c>；
/// 回覆草稿 <c>{"message":n,"replyAll":false,"body":""}</c>；沒有參數的種類是 <c>{}</c>。
/// 結果是 <c>{"batches":[n],"draft":n 或 null}</c>。
/// </summary>
internal static class AiProposalJson
{
    public static string Write(AiProposalParameters parameters) => Serialize(writer =>
    {
        switch (parameters)
        {
            case MoveParameters move:
                writer.WriteNumber("destination", move.Destination.Value);
                break;
            case LabelParameters label:
                WriteIds(writer, "add", label.Add.Select(folder => folder.Value));
                WriteIds(writer, "remove", label.Remove.Select(folder => folder.Value));
                break;
            case SnoozeParameters snooze:
                writer.WriteNumber("until", snooze.Until.ToUnixTimeMilliseconds());
                writer.WriteNumber("offset", (int)snooze.Until.Offset.TotalMinutes);
                break;
            case DraftParameters draft:
                writer.WriteNumber("account", draft.Account.Value);
                WriteStrings(writer, "to", draft.To);
                WriteStrings(writer, "cc", draft.Cc);
                WriteStrings(writer, "bcc", draft.Bcc);
                writer.WriteString("subject", draft.Subject);
                writer.WriteString("body", draft.Body);
                break;
            case ReplyDraftParameters reply:
                writer.WriteNumber("message", reply.Message.Value);
                writer.WriteBoolean("replyAll", reply.ReplyAll);
                writer.WriteString("body", reply.Body);
                break;
            case NoProposalParameters:
                break;
            default:
                throw new ArgumentException($"Unknown proposal parameters {parameters.GetType().Name}.", nameof(parameters));
        }
    });

    /// <exception cref="JsonException">內容不是這個種類的格式。</exception>
    public static AiProposalParameters Read(AiProposalKind kind, string json)
    {
        using JsonDocument document = JsonDocument.Parse(json);
        JsonElement root = document.RootElement;
        try
        {
            return kind switch
            {
                AiProposalKind.Move => new MoveParameters(new FolderId(root.GetProperty("destination").GetInt64())),
                AiProposalKind.Label => new LabelParameters(
                    [.. Ids(root, "add").Select(id => new FolderId(id))],
                    [.. Ids(root, "remove").Select(id => new FolderId(id))]),
                AiProposalKind.Snooze => new SnoozeParameters(
                    DateTimeOffset.FromUnixTimeMilliseconds(root.GetProperty("until").GetInt64())
                        .ToOffset(TimeSpan.FromMinutes(root.GetProperty("offset").GetInt32()))),
                AiProposalKind.CreateDraft or AiProposalKind.RequestSend => new DraftParameters(
                    new AccountId(root.GetProperty("account").GetInt64()),
                    Strings(root, "to"),
                    Strings(root, "cc"),
                    Strings(root, "bcc"),
                    root.GetProperty("subject").GetString() ?? string.Empty,
                    root.GetProperty("body").GetString() ?? string.Empty),
                AiProposalKind.CreateReplyDraft => new ReplyDraftParameters(
                    new MessageId(root.GetProperty("message").GetInt64()),
                    root.GetProperty("replyAll").GetBoolean(),
                    root.GetProperty("body").GetString() ?? string.Empty),
                _ => NoProposalParameters.Instance,
            };
        }
        catch (Exception exception) when (exception is KeyNotFoundException or InvalidOperationException or FormatException or ArgumentException)
        {
            throw new JsonException($"The stored parameters do not fit {kind}.", exception);
        }
    }

    public static string WriteResult(AiProposalResult result) => Serialize(writer =>
    {
        WriteIds(writer, "batches", result.Batches);
        if (result.Draft is { } draft)
        {
            writer.WriteNumber("draft", draft.Value);
        }
        else
        {
            writer.WriteNull("draft");
        }
    });

    public static AiProposalResult ReadResult(string json)
    {
        using JsonDocument document = JsonDocument.Parse(json);
        JsonElement root = document.RootElement;
        DraftId? draft = root.TryGetProperty("draft", out JsonElement value) && value.ValueKind == JsonValueKind.Number
            ? new DraftId(value.GetInt64())
            : null;
        return new AiProposalResult([.. Ids(root, "batches")], draft);
    }

    /// <summary>
    /// 討論串的寄件者 JSON（<c>[{"name":…,"address":…}]</c>）或郵件的位址 JSON（<c>{"from":[…]}</c>）中的第一個寄件者：
    /// 有名稱時是名稱，否則是位址；沒有時是空字串。內容無法解析時也是空字串（只供顯示）。
    /// </summary>
    public static string FirstSender(string json)
    {
        try
        {
            using JsonDocument document = JsonDocument.Parse(json);
            JsonElement list = document.RootElement;
            if (list.ValueKind == JsonValueKind.Object && !list.TryGetProperty("from", out list))
            {
                return string.Empty;
            }

            if (list.ValueKind != JsonValueKind.Array || list.GetArrayLength() == 0)
            {
                return string.Empty;
            }

            JsonElement first = list[0];
            string? name = first.TryGetProperty("name", out JsonElement n) && n.ValueKind == JsonValueKind.String ? n.GetString()?.Trim() : null;
            string? address = first.TryGetProperty("address", out JsonElement a) && a.ValueKind == JsonValueKind.String ? a.GetString()?.Trim() : null;
            return !string.IsNullOrEmpty(name) ? name : address ?? string.Empty;
        }
        catch (JsonException)
        {
            return string.Empty;
        }
    }

    private static string Serialize(Action<Utf8JsonWriter> body)
    {
        using var stream = new MemoryStream();
        using (var writer = new Utf8JsonWriter(stream))
        {
            writer.WriteStartObject();
            body(writer);
            writer.WriteEndObject();
        }

        return Encoding.UTF8.GetString(stream.ToArray());
    }

    private static void WriteIds(Utf8JsonWriter writer, string name, IEnumerable<long> ids)
    {
        writer.WriteStartArray(name);
        foreach (long id in ids)
        {
            writer.WriteNumberValue(id);
        }

        writer.WriteEndArray();
    }

    private static void WriteStrings(Utf8JsonWriter writer, string name, IEnumerable<string> values)
    {
        writer.WriteStartArray(name);
        foreach (string value in values)
        {
            writer.WriteStringValue(value);
        }

        writer.WriteEndArray();
    }

    private static List<long> Ids(JsonElement root, string name) =>
        root.TryGetProperty(name, out JsonElement list) ? list.EnumerateArray().Select(item => item.GetInt64()).ToList() : [];

    private static string[] Strings(JsonElement root, string name) =>
        root.TryGetProperty(name, out JsonElement list) ? [.. list.EnumerateArray().Select(item => item.GetString() ?? string.Empty)] : [];
}
