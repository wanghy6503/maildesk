using MailDesk.Presentation.Localization;

namespace MailDesk.Presentation.Rules;

/// <summary>來信規則的介面文字。資源檔與這個型別同名，預設為台灣繁體中文，另有英文。</summary>
internal sealed class RuleStrings
{
    private RuleStrings()
    {
    }

    public static StringTable Table { get; } = StringTable.For<RuleStrings>();
}
