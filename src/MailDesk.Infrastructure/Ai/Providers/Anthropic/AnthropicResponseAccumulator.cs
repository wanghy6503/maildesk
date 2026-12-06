using System.Text;
using System.Text.Encodings.Web;
using System.Text.Json;
using System.Text.Json.Nodes;
using MailDesk.Core.Ai;
using MailDesk.Infrastructure.Ai.Providers.OpenAiCompatible;

namespace MailDesk.Infrastructure.Ai.Providers.Anthropic;

/// <summary>
/// 把一次 Messages API 的回應（串流的每個事件，或一般請求的完整訊息）轉成 <see cref="AiStreamEvent"/>，
/// 並累積組成結束事件需要的內容區塊、結束原因、拒絕的類別、回答的模型與用量。
/// </summary>
/// <remarks>
/// <list type="bullet">
/// <item><description>以 SDK 交付的原始 JSON 解讀：缺少的欄位（例如用量）是未知而不是格式錯誤，
/// 內容區塊也要連同 SDK 沒有對應屬性的欄位原樣保存。</description></item>
/// <item><description>工具呼叫的參數增量累積到該內容區塊結束時才產生 <see cref="AiToolCallRequested"/>；參數原樣交出，由呼叫端驗證。</description></item>
/// <item><description>收到訊息結束事件才產生 <see cref="AiResponseCompleted"/>；結束事件帶完整的內容區塊（不透明內容），供下一輪原樣送回。</description></item>
/// <item><description>拒絕時伺服器改用其他模型時，回應中有 <c>fallback</c> 區塊標示切換點：回答的模型取最後一個切換點的目標；
/// 送回時切換點之前只保留文字與切換點本身（之前的思考與工具呼叫屬於拒絕的模型，API 要求省略）。</description></item>
/// </list>
/// 一個實例只處理一次回應。
/// </remarks>
internal sealed class AnthropicResponseAccumulator
{
    private const string TextType = "text";
    private const string ThinkingType = "thinking";
    private const string ToolUseType = "tool_use";
    private const string FallbackType = "fallback";

    // 不透明內容不會嵌入 HTML；非 ASCII 字元直接以 UTF-8 保存
    private static readonly JsonSerializerOptions OpaqueOptions = new() { Encoder = JavaScriptEncoder.UnsafeRelaxedJsonEscaping };

    private readonly SortedDictionary<long, ContentBlock> _blocks = [];
    private string? _model;
    private string? _stopReason;
    private string? _refusalCategory;
    private long? _inputTokens;
    private long? _outputTokens;
    private long? _cacheReadTokens;
    private long? _cacheWriteTokens;

    /// <summary>是否已經產生結束事件（收到訊息結束事件，或一般請求的訊息已處理）。</summary>
    public bool IsCompleted { get; private set; }

    /// <summary>串流的一個事件（SSE 的 <c>data</c>）。<c>ping</c> 與不認得的事件被忽略。</summary>
    /// <exception cref="AiModelException">事件是錯誤物件，或內容區塊的事件不完整、不一致。</exception>
    public void AddEvent(JsonElement data, List<AiStreamEvent> events)
    {
        switch (JsonFields.String(data, "type"))
        {
            case "message_start":
                if (JsonFields.Object(data, "message") is { } message)
                {
                    RememberModel(JsonFields.String(message, "model"));
                    AddUsage(JsonFields.Object(message, "usage"), events);
                }

                break;
            case "content_block_start":
                StartBlock(Index(data), JsonFields.Object(data, "content_block") ?? throw Invalid("A content block event has no block."), events);
                break;
            case "content_block_delta":
                Block(Index(data)).AddDelta(JsonFields.Object(data, "delta"), events);
                break;
            case "content_block_stop":
                Block(Index(data)).Stop(events);
                break;
            case "message_delta":
                if (JsonFields.Object(data, "delta") is { } delta)
                {
                    RememberStop(JsonFields.String(delta, "stop_reason"), JsonFields.Object(delta, "stop_details"));
                }

                AddUsage(JsonFields.Object(data, "usage"), events);
                break;
            case "message_stop":
                Complete(events);
                break;
            case "error":
                throw AnthropicErrors.FromErrorObject(JsonFields.Object(data, "error"));
        }
    }

