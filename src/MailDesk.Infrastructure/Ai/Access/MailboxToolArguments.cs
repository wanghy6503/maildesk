using System.Diagnostics.CodeAnalysis;
using System.Text;
using System.Text.Json;
using System.Text.Json.Serialization;

namespace MailDesk.Infrastructure.Ai.Access;

/// <summary>
/// 工具參數的型別化剖析：參數必須是 JSON 物件，屬性名稱、型別與必要的屬性都要符合，
/// 未知的屬性、重複的屬性、註解、結尾的逗號與以文字表示的數字都不接受。值的範圍與識別碼的格式由各工具另外檢查。
/// </summary>
internal static class MailboxToolArguments
{
    private static readonly JsonSerializerOptions Options = new()
    {
        UnmappedMemberHandling = JsonUnmappedMemberHandling.Disallow,
        AllowDuplicateProperties = false,
        RespectNullableAnnotations = true,
        RespectRequiredConstructorParameters = true,
        NumberHandling = JsonNumberHandling.Strict,
        PropertyNameCaseInsensitive = false,
        ReadCommentHandling = JsonCommentHandling.Disallow,
        AllowTrailingCommas = false,
        MaxDepth = 8,
    };

    /// <summary>
    /// 剖析參數。空白的文字等於 <c>{}</c>。失敗時 <paramref name="error"/> 是給模型的原因（英文、不含參數的值）。
    /// </summary>
    public static bool TryParse<T>(string? json, [NotNullWhen(true)] out T? value, [NotNullWhen(false)] out string? error)
        where T : class
    {
        value = null;
        string text = string.IsNullOrWhiteSpace(json) ? "{}" : json;
        if (text.Length > MailboxToolCatalog.MaxArgumentsLength)
        {
            error = "the arguments are too long";
            return false;
        }

        try
        {
            value = JsonSerializer.Deserialize<T>(text, Options);
        }
        catch (JsonException exception)
        {
            error = "the arguments do not match the schema" + (SafePath(exception.Path) is { Length: > 0 } path ? " at " + path : string.Empty)
                + " (check property names, value types and required properties)";
            return false;
        }

        if (value is null)
        {
            error = "the arguments must be a JSON object";
            return false;
        }

        error = null;
        return true;
    }

    /// <summary>JSON 路徑中只保留結構的字元，讓原因不會帶出任意的文字。</summary>
    private static string SafePath(string? path)
    {
        if (string.IsNullOrEmpty(path))
        {
            return string.Empty;
        }

        var safe = new StringBuilder();
        foreach (char c in path)
        {
            if (safe.Length >= 64)
            {
                break;
            }

            if (char.IsAsciiLetterOrDigit(c) || c is '$' or '.' or '[' or ']' or '_')
            {
                safe.Append(c);
            }
        }

        return safe.ToString();
    }
}

#pragma warning disable CA1812 // 由 System.Text.Json 以反射建立

/// <summary>沒有參數的工具：只接受空的物件。</summary>
internal sealed class NoArguments;

internal sealed class AccountArguments
{
    [JsonPropertyName("account")]
    public required string Account { get; init; }
}

internal sealed class SearchArguments
{
    [JsonPropertyName("query")]
    public required string Query { get; init; }

    [JsonPropertyName("account")]
    public string? Account { get; init; }

    [JsonPropertyName("limit")]
    public int? Limit { get; init; }

    [JsonPropertyName("cursor")]
    public string? Cursor { get; init; }
}

internal sealed class CountArguments
{
    [JsonPropertyName("query")]
    public required string Query { get; init; }

    [JsonPropertyName("account")]
    public string? Account { get; init; }
}

internal sealed class ThreadArguments
{
    [JsonPropertyName("thread")]
    public required string Thread { get; init; }

    [JsonPropertyName("start")]
    public int? Start { get; init; }

    [JsonPropertyName("limit")]
    public int? Limit { get; init; }
}

internal sealed class MessageArguments
{
    [JsonPropertyName("message")]
    public required string Message { get; init; }
}

internal sealed class AttachmentArguments
{
    [JsonPropertyName("attachment")]
    public required string Attachment { get; init; }
}

internal sealed class ContactArguments
{
    [JsonPropertyName("text")]
    public required string Text { get; init; }

    [JsonPropertyName("limit")]
    public int? Limit { get; init; }
}

internal sealed class ProposalStatusArguments
{
    [JsonPropertyName("proposal")]
    public required string Proposal { get; init; }
}

/// <summary>整理類工具共同的參數：作用的討論串與模型的說明。</summary>
internal class ThreadsArguments
{
    [JsonPropertyName("threads")]
    public required List<string?> Threads { get; init; }

    [JsonPropertyName("explanation")]
    public string? Explanation { get; init; }
}

internal sealed class MoveArguments : ThreadsArguments
{
    [JsonPropertyName("destination")]
    public required string Destination { get; init; }
}

internal sealed class LabelArguments : ThreadsArguments
{
    [JsonPropertyName("add")]
    public List<string?>? Add { get; init; }

    [JsonPropertyName("remove")]
    public List<string?>? Remove { get; init; }
}

internal sealed class MarkArguments : ThreadsArguments
{
    [JsonPropertyName("mark")]
    public required string Mark { get; init; }
}

internal sealed class SnoozeArguments : ThreadsArguments
{
    [JsonPropertyName("until")]
    public required string Until { get; init; }
}

internal sealed class DraftArguments
{
    [JsonPropertyName("account")]
    public required string Account { get; init; }

    [JsonPropertyName("to")]
    public required List<string?> To { get; init; }

    [JsonPropertyName("cc")]
    public List<string?>? Cc { get; init; }

    [JsonPropertyName("bcc")]
    public List<string?>? Bcc { get; init; }

    [JsonPropertyName("subject")]
    public required string Subject { get; init; }

    [JsonPropertyName("body")]
    public required string Body { get; init; }

    [JsonPropertyName("explanation")]
    public string? Explanation { get; init; }
}

internal sealed class ReplyArguments
{
    [JsonPropertyName("message")]
    public required string Message { get; init; }

    [JsonPropertyName("reply_all")]
    public bool? ReplyAll { get; init; }

    [JsonPropertyName("body")]
    public required string Body { get; init; }

    [JsonPropertyName("explanation")]
    public string? Explanation { get; init; }
}

#pragma warning restore CA1812
