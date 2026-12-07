using System.Globalization;
using System.Text;
using MailDesk.Core.Ai;
using MailDesk.Core.Ai.Agent;

namespace MailDesk.Presentation.Ai.Ask;

/// <summary>
/// 「檢視將送出的內容」的文字：端點（主機與路徑）、模型、估計的大小，以及實際的完整內容（固定指令、對話與工具的宣告）。
/// 內容原樣列出、不做任何轉換；介面以唯讀的純文字顯示。
/// </summary>
public static class AskMailboxPreviewText
{
    public static string Render(AskMailboxPreview preview)
    {
        ArgumentNullException.ThrowIfNull(preview);
        var text = new StringBuilder();
        if (preview.Endpoint is not { } endpoint)
        {
            Line(text, AskMailboxStrings.Get("Preview.NotConfigured"));
        }
        else
        {
            Line(text, AskMailboxStrings.Format("Preview.Endpoint", endpoint.Origin, endpoint.Path));
            Line(text, AskMailboxStrings.Format("Preview.Model", endpoint.ModelDisplayName, endpoint.ModelId));
        }

        Line(text, AskMailboxStrings.Format("Preview.Size", preview.EstimatedInputTokens.ToString("N0", CultureInfo.CurrentCulture)));
        AiModelRequest request = preview.Request;
        Heading(text, AskMailboxStrings.Get("Preview.Instructions"));
        Line(text, request.Instructions);
        Heading(text, AskMailboxStrings.Get("Preview.Messages"));
        foreach (AiMessage message in request.Messages)
        {
            Line(text, "[" + AskMailboxStrings.Get(message.Role == AiRole.User ? "Preview.User" : "Preview.AssistantRole") + "]");
            foreach (AiContent content in message.Content)
            {
                switch (content)
                {
                    case AiTextContent plain:
                        Line(text, plain.Text);
                        break;
                    case AiToolCallContent call:
                        Line(text, AskMailboxStrings.Format("Preview.ToolCall", call.ToolName, call.CallId, call.ArgumentsJson));
                        break;
                    case AiToolResultContent result:
                        Line(text, AskMailboxStrings.Format(result.IsError ? "Preview.ToolError" : "Preview.ToolResult", result.CallId));
                        Line(text, result.Text);
                        break;
                    case AiOpaqueContent:
                        Line(text, AskMailboxStrings.Get("Preview.Opaque"));
                        break;
                }
            }

            text.Append('\n');
        }

        Heading(text, AskMailboxStrings.Get("Preview.Tools"));
        foreach (AiToolDefinition tool in request.Tools)
        {
            Line(text, tool.Name + ": " + tool.Description);
            Line(text, tool.InputSchemaJson);
        }

        return text.ToString().TrimEnd('\n');
    }

    private static void Heading(StringBuilder text, string heading)
    {
        text.Append('\n');
        Line(text, "== " + heading + " ==");
    }

    private static void Line(StringBuilder text, string line) => text.Append(line).Append('\n');
}
