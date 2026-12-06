using System.Text;

namespace MailDesk.Core.Ai;

/// <summary>
/// 「檢視將送出的內容」：一次執行會使用的端點與模型、估計的大小，以及每一段的完整文字（固定指令與圍欄後的資料）。
/// 以將要交給閘道的任務定義本身建立，段落中的請求就是送出的請求，所以畫面上看到的與實際送出的一定相同。
/// </summary>
/// <remarks>
/// 彙整的請求要等各段落完成、以它們的結果才能建立，所以預覽只以 <see cref="HasCombineStep"/> 說明之後還有一次彙整。
/// 撰寫助手、自訂動作等其他內容處理類的動作也以 <see cref="For"/> 從自己的任務定義建立預覽。
/// </remarks>
public sealed record AiRequestPreview
{
    /// <summary>端點、模型、推理強度與同意的狀態。</summary>
    public required AiEndpointDescription Endpoint { get; init; }

    /// <summary>各段落，依送出的順序。</summary>
    public required IReadOnlyList<AiPreviewSegment> Segments { get; init; }

    /// <summary>各段落完成之後還有一次彙整的請求（內容是各段落的結果）。</summary>
    public bool HasCombineStep { get; init; }

    /// <summary>各段落估計的輸入 token 合計（保守的估計，見 <see cref="AiTokenEstimator"/>），不含彙整的請求。</summary>
    public long EstimatedInputTokens => Segments.Sum(segment => segment.EstimatedInputTokens);

    /// <summary>以端點與任務定義建立預覽；段落的請求原樣引用，不複製。</summary>
    /// <param name="endpoint">閘道為這個動作與模型描述的端點（<see cref="IAiGateway.DescribeEndpoint"/>）。</param>
    /// <param name="definition">將要交給 <see cref="IAiGateway.StartTaskAsync"/> 的定義。</param>
    public static AiRequestPreview For(AiEndpointDescription endpoint, AiTaskDefinition definition)
    {
        ArgumentNullException.ThrowIfNull(endpoint);
        ArgumentNullException.ThrowIfNull(definition);
        return new AiRequestPreview
        {
            Endpoint = endpoint,
            Segments = [.. definition.Segments.Select(segment => new AiPreviewSegment(segment.Id, segment.Request))],
            HasCombineStep = definition.Combine is not null,
        };
    }
}

/// <summary>預覽中的一個段落。</summary>
/// <param name="Id">段落識別（與任務的段落相同）。</param>
/// <param name="Request">送出的請求。</param>
public sealed record AiPreviewSegment(string Id, AiModelRequest Request)
{
    /// <summary>估計的輸入 token（固定指令、全部訊息與輸出的 schema）。</summary>
    public long EstimatedInputTokens => AiTokenEstimator.Estimate(Request);

    /// <summary>請求的完整文字，見 <see cref="Render"/>。</summary>
    public string Text => Render(Request);

    /// <summary>
    /// 把請求寫成可以閱讀的文字：固定指令、依序的每一則訊息（標示角色），以及以供應者的機制送出的輸出 schema。
    /// 每個區塊以 <c># </c> 開頭的一行標示；內容原樣保留。
    /// </summary>
    public static string Render(AiModelRequest request)
    {
        ArgumentNullException.ThrowIfNull(request);
        var text = new StringBuilder();
        text.Append("# Instructions\n").Append(request.Instructions).Append("\n\n");
        foreach (AiMessage message in request.Messages)
        {
            text.Append(message.Role == AiRole.User ? "# User\n" : "# Assistant\n");
            foreach (AiContent content in message.Content)
            {
                switch (content)
                {
                    case AiTextContent part:
                        text.Append(part.Text);
                        break;
                    case AiToolCallContent call:
                        text.Append("[tool call ").Append(call.ToolName).Append("] ").Append(call.ArgumentsJson);
                        break;
                    case AiToolResultContent result:
                        text.Append(result.IsError ? "[tool error] " : "[tool result] ").Append(result.Text);
                        break;
                    case AiOpaqueContent:
                        text.Append("[provider content]");
                        break;
                }

                text.Append('\n');
            }

            text.Append('\n');
        }

        if (request.Output is AiOutputFormat.JsonSchemaFormat schema)
        {
            text.Append("# Output: JSON schema ").Append(schema.Name).Append('\n').Append(schema.SchemaJson).Append('\n');
        }

        return text.ToString();
    }
}
