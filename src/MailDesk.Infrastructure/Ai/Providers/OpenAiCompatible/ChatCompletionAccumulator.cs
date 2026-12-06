using System.Globalization;
using System.Text;
using System.Text.Json;
using MailDesk.Core.Ai;

namespace MailDesk.Infrastructure.Ai.Providers.OpenAiCompatible;

/// <summary>
/// 把一次 <c>chat/completions</c> 的回應（串流的每個區塊，或一般請求的完整本文）轉成 <see cref="AiStreamEvent"/>，
/// 並累積組成結束事件需要的文字、工具呼叫、結束原因與回答的模型。
/// </summary>
/// <remarks>
/// 只處理第一個選項（<c>index</c> 為 0 或沒有 <c>index</c>）：請求從不要求多個選項。
/// 工具呼叫的增量依 <c>index</c> 累積（沒有 <c>index</c> 的伺服器以 <c>id</c> 區分），遇到結束原因時才一次產生，
/// 所以呼叫端收到的每個 <see cref="AiToolCallRequested"/> 的參數都已收齊。一個實例只處理一次回應。
/// </remarks>
internal sealed class ChatCompletionAccumulator
{
    private readonly StringBuilder _text = new();
    private readonly SortedDictionary<int, ToolCallBuilder> _pendingCalls = [];
    private readonly List<AiToolCallContent> _calls = [];
    private bool _callsFlushed;
    private AiFinishReason? _finishReason;
    private string? _model;

    /// <summary>是否已經收到結束原因。</summary>
    public bool HasFinishReason => _finishReason is not null;

    /// <summary>串流的一個區塊。</summary>
    /// <exception cref="AiModelException">區塊是錯誤物件，或工具呼叫缺少名稱。</exception>
    public void AddChunk(JsonElement chunk, List<AiStreamEvent> events)
    {
        if (OpenAiErrors.IsErrorObject(chunk))
        {
            throw OpenAiErrors.FromErrorObject(chunk);
        }

        RememberModel(chunk);
        if (FirstChoice(chunk) is { } choice)
        {
            if (JsonFields.Object(choice, "delta") is { } delta)
            {
                AddText(JsonFields.String(delta, "content"), events);
                if (JsonFields.Array(delta, "tool_calls") is { } toolCalls && !_callsFlushed)
                {
                    foreach (JsonElement toolCall in toolCalls.EnumerateArray())
                    {
                        AddToolCallDelta(toolCall);
                    }
                }
            }

            AddFinishReason(JsonFields.String(choice, "finish_reason"), events);
        }

        AddUsage(chunk, events);
    }

    /// <summary>一般請求的完整本文；依序產生文字、工具呼叫與用量的事件。</summary>
    /// <exception cref="AiModelException">本文是錯誤物件、缺少選項或訊息，或工具呼叫缺少名稱。</exception>
    public void AddCompletion(JsonElement completion, List<AiStreamEvent> events)
    {
        if (OpenAiErrors.IsErrorObject(completion))
        {
            throw OpenAiErrors.FromErrorObject(completion);
        }

        RememberModel(completion);
        if (FirstChoice(completion) is not { } choice || JsonFields.Object(choice, "message") is not { } message)
        {
            throw OpenAiErrors.InvalidResponse("The response has no message.");
        }

        AddText(JsonFields.String(message, "content"), events);
        if (JsonFields.Array(message, "tool_calls") is { } toolCalls)
        {
            foreach (JsonElement toolCall in toolCalls.EnumerateArray())
            {
                AddToolCallDelta(toolCall);
            }
        }

        // 完整的回應沒有結束原因時一樣要產生工具呼叫，結束原因則是「其他」
        AddFinishReason(JsonFields.String(choice, "finish_reason"), events);
        FlushToolCalls(events);
        AddUsage(completion, events);
    }

    /// <summary>
    /// 回應正常結束時的結束事件。還沒有結束原因時（收到 <c>[DONE]</c> 卻沒有結束原因）原因是 <see cref="AiFinishReason.Other"/>，
    /// 收集到的工具呼叫在這時產生。呼叫端只在串流正常結束時呼叫。
    /// </summary>
    public AiResponseCompleted Complete(List<AiStreamEvent> events)
    {
        FlushToolCalls(events);
        List<AiContent> content = [];
        if (_text.Length > 0)
        {
            content.Add(new AiTextContent(_text.ToString()));
        }

        content.AddRange(_calls);
        return new AiResponseCompleted(_finishReason ?? AiFinishReason.Other, new AiMessage(AiRole.Assistant, content), _model);
    }

    private static JsonElement? FirstChoice(JsonElement response)
    {
        if (JsonFields.Array(response, "choices") is not { } choices)
        {
            return null;
        }

        foreach (JsonElement choice in choices.EnumerateArray())
        {
            if (choice.ValueKind == JsonValueKind.Object && (JsonFields.Int64(choice, "index") ?? 0) == 0)
            {
                return choice;
            }
        }

        return null;
    }

