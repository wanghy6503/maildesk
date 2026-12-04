using MailDesk.Presentation.Localization;

namespace MailDesk.Presentation.Status;

/// <summary>帳號狀態與同步摘要的介面文字。資源檔與這個型別同名，預設為台灣繁體中文，另有英文。</summary>
public sealed class StatusStrings
{
    private StatusStrings()
    {
    }

    internal static StringTable Table { get; } = StringTable.For<StatusStrings>();
}
