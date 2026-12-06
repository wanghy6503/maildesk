using System.Globalization;
using System.Windows.Data;
using MailDesk.DesignSystem.Markdown;
using MailDesk.Presentation.Ai.Ask;

namespace MailDesk.Desktop.Ai.Ask;

/// <summary>
/// 把一個問題的引用解析（<see cref="AskMailboxTurnViewModel.ResolveCitation"/>）轉成受限 Markdown 呈現元件的標籤：
/// 有效的引用以引用本身為參數，按下時開啟討論串；無效的引用標示為無效、不能按。
/// </summary>
internal sealed class AskCitationResolverConverter : IValueConverter
{
    public static AskCitationResolverConverter Instance { get; } = new();

    public object? Convert(object? value, Type targetType, object? parameter, CultureInfo culture)
    {
        if (value is not AskMailboxTurnViewModel turn)
        {
            return null;
        }

        return new Func<string, MarkdownCitationTag?>(token => turn.ResolveCitation(token) is { } citation
            ? new MarkdownCitationTag(citation.Text, citation.IsValid, citation) { Description = citation.AutomationName }
            : null);
    }

    public object ConvertBack(object? value, Type targetType, object? parameter, CultureInfo culture) =>
        throw new NotSupportedException();
}
