using System.Globalization;

namespace MailDesk.ProtocolTesting.Ai;

/// <summary>
/// 產生 Anthropic Messages API 形式的回應：串流的 SSE 事件（<c>event:</c> 與 <c>data:</c> 兩行）、一般請求的完整訊息、
/// 模型清單與錯誤本文，供 <see cref="FakeAnthropicServer"/> 回傳。
/// </summary>
/// <remarks>
/// 字串以 <see cref="OpenAiPayloads.Quote"/> 寫出：非 ASCII 字元以 UTF-8 原樣出現在本文中，切割的測試才有意義。
/// 以 <see cref="Stream"/> 把事件串成一個 <c>text/event-stream</c> 的回應，再以 <see cref="FakeAiResponse"/> 的方法切割或切斷。
/// </remarks>
public static class AnthropicPayloads
{
    /// <summary>回應中預設的模型名稱。</summary>
    public const string DefaultModel = "claude-fake-model";

    /// <summary>一個 SSE 事件：<c>event: {name}</c>、<c>data: {json}</c> 與結尾的空行。</summary>
    public static string Event(string name, string json) => $"event: {name}\ndata: {json}\n\n";

    /// <summary>把事件依序串成一個 <c>text/event-stream</c> 回應（全部內容是一個片段）。</summary>
    public static FakeAiResponse Stream(params string[] events) => FakeAiResponse.RawEventStream(string.Concat(events));

    /// <summary><c>message_start</c>；<paramref name="usage"/> 為 <see langword="null"/> 時訊息中沒有 <c>usage</c>。</summary>
    public static string MessageStart(string model = DefaultModel, string? usage = null) =>
        Event("message_start", $$"""{"type":"message_start","message":{"id":"msg_fake","type":"message","role":"assistant","model":{{OpenAiPayloads.Quote(model)}},"content":[],"stop_reason":null,"stop_sequence":null""" + UsageField(usage) + "}}");

    /// <summary>以任意區塊 JSON 開始的 <c>content_block_start</c>。</summary>
    public static string BlockStart(int index, string blockJson) =>
        Event("content_block_start", $$"""{"type":"content_block_start","index":{{Number(index)}},"content_block":{{blockJson}}}""");

    /// <summary>文字區塊的開始（文字是空字串，與 API 相同）。</summary>
    public static string TextStart(int index) => BlockStart(index, """{"type":"text","text":""}""");

    /// <summary>思考區塊的開始（思考與簽章都是空字串，與 API 相同）。</summary>
    public static string ThinkingStart(int index) => BlockStart(index, """{"type":"thinking","thinking":"","signature":""}""");

    /// <summary>工具呼叫區塊的開始（參數是空物件，之後以參數的增量送出）。</summary>
    public static string ToolUseStart(int index, string id, string name) =>
        BlockStart(index, $$"""{"type":"tool_use","id":{{OpenAiPayloads.Quote(id)}},"name":{{OpenAiPayloads.Quote(name)}},"input":""" + "{}}");

    /// <summary>拒絕時伺服器改用其他模型的切換點。</summary>
    public static string FallbackStart(int index, string fromModel, string toModel) =>
        BlockStart(index, $$"""{"type":"fallback","from":{"model":{{OpenAiPayloads.Quote(fromModel)}}""" + $$"""},"to":{"model":{{OpenAiPayloads.Quote(toModel)}}""" + "}}");

    /// <summary>以任意增量 JSON 的 <c>content_block_delta</c>。</summary>
    public static string Delta(int index, string deltaJson) =>
        Event("content_block_delta", $$"""{"type":"content_block_delta","index":{{Number(index)}},"delta":{{deltaJson}}}""");

    public static string TextDelta(int index, string text) => Delta(index, $$"""{"type":"text_delta","text":{{OpenAiPayloads.Quote(text)}}}""");

    public static string ThinkingDelta(int index, string thinking) => Delta(index, $$"""{"type":"thinking_delta","thinking":{{OpenAiPayloads.Quote(thinking)}}}""");

    public static string SignatureDelta(int index, string signature) => Delta(index, $$"""{"type":"signature_delta","signature":{{OpenAiPayloads.Quote(signature)}}}""");

    public static string InputJsonDelta(int index, string partialJson) => Delta(index, $$"""{"type":"input_json_delta","partial_json":{{OpenAiPayloads.Quote(partialJson)}}}""");

    public static string BlockStop(int index) => Event("content_block_stop", $$"""{"type":"content_block_stop","index":{{Number(index)}}}""");