    /// <summary>
    /// 一般請求的完整訊息（SDK 解析出的最外層欄位；欄位的值是回應中原本的 JSON，工具呼叫的參數因此與伺服器送出的位元組相同）：
    /// 依內容區塊的順序產生文字與工具呼叫，再產生用量與結束事件。
    /// </summary>
    /// <exception cref="AiModelException">本文是錯誤物件、沒有內容陣列，或內容區塊不完整。</exception>
    public void AddMessage(IReadOnlyDictionary<string, JsonElement> message, List<AiStreamEvent> events)
    {
        if (Field(message, "type") is { ValueKind: JsonValueKind.String } type && type.ValueEquals("error"))
        {
            throw AnthropicErrors.FromErrorObject(Field(message, "error"));
        }

        if (Field(message, "content") is not { ValueKind: JsonValueKind.Array } content)
        {
            throw Invalid("The response has no content.");
        }

        RememberModel(Field(message, "model") is { ValueKind: JsonValueKind.String } model ? model.GetString() : null);
        long index = 0;
        foreach (JsonElement block in content.EnumerateArray())
        {
            StartBlock(index++, block, events).Stop(events);
        }

        RememberStop(
            Field(message, "stop_reason") is { ValueKind: JsonValueKind.String } reason ? reason.GetString() : null,
            Field(message, "stop_details"));
        AddUsage(Field(message, "usage"), events);
        Complete(events);
    }

    private static long Index(JsonElement data) => JsonFields.Int64(data, "index") ?? throw Invalid("A content block event has no index.");

    private static JsonElement? Field(IReadOnlyDictionary<string, JsonElement> fields, string name) =>
        fields.TryGetValue(name, out JsonElement value) ? value : null;

    private static AiModelException Invalid(string message) => AnthropicErrors.InvalidResponse(message);

    private static AiFinishReason MapStopReason(string? reason) => reason switch
    {
        "end_turn" or "stop_sequence" => AiFinishReason.EndTurn,
        "tool_use" => AiFinishReason.ToolUse,
        "max_tokens" or "model_context_window_exceeded" => AiFinishReason.MaxTokens,
        "refusal" => AiFinishReason.Refusal,

        // pause_turn、compaction、沒有結束原因與之後新增的原因：呼叫端視為未完整
        _ => AiFinishReason.Other,
    };

    private ContentBlock StartBlock(long index, JsonElement block, List<AiStreamEvent> events)
    {
        if (block.ValueKind != JsonValueKind.Object)
        {
            throw Invalid("A content block in the response is not an object.");
        }

        if (_blocks.ContainsKey(index))
        {
            throw Invalid("A content block in the response started twice.");
        }

        var builder = new ContentBlock(block);
        _blocks.Add(index, builder);
        builder.Start(events);
        return builder;
    }

    private ContentBlock Block(long index) =>
        _blocks.TryGetValue(index, out ContentBlock? block) ? block : throw Invalid("A content block event refers to a block that never started.");

    private void RememberModel(string? model)
    {
        if (!string.IsNullOrEmpty(model))
        {
            _model = model;
        }
    }

    /// <summary>結束原因與拒絕的類別；串流在 <c>message_delta</c> 的 <c>delta</c>，一般請求在訊息本身。</summary>
    private void RememberStop(string? reason, JsonElement? details)
    {
        if (reason is not null)
        {
            _stopReason = reason;
        }

        if (details is { ValueKind: JsonValueKind.Object } value)
        {
            _refusalCategory = JsonFields.String(value, "category");
        }
    }

