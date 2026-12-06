using System.Text;

namespace MailDesk.Core.Ai;

/// <summary>
/// 保守的 token 估計：每個中日韓字元（漢字、假名、韓文、注音、全形與中日韓標點）算 1 個 token，
/// 其他文字每 3 個 UTF-8 位元組算 1 個（無條件進位）。實際的 tokenizer 通常更省，所以估計偏高，
/// 用於送出前的預算檢查與輸入長度的規劃；用量回報之後以實際值記帳。
/// </summary>
public static class AiTokenEstimator
{
    /// <summary>估計一段文字的 token 數。</summary>
    public static long Estimate(string? text)
    {
        if (string.IsNullOrEmpty(text))
        {
            return 0;
        }

        long cjk = 0;
        long otherBytes = 0;
        foreach (Rune rune in text.EnumerateRunes())
        {
            if (IsCjk(rune.Value))
            {
                cjk++;
            }
            else
            {
                otherBytes += rune.Utf8SequenceLength;
            }
        }

        return cjk + ((otherBytes + 2) / 3);
    }

    /// <summary>
    /// 估計一個請求的輸入 token：固定指令、每則訊息的全部內容（文字、工具呼叫的參數、工具結果、不透明的供應者內容）、
    /// 工具的宣告與輸出的 schema。
    /// </summary>
    public static long Estimate(AiModelRequest request)
    {
        ArgumentNullException.ThrowIfNull(request);
        long total = Estimate(request.Instructions);
        foreach (AiMessage message in request.Messages)
        {
            foreach (AiContent content in message.Content)
            {
                total += content switch
                {
                    AiTextContent text => Estimate(text.Text),
                    AiToolCallContent call => Estimate(call.ToolName) + Estimate(call.ArgumentsJson),
                    AiToolResultContent result => Estimate(result.Text),
                    AiOpaqueContent opaque => Estimate(opaque.Json),
                    _ => 0,
                };
            }
        }

        foreach (AiToolDefinition tool in request.Tools)
        {
            total += Estimate(tool.Name) + Estimate(tool.Description) + Estimate(tool.InputSchemaJson);
        }

        if (request.Output is AiOutputFormat.JsonSchemaFormat schema)
        {
            total += Estimate(schema.Name) + Estimate(schema.SchemaJson);
        }

        return total;
    }

    private static bool IsCjk(int code) =>
        code is (>= 0x1100 and <= 0x11FF) // 韓文字母
            or (>= 0x2E80 and <= 0x2FDF) // 中日韓部首
            or (>= 0x3000 and <= 0x303F) // 中日韓符號與標點
            or (>= 0x3040 and <= 0x30FF) // 平假名與片假名
            or (>= 0x3100 and <= 0x31BF) // 注音與韓文相容字母
            or (>= 0x31C0 and <= 0x31FF) // 筆畫與片假名擴充
            or (>= 0x3200 and <= 0x4DBF) // 圍繞字元、相容字元與擴充 A
            or (>= 0x4E00 and <= 0x9FFF) // 中日韓統一表意文字
            or (>= 0xA960 and <= 0xA97F) // 韓文字母擴充 A
            or (>= 0xAC00 and <= 0xD7FF) // 韓文音節與字母擴充 B
            or (>= 0xF900 and <= 0xFAFF) // 相容表意文字
            or (>= 0xFE30 and <= 0xFE4F) // 相容形式
            or (>= 0xFF00 and <= 0xFFEF) // 全形與半形
            or (>= 0x20000 and <= 0x3FFFF); // 擴充 B 以後
}