    private static AiFinishReason MapFinishReason(string reason) => reason switch
    {
        "stop" => AiFinishReason.EndTurn,
        "length" => AiFinishReason.MaxTokens,
        "tool_calls" or "function_call" => AiFinishReason.ToolUse,
        "content_filter" => AiFinishReason.ContentFilter,
        _ => AiFinishReason.Other,
    };

    private void RememberModel(JsonElement response)
    {
        if (JsonFields.String(response, "model") is { Length: > 0 } model)
        {
            _model = model;
        }
    }

    private void AddText(string? text, List<AiStreamEvent> events)
    {
        if (string.IsNullOrEmpty(text))
        {
            return;
        }

        _text.Append(text);
        events.Add(new AiTextDelta(text));
    }

    private void AddFinishReason(string? reason, List<AiStreamEvent> events)
    {
        if (reason is null || _finishReason is not null)
        {
            return;
        }

        _finishReason = MapFinishReason(reason);
        FlushToolCalls(events);
    }

    /// <summary>用量物件存在時產生事件；個別欄位不存在時是未知，不是零。</summary>
    private static void AddUsage(JsonElement response, List<AiStreamEvent> events)
    {
        if (JsonFields.Object(response, "usage") is { } usage)
        {
            events.Add(new AiUsageReported(new AiUsage(JsonFields.Int64(usage, "prompt_tokens"), JsonFields.Int64(usage, "completion_tokens"))));
        }
    }

    private void AddToolCallDelta(JsonElement toolCall)
    {
        if (toolCall.ValueKind != JsonValueKind.Object)
        {
            return;
        }

        string? id = JsonFields.String(toolCall, "id");
        ToolCallBuilder builder = BuilderFor(JsonFields.Int64(toolCall, "index"), id);
        if (string.IsNullOrEmpty(builder.Id) && !string.IsNullOrEmpty(id))
        {
            builder.Id = id;
        }

        if (JsonFields.Object(toolCall, "function") is not { } function)
        {
            return;
        }

        // 有些伺服器在每個增量都重送名稱，所以名稱只取第一次
        if (string.IsNullOrEmpty(builder.Name) && JsonFields.String(function, "name") is { Length: > 0 } name)
        {
            builder.Name = name;
        }

        if (function.TryGetProperty("arguments", out JsonElement arguments))
        {
            switch (arguments.ValueKind)
            {
                case JsonValueKind.String:
                    builder.Arguments.Append(arguments.GetString());
                    break;
                case JsonValueKind.Object:
                    // 有些伺服器直接送出參數物件而不是 JSON 文字
                    builder.Arguments.Append(arguments.GetRawText());
                    break;
            }
        }
    }

    private ToolCallBuilder BuilderFor(long? index, string? id)
    {
        int slot;
        if (index is { } given)
        {
            slot = (int)Math.Clamp(given, 0, int.MaxValue);
        }
        else if (!string.IsNullOrEmpty(id))
        {
            KeyValuePair<int, ToolCallBuilder> known = _pendingCalls.FirstOrDefault(pair => pair.Value.Id == id);
            slot = known.Value is not null ? known.Key : (_pendingCalls.Count == 0 ? 0 : _pendingCalls.Keys.Max() + 1);
        }
        else
        {
            slot = _pendingCalls.Count == 0 ? 0 : _pendingCalls.Keys.Max();
        }

        if (!_pendingCalls.TryGetValue(slot, out ToolCallBuilder? builder))
        {
            builder = new ToolCallBuilder();
            _pendingCalls.Add(slot, builder);
        }

        return builder;
    }

    private void FlushToolCalls(List<AiStreamEvent> events)
    {
        if (_callsFlushed)
        {
            return;
        }

        _callsFlushed = true;
        foreach (ToolCallBuilder builder in _pendingCalls.Values)
        {
            if (string.IsNullOrEmpty(builder.Name))
            {
                throw OpenAiErrors.InvalidResponse("A tool call in the response has no name.");
            }

            // 沒有給識別碼的伺服器：自行產生，工具結果以它對應
            string id = string.IsNullOrEmpty(builder.Id)
                ? "call_" + Guid.NewGuid().ToString("N", CultureInfo.InvariantCulture)
                : builder.Id;
            string arguments = builder.Arguments.ToString();
            var call = new AiToolCallContent(id, builder.Name, string.IsNullOrWhiteSpace(arguments) ? "{}" : arguments);
            _calls.Add(call);
            events.Add(new AiToolCallRequested(call.CallId, call.ToolName, call.ArgumentsJson));
        }
    }

    private sealed class ToolCallBuilder
    {
        public string? Id { get; set; }

        public string? Name { get; set; }

        public StringBuilder Arguments { get; } = new();
    }
}
