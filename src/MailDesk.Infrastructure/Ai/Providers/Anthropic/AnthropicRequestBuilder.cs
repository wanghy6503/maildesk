using System.Text.Json;
using Anthropic.Models.Beta.Messages;
using MailDesk.Core.Ai;

namespace MailDesk.Infrastructure.Ai.Providers.Anthropic;

/// <summary>
/// 把 <see cref="AiModelRequest"/> 對應成 Messages API 的請求參數（beta 端點的型別；拒絕時的伺服器改用需要它，
/// 所以全部呼叫都走同一套對應）。只送出模型設定檔宣告可以送的參數：
/// <c>model</c>、<c>max_tokens</c>、<c>system</c>、<c>messages</c>；宣告工具呼叫且有工具時的 <c>tools</c>；
/// 推理強度有值時的 <c>output_config.effort</c>；宣告結構化輸出且要求 JSON 時的 <c>output_config.format</c>；
/// 開啟拒絕時改用時的 <c>fallbacks: "default"</c> 與它的 beta 標頭。
/// 取樣參數、<c>thinking</c>（停用或預算）與 <c>tool_choice</c> 一律不送：目前的模型拒絕前兩者，強制的工具選擇也不被接受。
/// </summary>
internal static class AnthropicRequestBuilder
{
    /// <summary>拒絕時由伺服器改用建議模型（<c>fallbacks</c>）需要的 beta 標頭值。</summary>
    public const string RefusalFallbackBeta = "server-side-fallback-2026-07-01";

    /// <exception cref="ArgumentException">
    /// schema 或工具呼叫的參數不是 JSON 物件、不透明內容不是內容區塊的陣列，或訊息中的內容放錯角色
    /// （工具呼叫只屬於助手、工具結果只屬於使用者）。
    /// </exception>
    public static MessageCreateParams Build(AiModelSettings model, AiModelRequest request)
    {
        var parameters = new MessageCreateParams
        {
            Model = model.ModelId,
            MaxTokens = model.MaxOutputTokens,
            Messages = request.Messages.Select(Message).ToList(),
        };

        if (!string.IsNullOrEmpty(request.Instructions))
        {
            parameters = parameters with { System = request.Instructions };
        }

        if (model.Capabilities.HasFlag(AiModelCapabilities.ToolUse) && request.Tools.Count > 0)
        {
            parameters = parameters with { Tools = request.Tools.Select(Tool).ToList() };
        }

        if (OutputConfig(model, request) is { } output)
        {
            parameters = parameters with { OutputConfig = output };
        }

        if (model.RefusalFallback)
        {
            parameters = parameters with
            {
                Fallbacks = new Default(),
                Betas = [RefusalFallbackBeta],
            };
        }

        return parameters;
    }

    private static BetaOutputConfig? OutputConfig(AiModelSettings model, AiModelRequest request)
    {
        BetaOutputConfig? config = null;
        if (model.Effort is { } effort)
        {
            config = new BetaOutputConfig { Effort = MapEffort(effort) };
        }

        if (model.Capabilities.HasFlag(AiModelCapabilities.StructuredOutput) && request.Output is AiOutputFormat.JsonSchemaFormat format)
        {
            var json = new BetaJsonOutputFormat { Schema = ParseObject(format.SchemaJson, "A JSON schema in the request is not a JSON object.") };
            config = config is null ? new BetaOutputConfig { Format = json } : config with { Format = json };
        }

        return config;
    }

    private static Effort MapEffort(AiEffort effort) => effort switch
    {
        AiEffort.Low => Effort.Low,
        AiEffort.Medium => Effort.Medium,
        AiEffort.High => Effort.High,
        AiEffort.ExtraHigh => Effort.Xhigh,
        AiEffort.Max => Effort.Max,
        _ => throw new ArgumentOutOfRangeException(nameof(effort), effort, "The effort level is not supported."),
    };

    /// <summary>自訂工具；schema 原樣送出（含 <c>additionalProperties</c> 等 SDK 沒有對應屬性的關鍵字）。</summary>
    private static BetaToolUnion Tool(AiToolDefinition tool)
    {
        var definition = new BetaTool
        {
            Name = tool.Name,
            InputSchema = InputSchema.FromRawUnchecked(ParseObject(tool.InputSchemaJson, "A JSON schema in the request is not a JSON object.")),
        };

        return string.IsNullOrEmpty(tool.Description) ? definition : definition with { Description = tool.Description };
    }

