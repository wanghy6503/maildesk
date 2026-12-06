using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Documents;
using MailDesk.Presentation.Ai.Ask;

namespace MailDesk.Desktop.Ai.Ask;

/// <summary>
/// 把回答放進 <see cref="TextBlock"/>：結束之前是串流中的純文字（<see cref="AnswerProperty"/>），結束之後是切好的段落
/// （<see cref="SegmentsProperty"/>）——純文字是 <see cref="Run"/>，有效的引用是可以點擊的 <see cref="Hyperlink"/>（開啟討論串），
/// 無效的引用以警示色的文字顯示且不能點擊。模型的輸出只當純文字，不解讀任何標記。
/// </summary>
internal static class AskMailboxAnswerText
{
    public static readonly DependencyProperty AnswerProperty = DependencyProperty.RegisterAttached(
        "Answer", typeof(string), typeof(AskMailboxAnswerText), new PropertyMetadata(string.Empty, OnChanged));

    public static readonly DependencyProperty SegmentsProperty = DependencyProperty.RegisterAttached(
        "Segments", typeof(IReadOnlyList<AskMailboxSegment>), typeof(AskMailboxAnswerText), new PropertyMetadata(null, OnChanged));

    public static string GetAnswer(DependencyObject element) => (string)element.GetValue(AnswerProperty);

    public static void SetAnswer(DependencyObject element, string value) => element.SetValue(AnswerProperty, value);

    public static IReadOnlyList<AskMailboxSegment>? GetSegments(DependencyObject element) => (IReadOnlyList<AskMailboxSegment>?)element.GetValue(SegmentsProperty);

    public static void SetSegments(DependencyObject element, IReadOnlyList<AskMailboxSegment>? value) => element.SetValue(SegmentsProperty, value);

    private static void OnChanged(DependencyObject element, DependencyPropertyChangedEventArgs e)
    {
        if (element is not TextBlock block)
        {
            return;
        }

        block.Inlines.Clear();
        IReadOnlyList<AskMailboxSegment>? segments = GetSegments(block);
        if (segments is not { Count: > 0 })
        {
            block.Inlines.Add(new Run(GetAnswer(block) ?? string.Empty));
            return;
        }

        foreach (AskMailboxSegment segment in segments)
        {
            block.Inlines.Add(segment switch
            {
                AskMailboxCitationSegment { IsValid: true } citation => Link(citation),
                AskMailboxCitationSegment citation => Invalid(citation),
                AskMailboxTextSegment text => new Run(text.Text),
                _ => new Run(string.Empty),
            });
        }
    }

    private static Hyperlink Link(AskMailboxCitationSegment citation)
    {
        var link = new Hyperlink(new Run(citation.Text)) { Command = citation.OpenCommand };
        AutomationProperties.SetName(link, citation.AutomationName);
        AutomationProperties.SetAutomationId(link, "MailDesk.AskMailbox.Citation");
        return link;
    }

    private static Run Invalid(AskMailboxCitationSegment citation)
    {
        var run = new Run(citation.Text);
        run.SetResourceReference(TextElement.ForegroundProperty, "Md.Brush.Status.Warning.Text");
        AutomationProperties.SetName(run, citation.AutomationName);
        return run;
    }
}
