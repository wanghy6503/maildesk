using System.Windows;
using System.Windows.Controls;
using System.Windows.Documents;
using MailDesk.Core.Ai.Compose;
using MailDesk.Presentation.Ai.Compose;

namespace MailDesk.Desktop.Ai.Compose;

/// <summary>
/// 把差異比較的段落放進 <see cref="TextBlock"/>：刪除的文字加刪除線並以 ［－…］ 標示，加入的文字加底線並以 ［＋…］ 標示，
/// 另外以背景色區分；只看顏色也能分辨、只看標示也能分辨。相同的部分照原樣。
/// </summary>
internal static class AiDiffText
{
    public static readonly DependencyProperty SegmentsProperty = DependencyProperty.RegisterAttached(
        "Segments",
        typeof(IReadOnlyList<AiDiffSegmentViewModel>),
        typeof(AiDiffText),
        new PropertyMetadata(null, OnSegmentsChanged));

    public static IReadOnlyList<AiDiffSegmentViewModel>? GetSegments(DependencyObject element) =>
        (IReadOnlyList<AiDiffSegmentViewModel>?)element.GetValue(SegmentsProperty);

    public static void SetSegments(DependencyObject element, IReadOnlyList<AiDiffSegmentViewModel>? value) => element.SetValue(SegmentsProperty, value);

    private static void OnSegmentsChanged(DependencyObject element, DependencyPropertyChangedEventArgs e)
    {
        if (element is not TextBlock text)
        {
            return;
        }

        text.Inlines.Clear();
        if (e.NewValue is not IReadOnlyList<AiDiffSegmentViewModel> segments)
        {
            return;
        }

        foreach (AiDiffSegmentViewModel segment in segments)
        {
            if (segment.Kind == TextDiffKind.Unchanged)
            {
                text.Inlines.Add(new Run(segment.Text));
                continue;
            }

            var span = new Span();
            span.SetResourceReference(TextElement.BackgroundProperty, segment.IsDeleted ? "Md.Brush.Status.Danger.Surface" : "Md.Brush.Status.Success.Surface");
            span.SetResourceReference(TextElement.ForegroundProperty, segment.IsDeleted ? "Md.Brush.Status.Danger.Text" : "Md.Brush.Status.Success.Text");
            span.Inlines.Add(new Run(segment.OpenMark));
            span.Inlines.Add(new Run(segment.Text) { TextDecorations = segment.IsDeleted ? TextDecorations.Strikethrough : TextDecorations.Underline });
            span.Inlines.Add(new Run(segment.CloseMark));
            text.Inlines.Add(span);
        }
    }
}