    /// <summary>
    /// 有 <c>usage</c> 物件時產生用量事件。後來的值取代先前的值，沒有出現的欄位保留先前的值；從未出現的欄位是未知。
    /// 輸入 token 是未快取、快取讀取與快取寫入三者的和（快取的欄位沒有回報時以零計）。
    /// </summary>
    private void AddUsage(JsonElement? value, List<AiStreamEvent> events)
    {
        if (value is not { ValueKind: JsonValueKind.Object } usage)
        {
            return;
        }

        _inputTokens = JsonFields.Int64(usage, "input_tokens") ?? _inputTokens;
        _outputTokens = JsonFields.Int64(usage, "output_tokens") ?? _outputTokens;
        _cacheReadTokens = JsonFields.Int64(usage, "cache_read_input_tokens") ?? _cacheReadTokens;
        _cacheWriteTokens = JsonFields.Int64(usage, "cache_creation_input_tokens") ?? _cacheWriteTokens;
        long? input = _inputTokens is { } uncached ? uncached + (_cacheReadTokens ?? 0) + (_cacheWriteTokens ?? 0) : null;
        events.Add(new AiUsageReported(new AiUsage(input, _outputTokens, _cacheReadTokens, _cacheWriteTokens)));
    }

    private void Complete(List<AiStreamEvent> events)
    {
        if (IsCompleted)
        {
            return;
        }

        // 沒有收到區塊結束事件的區塊在訊息結束時一併結束
        foreach (ContentBlock block in _blocks.Values)
        {
            block.Stop(events);
        }

        List<ContentBlock> ordered = [.. _blocks.Values];
        int boundary = ordered.FindLastIndex(block => block.Type == FallbackType);
        List<ContentBlock> kept = [.. ordered.Where((block, position) => position >= boundary || block.Type is TextType or FallbackType)];

        List<AiContent> content = [];
        string text = string.Concat(ordered.Where(block => block.Type == TextType).Select(block => block.Content));
        if (text.Length > 0)
        {
            content.Add(new AiTextContent(text));
        }

        content.AddRange(kept.Select(block => block.ToolCall).OfType<AiToolCallContent>());
        if (kept.Count > 0)
        {
            var blocks = new JsonArray([.. kept.Select(block => block.Json.DeepClone())]);
            content.Add(new AiOpaqueContent(AiProviderKind.Anthropic, blocks.ToJsonString(OpaqueOptions)));
        }

        string? model = boundary >= 0 ? ordered[boundary].FallbackModel ?? _model : _model;
        AiFinishReason reason = MapStopReason(_stopReason);
        events.Add(new AiResponseCompleted(
            reason,
            new AiMessage(AiRole.Assistant, content),
            model,
            reason == AiFinishReason.Refusal ? _refusalCategory : null));
        IsCompleted = true;
    }

    /// <summary>一個內容區塊：開始時的 JSON 加上之後的增量。</summary>
    private sealed class ContentBlock
    {
        private readonly StringBuilder _content = new();
        private readonly string? _initialInput;
        private StringBuilder? _partialInput;
        private string? _signature;
        private JsonArray? _citations;

        public ContentBlock(JsonElement block)
        {
            Json = JsonNode.Parse(block.GetRawText())!.AsObject();
            Type = JsonFields.String(block, "type");
            switch (Type)
            {
                case TextType:
                    _content.Append(JsonFields.String(block, "text"));
                    break;
                case ThinkingType:
                    _content.Append(JsonFields.String(block, "thinking"));
                    break;
                case ToolUseType:
                    Id = JsonFields.String(block, "id");
                    Name = JsonFields.String(block, "name");
                    _initialInput = block.TryGetProperty("input", out JsonElement input) ? input.GetRawText() : null;
                    break;
                case FallbackType:
                    FallbackModel = JsonFields.Object(block, "to") is { } target ? JsonFields.String(target, "model") : null;
                    break;
            }
        }

        public string? Type { get; }

        /// <summary>區塊的 JSON；結束之後含全部的增量。</summary>
        public JsonObject Json { get; }

