using MailDesk.Presentation.Localization;

namespace MailDesk.Presentation.Reading.Safety;

/// <summary>
/// 退訂與安全提示的介面文字（卡片標頭的警示、退訂的確認與結果、撰寫檢視的回覆地址警示）。
/// 資源檔與這個型別同名，預設為台灣繁體中文，另有英文。
/// </summary>
public sealed class MailSafetyStrings
{
    private MailSafetyStrings()
    {
    }

    internal static StringTable Table { get; } = StringTable.For<MailSafetyStrings>();
}