    private static BetaMessageParam Message(AiMessage message) => message.Role == AiRole.Assistant
        ? new BetaAssistantMessageParam { Content = AssistantContent(message) }
        : new BetaUserMessageParam { Content = UserContent(message) };

    /// <summary>
    /// 工具結果在前、文字在後（API 要求回應工具呼叫的使用者訊息以工具結果開頭），各自保持原本的順序；
    /// 空的文字不送（API 不接受空的文字區塊），不透明內容只屬於助手訊息而不送出。
    /// </summary>
    private static List<BetaContentBlockParam> UserContent(AiMessage message)
    {
        List<BetaContentBlockParam> results = [];
        List<BetaContentBlockParam> texts = [];
        foreach (AiContent content in message.Content)
        {
            switch (content)
            {
                case AiTextContent text when text.Text.Length > 0:
                    texts.Add(new BetaTextBlockParam { Text = text.Text });
                    break;
                case AiTextContent:
                case AiOpaqueContent:
                    break;
                case AiToolResultContent result:
                    var block = new BetaToolResultBlockParam { ToolUseID = result.CallId, Content = result.Text };
                    results.Add(result.IsError ? block with { IsError = true } : block);
                    break;
                default:
                    throw new ArgumentException($"A user message cannot contain {content.GetType().Name}.", nameof(message));
            }
        }

        return [.. results, .. texts];
    }

    /// <summary>
    /// 帶有這個配接器的不透明內容時，原樣送回其中的內容區塊（思考區塊與它的簽章必須不變），忽略同一則訊息中的文字與工具呼叫；
    /// 否則由文字與工具呼叫建立。其他配接器的不透明內容不送出。
    /// </summary>
    private static List<BetaContentBlockParam> AssistantContent(AiMessage message)
    {
        List<AiOpaqueContent> opaque = [.. message.Content.OfType<AiOpaqueContent>().Where(content => content.Provider == AiProviderKind.Anthropic)];
        if (opaque.Count > 0)
        {
            return [.. opaque.SelectMany(OpaqueBlocks)];
        }

        List<BetaContentBlockParam> blocks = [];
        foreach (AiContent content in message.Content)
        {
            switch (content)
            {
                case AiTextContent text when text.Text.Length > 0:
                    blocks.Add(new BetaTextBlockParam { Text = text.Text });
                    break;
                case AiTextContent:
                case AiOpaqueContent:
                    break;
                case AiToolCallContent call:
                    blocks.Add(new BetaToolUseBlockParam
                    {
                        ID = call.CallId,
                        Name = call.ToolName,
                        Input = ParseObject(call.ArgumentsJson, "A tool call's arguments are not a JSON object."),
                    });
                    break;
                default:
                    throw new ArgumentException($"An assistant message cannot contain {content.GetType().Name}.", nameof(message));
            }
        }

        return blocks;
    }

    private static IEnumerable<BetaContentBlockParam> OpaqueBlocks(AiOpaqueContent content)
    {
        JsonElement blocks;
        try
        {
            using JsonDocument document = JsonDocument.Parse(content.Json);
            blocks = document.RootElement.Clone();
        }
        catch (JsonException exception)
        {
            throw new ArgumentException("The provider content of an assistant message is not valid JSON.", nameof(content), exception);
        }

        if (blocks.ValueKind != JsonValueKind.Array || blocks.EnumerateArray().Any(block => block.ValueKind != JsonValueKind.Object))
        {
            throw new ArgumentException("The provider content of an assistant message is not an array of content blocks.", nameof(content));
        }

        return [.. blocks.EnumerateArray().Select(block => new BetaContentBlockParam(block))];
    }

    private static Dictionary<string, JsonElement> ParseObject(string json, string message)
    {
        try
        {
            using JsonDocument document = JsonDocument.Parse(json);
            if (document.RootElement.ValueKind != JsonValueKind.Object)
            {
                throw new ArgumentException(message, nameof(json));
            }

            return document.RootElement.EnumerateObject().ToDictionary(property => property.Name, property => property.Value.Clone(), StringComparer.Ordinal);
        }
        catch (JsonException exception)
        {
            throw new ArgumentException(message, nameof(json), exception);
        }
    }
}