        /// <summary>文字或思考的內容。</summary>
        public string Content => _content.ToString();

        /// <summary>工具呼叫；區塊結束之後才有值。</summary>
        public AiToolCallContent? ToolCall { get; private set; }

        /// <summary><c>fallback</c> 區塊的目標模型。</summary>
        public string? FallbackModel { get; }

        private string? Id { get; }

        private string? Name { get; }

        private bool IsStopped { get; set; }

        /// <summary>開始時已經帶有的文字（一般請求的完整文字，或串流中開頭不是空字串的文字區塊）產生為一個增量。</summary>
        public void Start(List<AiStreamEvent> events)
        {
            if (Type == TextType && _content.Length > 0)
            {
                events.Add(new AiTextDelta(_content.ToString()));
            }
        }

        /// <summary>套用一個增量；與區塊種類不符或不認得的增量被忽略。</summary>
        public void AddDelta(JsonElement? delta, List<AiStreamEvent> events)
        {
            if (delta is not { } value || IsStopped)
            {
                return;
            }

            switch (JsonFields.String(value, "type"))
            {
                case "text_delta" when Type == TextType:
                    if (JsonFields.String(value, "text") is { Length: > 0 } text)
                    {
                        _content.Append(text);
                        events.Add(new AiTextDelta(text));
                    }

                    break;
                case "citations_delta" when Type == TextType:
                    if (JsonFields.Object(value, "citation") is { } citation)
                    {
                        _citations ??= Json["citations"] is JsonArray existing ? [.. existing.Select(node => node?.DeepClone())] : [];
                        _citations.Add(JsonNode.Parse(citation.GetRawText()));
                    }

                    break;
                case "thinking_delta" when Type == ThinkingType:
                    _content.Append(JsonFields.String(value, "thinking"));
                    break;
                case "signature_delta" when Type == ThinkingType:
                    _signature = JsonFields.String(value, "signature") ?? _signature;
                    break;
                case "input_json_delta" when Type == ToolUseType:
                    (_partialInput ??= new StringBuilder()).Append(JsonFields.String(value, "partial_json"));
                    break;
            }
        }

        /// <summary>結束區塊：把增量寫回區塊的 JSON；工具呼叫在這時產生（重複的結束被忽略）。</summary>
        public void Stop(List<AiStreamEvent> events)
        {
            if (IsStopped)
            {
                return;
            }

            IsStopped = true;
            switch (Type)
            {
                case TextType:
                    Json["text"] = _content.ToString();
                    if (_citations is not null)
                    {
                        Json["citations"] = _citations;
                    }

                    break;
                case ThinkingType:
                    Json["thinking"] = _content.ToString();
                    if (_signature is not null)
                    {
                        Json["signature"] = _signature;
                    }

                    break;
                case ToolUseType:
                    StopToolCall(events);
                    break;
            }
        }

        private void StopToolCall(List<AiStreamEvent> events)
        {
            if (string.IsNullOrEmpty(Id) || string.IsNullOrEmpty(Name))
            {
                throw Invalid("A tool call in the response has no id or name.");
            }

            string arguments = _partialInput?.ToString() ?? _initialInput ?? string.Empty;
            if (string.IsNullOrWhiteSpace(arguments))
            {
                arguments = "{}";
            }

            if (_partialInput is not null)
            {
                // 參數不是 JSON 物件時（例如輸出上限截斷了參數），送回的區塊以空物件代替；呼叫端會拒絕這個呼叫
                Json["input"] = ParseObjectOrEmpty(arguments);
            }

            ToolCall = new AiToolCallContent(Id, Name, arguments);
            events.Add(new AiToolCallRequested(Id, Name, arguments));
        }

        private static JsonObject ParseObjectOrEmpty(string json)
        {
            try
            {
                return JsonNode.Parse(json) as JsonObject ?? [];
            }
            catch (JsonException)
            {
                return [];
            }
        }
    }
}
