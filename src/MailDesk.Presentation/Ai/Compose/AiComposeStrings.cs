using MailDesk.Presentation.Localization;

namespace MailDesk.Presentation.Ai.Compose;

/// <summary>AI 撰寫助手（撰寫檢視的 AI 選單與面板）的介面文字。資源檔與這個型別同名，預設為台灣繁體中文，另有英文。</summary>
public sealed class AiComposeStrings
{
    private AiComposeStrings()
    {
    }

    internal static StringTable Table { get; } = StringTable.For<AiComposeStrings>();

    /// <summary>以目前的介面文化取得文字；找不到索引鍵時擲出例外。</summary>
    public static string Get(string key) => Table[key];

    /// <summary>以資源鍵取得格式字串並代入參數。</summary>
    public static string Format(string key, params object?[] arguments) => Table.Format(key, arguments);
}
