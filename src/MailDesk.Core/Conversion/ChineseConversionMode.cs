using System.Text.Json.Serialization;

namespace MailDesk.Core.Conversion;

/// <summary>把簡體中文顯示為台灣繁體的模式。列舉的預設成員（數值 0）是不轉換。</summary>
[JsonConverter(typeof(JsonStringEnumConverter<ChineseConversionMode>))]
public enum ChineseConversionMode
{
    /// <summary>不轉換，顯示原文；以這個模式使用轉換服務時不會載入轉換引擎。</summary>
    Off,

    /// <summary>台灣字形（OpenCC 的 <c>s2tw</c>）：簡體字轉成台灣字形，不改變詞彙。</summary>
    TaiwanCharacters,

    /// <summary>台灣字形與常用詞彙（OpenCC 的 <c>s2twp</c>）：另外把詞彙轉成台灣的常用說法。</summary>
    TaiwanPhrases,
}
