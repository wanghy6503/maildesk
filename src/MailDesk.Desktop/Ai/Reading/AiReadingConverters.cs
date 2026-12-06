using System.Globalization;
using System.Windows;
using System.Windows.Data;
using MailDesk.DesignSystem.Markdown;
using MailDesk.Presentation.Ai.Reading;

namespace MailDesk.Desktop.Ai.Reading;

/// <summary>為真時隱藏、為假時顯示。</summary>
internal sealed class CollapsedWhenTrueConverter : IValueConverter
{
    public static CollapsedWhenTrueConverter Instance { get; } = new();

    public object Convert(object? value, Type targetType, object? parameter, CultureInfo culture) =>
        value is true ? Visibility.Collapsed : Visibility.Visible;

    public object ConvertBack(object? value, Type targetType, object? parameter, CultureInfo culture) =>
        throw new NotSupportedException();
}

/// <summary>清單有項目時顯示。</summary>
internal sealed class NonEmptyVisibilityConverter : IValueConverter
{
    public static NonEmptyVisibilityConverter Instance { get; } = new();

    public object Convert(object? value, Type targetType, object? parameter, CultureInfo culture) =>
        value is System.Collections.ICollection { Count: > 0 } ? Visibility.Visible : Visibility.Collapsed;

    public object ConvertBack(object? value, Type targetType, object? parameter, CultureInfo culture) =>
        throw new NotSupportedException();
}

/// <summary>
/// 把結果的引用解析（<see cref="AiReadingResultViewModel.ResolveCitation"/>）轉成呈現元件的標籤：有效的引用以郵件為參數，
/// 按下時選到那封郵件；無效的引用標示為無效。
/// </summary>
internal sealed class CitationResolverConverter : IValueConverter
{
    public static CitationResolverConverter Instance { get; } = new();

    public object? Convert(object? value, Type targetType, object? parameter, CultureInfo culture)
    {
        if (value is not AiReadingResultViewModel result)
        {
            return null;
        }

        return new Func<string, MarkdownCitationTag?>(token => result.ResolveCitation(token) is { } citation
            ? new MarkdownCitationTag(citation.Label, citation.IsValid, citation.Message) { Description = citation.Description }
            : null);
    }

    public object ConvertBack(object? value, Type targetType, object? parameter, CultureInfo culture) =>
        throw new NotSupportedException();
}