    /// <summary>
    /// <c>message_delta</c>：結束原因、拒絕的詳細（<paramref name="refusalCategory"/> 不是 <see langword="null"/> 時送出 <c>stop_details</c>，
    /// <paramref name="withStopDetails"/> 強制送出類別為 <c>null</c> 的詳細）與用量（<see langword="null"/> 時不送 <c>usage</c>）。
    /// </summary>
    public static string MessageDelta(string? stopReason, string? usage = null, string? refusalCategory = null, bool withStopDetails = false)
    {
        string details = refusalCategory is not null || withStopDetails
            ? $$""","stop_details":{"type":"refusal","category":{{OpenAiPayloads.Quote(refusalCategory)}},"explanation":"Declined by the fake server."}"""
            : string.Empty;
        return Event("message_delta", $$"""{"type":"message_delta","delta":{"stop_reason":{{OpenAiPayloads.Quote(stopReason)}},"stop_sequence":null{{details}}}{{UsageField(usage)}}}""");
    }

    public static string MessageStop() => Event("message_stop", """{"type":"message_stop"}""");

    public static string Ping() => Event("ping", """{"type":"ping"}""");

    /// <summary>串流中的錯誤事件（例如過載）。</summary>
    public static string ErrorEvent(string type, string message = "Rejected by the fake server.") => Event("error", Error(type, message));

    /// <summary>
    /// 用量物件；參數為 <see langword="null"/> 時不送該欄位。
    /// </summary>
    public static string Usage(long? input, long? output, long? cacheRead = null, long? cacheWrite = null)
    {
        List<string> fields = [];
        AddNumber(fields, "input_tokens", input);
        AddNumber(fields, "cache_creation_input_tokens", cacheWrite);
        AddNumber(fields, "cache_read_input_tokens", cacheRead);
        AddNumber(fields, "output_tokens", output);
        return "{" + string.Join(',', fields) + "}";
    }

    /// <summary>
    /// 一般請求（非串流）的完整訊息。<paramref name="content"/> 是內容區塊的 JSON；
    /// <paramref name="usage"/> 為 <see langword="null"/> 時不送 <c>usage</c>。
    /// </summary>
    public static string Message(string? stopReason, string[] content, string? usage = null, string model = DefaultModel, string? refusalCategory = null)
    {
        string details = refusalCategory is not null
            ? $$""","stop_details":{"type":"refusal","category":{{OpenAiPayloads.Quote(refusalCategory)}}}"""
            : ",\"stop_details\":null";
        return $$"""{"id":"msg_fake","type":"message","role":"assistant","model":{{OpenAiPayloads.Quote(model)}},"content":[{{string.Join(',', content)}}],"stop_reason":{{OpenAiPayloads.Quote(stopReason)}},"stop_sequence":null{{details}}{{UsageField(usage)}}}""";
    }

    /// <summary>文字區塊的 JSON。</summary>
    public static string TextBlock(string text) => $$"""{"type":"text","text":{{OpenAiPayloads.Quote(text)}}}""";

    /// <summary>工具呼叫區塊的 JSON（<paramref name="inputJson"/> 是參數物件）。</summary>
    public static string ToolUseBlock(string id, string name, string inputJson) =>
        $$"""{"type":"tool_use","id":{{OpenAiPayloads.Quote(id)}},"name":{{OpenAiPayloads.Quote(name)}},"input":{{inputJson}}}""";

    /// <summary>
    /// 模型清單 <c>{"data": [{"type": "model", "id", "display_name", "created_at"}], "has_more", "first_id", "last_id"}</c>。
    /// </summary>
    public static string Models(bool hasMore, params (string Id, string DisplayName)[] models)
    {
        IEnumerable<string> entries = models.Select(model =>
            $$"""{"type":"model","id":{{OpenAiPayloads.Quote(model.Id)}},"display_name":{{OpenAiPayloads.Quote(model.DisplayName)}},"created_at":"2026-01-01T00:00:00Z"}""");
        string? first = models.Length > 0 ? models[0].Id : null;
        string? last = models.Length > 0 ? models[^1].Id : null;
        return $$"""{"data":[{{string.Join(',', entries)}}],"has_more":{{(hasMore ? "true" : "false")}},"first_id":{{OpenAiPayloads.Quote(first)}},"last_id":{{OpenAiPayloads.Quote(last)}}}""";
    }

    /// <summary>錯誤本文 <c>{"type": "error", "error": {"type", "message"}}</c>；也是串流中錯誤事件的資料。</summary>
    public static string Error(string? type, string message = "Rejected by the fake server.") =>
        $$"""{"type":"error","error":{"type":{{OpenAiPayloads.Quote(type)}},"message":{{OpenAiPayloads.Quote(message)}}},"request_id":"req_fake"}""";

    /// <summary>以 <c>Content-Length</c> 送出的錯誤回應。</summary>
    public static FakeAiResponse ErrorResponse(int status, string? type, string message = "Rejected by the fake server.") =>
        FakeAiResponse.Json(Error(type, message), status);

    private static string UsageField(string? usage) => usage is null ? string.Empty : ",\"usage\":" + usage;

    private static string Number(long value) => value.ToString(CultureInfo.InvariantCulture);

    private static void AddNumber(List<string> fields, string name, long? value)
    {
        if (value is not null)
        {
            fields.Add($"\"{name}\":{Number(value.Value)}");
        }
    }
}
