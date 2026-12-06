using System.Buffers;
using System.Text.Encodings.Web;
using System.Text.Json;
using MailDesk.Core.Ai;

namespace MailDesk.Infrastructure.Ai.Providers.OpenAiCompatible;

/// <summary>
/// 組成 <c>chat/completions</c> 的請求本文。只寫出模型設定檔宣告可以送的欄位：
/// <c>model</c>、<c>messages</c>、<c>stream</c>、輸出上限（欄位名稱依設定檔，或不送）、
/// 宣告結構化輸出且要求 JSON 時的 <c>response_format</c>、宣告工具呼叫且有工具時的 <c>tools</c>、
/// 串流且宣告回報用量時的 <c>stream_options.include_usage</c>。取樣參數、<c>tool_choice</c> 與推理強度一律不送。
/// </summary>
internal static class ChatCompletionRequestWriter
{
    // 本文不會嵌入 HTML，不需要跳脫非 ASCII 字元；直接以 UTF-8 送出讓中日韓文字不膨脹成 \uXXXX
    private static readonly JsonWriterOptions WriterOptions = new() { Encoder = JavaScriptEncoder.UnsafeRelaxedJsonEscaping };

    /// <exception cref="ArgumentException">schema 不是合法的 JSON，或訊息中的內容放錯角色（工具呼叫只屬於助手、工具結果只屬於使用者）。</exception>
    public static byte[] Write(AiModelSettings model, AiModelRequest request, bool streaming)
    {
        var buffer = new ArrayBufferWriter<byte>(4096);
        using (var writer = new Utf8JsonWriter(buffer, WriterOptions))
        {
            writer.WriteStartObject();
            writer.WriteString("model", model.ModelId);
            writer.WritePropertyName("messages");
            WriteMessages(writer, request);
            writer.WriteBoolean("stream", streaming);
            switch (model.TokenLimitField)
            {
                case AiTokenLimitField.MaxTokens:
                    writer.WriteNumber("max_tokens", model.MaxOutputTokens);
                    break;
                case AiTokenLimitField.MaxCompletionTokens:
                    writer.WriteNumber("max_completion_tokens", model.MaxOutputTokens);
                    break;
            }

            if (model.Capabilities.HasFlag(AiModelCapabilities.StructuredOutput) && request.Output is AiOutputFormat.JsonSchemaFormat format)
            {
                writer.WriteStartObject("response_format");
                writer.WriteString("type", "json_schema");
                writer.WriteStartObject("json_schema");
                writer.WriteString("name", format.Name);
                writer.WritePropertyName("schema");
                WriteRawJson(writer, format.SchemaJson, nameof(request));
                writer.WriteBoolean("strict", true);
                writer.WriteEndObject();
                writer.WriteEndObject();
            }

            if (model.Capabilities.HasFlag(AiModelCapabilities.ToolUse) && request.Tools.Count > 0)
            {
                writer.WriteStartArray("tools");
                foreach (AiToolDefinition tool in request.Tools)
                {
                    writer.WriteStartObject();
                    writer.WriteString("type", "function");
                    writer.WriteStartObject("function");
                    writer.WriteString("name", tool.Name);
                    writer.WriteString("description", tool.Description);
                    writer.WritePropertyName("parameters");
                    WriteRawJson(writer, tool.InputSchemaJson, nameof(request));
                    writer.WriteEndObject();
                    writer.WriteEndObject();
                }

                writer.WriteEndArray();
            }

            if (streaming && model.Capabilities.HasFlag(AiModelCapabilities.UsageReporting))
            {
                writer.WriteStartObject("stream_options");
                writer.WriteBoolean("include_usage", true);
                writer.WriteEndObject();
            }

            writer.WriteEndObject();
        }

        return buffer.WrittenSpan.ToArray();
    }

