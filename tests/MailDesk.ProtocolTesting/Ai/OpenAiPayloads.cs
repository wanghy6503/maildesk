using System.Globalization;
using System.Text;

namespace MailDesk.ProtocolTesting.Ai;

/// <summary>
/// 產生 OpenAI <c>chat/completions</c> 形式的 JSON（串流的區塊、完整的回應、模型清單與錯誤），供假伺服器回傳。
/// </summary>
/// <remarks>
/// 字串中的非 ASCII 字元（含表情符號）以 UTF-8 原樣寫出，只跳脫引號、反斜線與控制字元，
/// 與多數伺服器相同；所以多位元組字元的位元組真的會出現在本文中，切割的測試才有意義。
/// </remarks>
public static class OpenAiPayloads
{
    /// <summary>串流的結束標記。</summary>
    public const string Done = "[DONE]";

    /// <summary>回應中預設的模型名稱。</summary>
    public const string DefaultModel = "fake-model";

    /// <summary>只有文字增量的區塊。</summary>
    public static string Text(string text, string model = DefaultModel) =>
        Chunk($$"""{"content":{{Quote(text)}}}""", finishReason: null, model);

    /// <summary>串流開頭常見的區塊：角色與空的內容。</summary>
    public static string Role(string model = DefaultModel) =>
        Chunk("""{"role":"assistant","content":""}""", finishReason: null, model);

    /// <summary>
    /// 工具呼叫的增量。<paramref name="index"/> 為 <see langword="null"/> 時不送 <c>index</c>；
    /// 其他參數為 <see langword="null"/> 時不送該欄位（第一個增量通常有識別碼與名稱，之後只有參數的片段）。
    /// </summary>
    public static string ToolCall(int? index, string? id, string? name, string? argumentsFragment, string model = DefaultModel)
    {
        List<string> function = [];
        if (name is not null)
        {
            function.Add($"\"name\":{Quote(name)}");
        }

        if (argumentsFragment is not null)
        {
            function.Add($"\"arguments\":{Quote(argumentsFragment)}");
        }

        List<string> call = [];
        if (index is not null)
        {
            call.Add($"\"index\":{index.Value.ToString(CultureInfo.InvariantCulture)}");
        }

        if (id is not null)
        {
            call.Add($"\"id\":{Quote(id)}");
            call.Add("\"type\":\"function\"");
        }

        call.Add($"\"function\":{{{string.Join(',', function)}}}");
        return Chunk($"{{\"tool_calls\":[{{{string.Join(',', call)}}}]}}", finishReason: null, model);
    }

    /// <summary>帶結束原因、增量是空物件的區塊。</summary>
    public static string Finish(string reason, string model = DefaultModel) => Chunk("{}", reason, model);

    /// <summary>
    /// 用量的區塊（<c>choices</c> 是空陣列，與要求 <c>include_usage</c> 時的最後一個區塊相同）。
    /// 參數為 <see langword="null"/> 時不送該欄位。
    /// </summary>
    public static string Usage(long? promptTokens, long? completionTokens, string model = DefaultModel) =>
        $$"""{"id":"chatcmpl-fake","object":"chat.completion.chunk","created":0,"model":{{Quote(model)}},"choices":[],"usage":{{UsageObject(promptTokens, completionTokens)}}}""";

    /// <summary>錯誤物件 <c>{"error": {"message", "type", "code"}}</c>；也用於串流中的錯誤。</summary>
    public static string Error(string? type, string? code, string message = "Rejected by the fake server.") =>
        $$$"""{"error":{"message":{{{Quote(message)}}},"type":{{{Quote(type)}}},"code":{{{Quote(code)}}}}}""";

    /// <summary>一般請求（非串流）的完整回應。</summary>
    /// <param name="content">助手的文字；<see langword="null"/> 時是 <c>null</c>。</param>
    /// <param name="finishReason">結束原因；<see langword="null"/> 時是 <c>null</c>。</param>
    /// <param name="toolCalls">工具呼叫（識別碼、名稱與參數的 JSON 文字）。</param>
    /// <param name="usage">用量；<see langword="null"/> 時不送 <c>usage</c>。</param>
    /// <param name="model">回答的模型。</param>
    public static string Completion(
        string? content,
        string? finishReason,
        IReadOnlyList<(string Id, string Name, string Arguments)>? toolCalls = null,
        (long Prompt, long Completion)? usage = null,
        string model = DefaultModel)
    {
        var message = new StringBuilder($$"""{"role":"assistant","content":{{Quote(content)}}""");
        if (toolCalls is { Count: > 0 })
        {
            IEnumerable<string> calls = toolCalls.Select(call =>
                $$$"""{"id":{{{Quote(call.Id)}}},"type":"function","function":{"name":{{{Quote(call.Name)}}},"arguments":{{{Quote(call.Arguments)}}}}}""");
            message.Append(",\"tool_calls\":[").AppendJoin(',', calls).Append(']');
        }

        message.Append('}');
        string usageField = usage is { } reported ? ",\"usage\":" + UsageObject(reported.Prompt, reported.Completion) : string.Empty;
        return $$"""{"id":"chatcmpl-fake","object":"chat.completion","created":0,"model":{{Quote(model)}},"choices":[{"index":0,"message":{{message}},"finish_reason":{{Quote(finishReason)}}}]{{usageField}}}""";
    }

    /// <summary>模型清單 <c>{"object": "list", "data": [{"id", "object": "model"}]}</c>。</summary>
    public static string Models(params string[] ids)
    {
        IEnumerable<string> entries = ids.Select(id => $$"""{"id":{{Quote(id)}},"object":"model","owned_by":"fake"}""");
        return $$"""{"object":"list","data":[{{string.Join(',', entries)}}]}""";
    }

    /// <summary>JSON 字串常值；<see langword="null"/> 時是 <c>null</c>。</summary>
    public static string Quote(string? value)
    {
        if (value is null)
        {
            return "null";
        }

        var quoted = new StringBuilder(value.Length + 2).Append('"');
        foreach (char character in value)
        {
            switch (character)
            {
                case '"':
                    quoted.Append("\\\"");
                    break;
                case '\\':
                    quoted.Append("\\\\");
                    break;
                case '\n':
                    quoted.Append("\\n");
                    break;
                case '\r':
                    quoted.Append("\\r");
                    break;
                case '\t':
                    quoted.Append("\\t");
                    break;
                case < ' ':
                    quoted.Append(CultureInfo.InvariantCulture, $"\\u{(int)character:x4}");
                    break;
                default:
                    quoted.Append(character);
                    break;
            }
        }

        return quoted.Append('"').ToString();
    }

    private static string Chunk(string delta, string? finishReason, string model) =>
        $$"""{"id":"chatcmpl-fake","object":"chat.completion.chunk","created":0,"model":{{Quote(model)}},"choices":[{"index":0,"delta":{{delta}},"finish_reason":{{Quote(finishReason)}}}]}""";

    private static string UsageObject(long? promptTokens, long? completionTokens)
    {
        List<string> fields = [];
        if (promptTokens is not null)
        {
            fields.Add($"\"prompt_tokens\":{promptTokens.Value.ToString(CultureInfo.InvariantCulture)}");
        }

        if (completionTokens is not null)
        {
            fields.Add($"\"completion_tokens\":{completionTokens.Value.ToString(CultureInfo.InvariantCulture)}");
        }

        if (promptTokens is not null && completionTokens is not null)
        {
            fields.Add($"\"total_tokens\":{(promptTokens.Value + completionTokens.Value).ToString(CultureInfo.InvariantCulture)}");
        }

        return "{" + string.Join(',', fields) + "}";
    }
}
