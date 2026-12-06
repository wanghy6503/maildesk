using System.Globalization;
using System.Text.Json;
using MailDesk.Core.Ai;

namespace MailDesk.Infrastructure.Ai.Prompts;

/// <summary>
/// 從模型的輸出取出 JSON 物件。容忍以程式碼圍欄（<c>```json</c>）包住的 JSON，以及物件前後多餘的文字。
/// </summary>
public static class AiJson
{
    /// <summary>
    /// 取出輸出中唯一的 JSON 物件：先去掉程式碼圍欄後整段解析；不成功時解析第一個 <c>{</c> 到最後一個 <c>}</c> 之間的文字。
    /// </summary>
    public static bool TryParseObject(string? output, out JsonElement element)
    {
        element = default;
        if (string.IsNullOrWhiteSpace(output))
        {
            return false;
        }

        string text = StripFence(output.Trim());
        if (TryParse(text, out element))
        {
            return true;
        }

        int start = text.IndexOf('{', StringComparison.Ordinal);
        int end = text.LastIndexOf('}');
        return start >= 0 && end > start && TryParse(text[start..(end + 1)], out element);
    }

    /// <summary>
    /// 文字中依序出現的每一個完整的 JSON 物件（例如分段處理時各段的輸出以空行相接）。無法解析的部分略過；
    /// 已經包含在一個物件中的內層物件不會另外列出。
    /// </summary>
    public static IReadOnlyList<JsonElement> Objects(string? text)
    {
        var found = new List<JsonElement>();
        if (string.IsNullOrEmpty(text))
        {
            return found;
        }

        int position = 0;
        while ((position = text.IndexOf('{', position)) >= 0)
        {
            int end = MatchingBrace(text, position);
            if (end > position && TryParse(text[position..(end + 1)], out JsonElement element))
            {
                found.Add(element);
                position = end + 1;
            }
            else
            {
                position++;
            }
        }

        return found;
    }

    private static string StripFence(string text)
    {
        if (!text.StartsWith("```", StringComparison.Ordinal))
        {
            return text;
        }

        int firstLine = text.IndexOf('\n', StringComparison.Ordinal);
        int closing = text.LastIndexOf("```", StringComparison.Ordinal);
        return firstLine > 0 && closing > firstLine ? text[(firstLine + 1)..closing].Trim() : text;
    }

    private static bool TryParse(string text, out JsonElement element)
    {
        try
        {
            using var document = JsonDocument.Parse(text);
            if (document.RootElement.ValueKind == JsonValueKind.Object)
            {
                element = document.RootElement.Clone();
                return true;
            }
        }
        catch (JsonException)
        {
            // 不是完整的 JSON；由呼叫端改用其他方式或略過
        }

        element = default;
        return false;
    }

    /// <summary>從 <paramref name="start"/> 的 <c>{</c> 找到對應的 <c>}</c>（略過字串中的括號）；找不到時為 -1。</summary>
    private static int MatchingBrace(string text, int start)
    {
        int depth = 0;
        bool inString = false;
        for (int i = start; i < text.Length; i++)
        {
            char c = text[i];
            if (inString)
            {
                if (c == '\\')
                {
                    i++;
                }
                else if (c == '"')
                {
                    inString = false;
                }
            }
            else if (c == '"')
            {
                inString = true;
            }
            else if (c == '{')
            {
                depth++;
            }
            else if (c == '}' && --depth == 0)
            {
                return i;
            }
        }

        return -1;
    }
}

/// <summary>
/// 一種結構化輸出：名稱、JSON schema、型別化的反序列化與明確的檢查。模型宣告支援結構化輸出時以供應者的機制送出 schema，
/// 否則把 schema 寫進固定指令並要求只輸出 JSON；兩種情形都由 <see cref="Validate"/> 驗證，閘道在不合格時附上錯誤再試一次。
/// </summary>
/// <typeparam name="T">輸出的型別（以 <c>System.Text.Json</c> 反序列化）。</typeparam>
/// <param name="name">schema 的名稱（英文字母、數字與底線）。</param>
/// <param name="schemaJson">JSON schema。</param>
/// <param name="check">反序列化之後的檢查：合格時為 <see langword="null"/>，否則是給模型看的英文錯誤說明。</param>
public sealed class AiJsonOutput<T>(string name, string schemaJson, Func<T, string?> check)
    where T : class
{
    private static readonly JsonSerializerOptions Options = new() { PropertyNameCaseInsensitive = true };

    public string Name { get; } = name;

    public string SchemaJson { get; } = schemaJson;

    /// <summary>模型宣告支援結構化輸出時是 schema 的格式，否則是文字（schema 寫在固定指令中）。</summary>
    public AiOutputFormat Format(AiModelCapabilities capabilities) =>
        capabilities.HasFlag(AiModelCapabilities.StructuredOutput) ? AiOutputFormat.Json(Name, SchemaJson) : AiOutputFormat.Text;

    /// <summary>固定指令中的輸出格式要求：只輸出一個 JSON 物件；模型不支援結構化輸出時附上 schema。</summary>
    public string FormatRule(AiModelCapabilities capabilities) =>
        capabilities.HasFlag(AiModelCapabilities.StructuredOutput)
            ? "Reply with only one JSON object in the requested structure."
            : "Reply with only one JSON object that conforms to the following JSON schema, with no other text before or after it:\n" + SchemaJson;

    /// <summary>驗證一個輸出；合格時為 <see langword="null"/>，否則是給模型看的英文錯誤說明（不含輸出的內容）。可以作為 <see cref="AiOutputValidator"/>。</summary>
    public string? Validate(string output) => Read(output, out _);

    /// <summary>解析一個輸出；不合格時為 <see langword="null"/>。</summary>
    public T? Parse(string? output) => Read(output, out T? value) is null ? value : null;

    /// <summary>文字中每一個合格的 JSON 物件（分段處理而沒有彙整時，各段的輸出以空行相接）。</summary>
    public IReadOnlyList<T> ParseAll(string? text)
    {
        var values = new List<T>();
        foreach (JsonElement element in AiJson.Objects(text))
        {
            if (Read(element, out T? value) is null)
            {
                values.Add(value!);
            }
        }

        return values;
    }

    private string? Read(string? output, out T? value)
    {
        value = null;
        return AiJson.TryParseObject(output, out JsonElement element) ? Read(element, out value) : "The output is not a single JSON object.";
    }

    private string? Read(JsonElement element, out T? value)
    {
        value = null;
        try
        {
            value = element.Deserialize<T>(Options);
        }
        catch (JsonException exception)
        {
            return string.Create(CultureInfo.InvariantCulture, $"The value at {exception.Path ?? "$"} does not match the schema.");
        }

        if (value is null)
        {
            return "The output is not a JSON object.";
        }

        string? error = check(value);
        if (error is not null)
        {
            value = null;
        }

        return error;
    }
}