    /// <summary>
    /// 固定指令是第一則 <c>system</c> 訊息。使用者訊息中的工具結果各自成為 <c>tool</c> 訊息（緊接在要求它們的助手訊息之後），
    /// 其餘文字成為一則 <c>user</c> 訊息；其他配接器的不透明內容不送出（這個配接器不產生不透明內容）。
    /// </summary>
    private static void WriteMessages(Utf8JsonWriter writer, AiModelRequest request)
    {
        writer.WriteStartArray();
        writer.WriteStartObject();
        writer.WriteString("role", "system");
        writer.WriteString("content", request.Instructions);
        writer.WriteEndObject();

        foreach (AiMessage message in request.Messages)
        {
            if (message.Role == AiRole.Assistant)
            {
                WriteAssistantMessage(writer, message);
            }
            else
            {
                WriteUserMessage(writer, message);
            }
        }

        writer.WriteEndArray();
    }

    private static void WriteUserMessage(Utf8JsonWriter writer, AiMessage message)
    {
        List<string> texts = [];
        foreach (AiContent content in message.Content)
        {
            switch (content)
            {
                case AiTextContent text:
                    texts.Add(text.Text);
                    break;
                case AiToolResultContent result:
                    // 相容端點沒有「錯誤」的旗標；工具的錯誤以結果的文字本身說明
                    writer.WriteStartObject();
                    writer.WriteString("role", "tool");
                    writer.WriteString("tool_call_id", result.CallId);
                    writer.WriteString("content", result.Text);
                    writer.WriteEndObject();
                    break;
                case AiOpaqueContent:
                    break;
                default:
                    throw new ArgumentException($"A user message cannot contain {content.GetType().Name}.", nameof(message));
            }
        }

        if (texts.Count > 0)
        {
            writer.WriteStartObject();
            writer.WriteString("role", "user");
            WriteContent(writer, texts);
            writer.WriteEndObject();
        }
    }

    private static void WriteAssistantMessage(Utf8JsonWriter writer, AiMessage message)
    {
        List<string> texts = [];
        List<AiToolCallContent> calls = [];
        foreach (AiContent content in message.Content)
        {
            switch (content)
            {
                case AiTextContent text:
                    texts.Add(text.Text);
                    break;
                case AiToolCallContent call:
                    calls.Add(call);
                    break;
                case AiOpaqueContent:
                    break;
                default:
                    throw new ArgumentException($"An assistant message cannot contain {content.GetType().Name}.", nameof(message));
            }
        }

        writer.WriteStartObject();
        writer.WriteString("role", "assistant");
        WriteContent(writer, texts);
        if (calls.Count > 0)
        {
            writer.WriteStartArray("tool_calls");
            foreach (AiToolCallContent call in calls)
            {
                writer.WriteStartObject();
                writer.WriteString("id", call.CallId);
                writer.WriteString("type", "function");
                writer.WriteStartObject("function");
                writer.WriteString("name", call.ToolName);
                writer.WriteString("arguments", call.ArgumentsJson);
                writer.WriteEndObject();
                writer.WriteEndObject();
            }

            writer.WriteEndArray();
        }

        writer.WriteEndObject();
    }

    /// <summary>
    /// 一段文字送字串（各家伺服器都接受）；多段文字送文字片段的陣列，不自行加入分隔而改變內容；
    /// 沒有文字（只有工具呼叫的助手訊息）送空字串，因為有些伺服器不接受 <c>null</c>。
    /// </summary>
    private static void WriteContent(Utf8JsonWriter writer, List<string> texts)
    {
        if (texts.Count == 1)
        {
            writer.WriteString("content", texts[0]);
            return;
        }

        if (texts.Count == 0)
        {
            writer.WriteString("content", string.Empty);
            return;
        }

        writer.WriteStartArray("content");
        foreach (string text in texts)
        {
            writer.WriteStartObject();
            writer.WriteString("type", "text");
            writer.WriteString("text", text);
            writer.WriteEndObject();
        }

        writer.WriteEndArray();
    }

    private static void WriteRawJson(Utf8JsonWriter writer, string json, string parameterName)
    {
        try
        {
            writer.WriteRawValue(json);
        }
        catch (JsonException exception)
        {
            throw new ArgumentException("A JSON schema in the request is not valid JSON.", parameterName, exception);
        }
    }
}
