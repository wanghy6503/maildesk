using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Documents;
using System.Windows.Input;
using MailDesk.Presentation.Calendar;

namespace MailDesk.Desktop.Calendar;

/// <summary>
/// 以文字區塊顯示不可信的純文字：一般的文字是文字，連結是可以用鍵盤到達的超連結，按下時把網址交給命令（經過連結的確認才開啟）。
/// 不解讀任何標記，所以描述中的 HTML 照原樣以文字顯示。
/// </summary>
internal static class CalendarText
{
    public static readonly DependencyProperty SegmentsProperty = DependencyProperty.RegisterAttached(
        "Segments", typeof(IReadOnlyList<CalendarTextSegment>), typeof(CalendarText), new PropertyMetadata(null, OnChanged));

    public static readonly DependencyProperty LinkCommandProperty = DependencyProperty.RegisterAttached(
        "LinkCommand", typeof(ICommand), typeof(CalendarText), new PropertyMetadata(null, OnChanged));

    public static IReadOnlyList<CalendarTextSegment>? GetSegments(DependencyObject element) => (IReadOnlyList<CalendarTextSegment>?)element.GetValue(SegmentsProperty);

    public static void SetSegments(DependencyObject element, IReadOnlyList<CalendarTextSegment>? value) => element.SetValue(SegmentsProperty, value);

    public static ICommand? GetLinkCommand(DependencyObject element) => (ICommand?)element.GetValue(LinkCommandProperty);

    public static void SetLinkCommand(DependencyObject element, ICommand? value) => element.SetValue(LinkCommandProperty, value);

    private static void OnChanged(DependencyObject element, DependencyPropertyChangedEventArgs e)
    {
        if (element is not TextBlock text)
        {
            return;
        }

        text.Inlines.Clear();
        ICommand? command = GetLinkCommand(text);
        foreach (CalendarTextSegment segment in GetSegments(text) ?? [])
        {
            if (segment.Address is { } address && command is not null)
            {
                var link = new Hyperlink(new Run(segment.Text)) { Command = command, CommandParameter = address };
                AutomationProperties.SetName(link, segment.Text);
                text.Inlines.Add(link);
            }
            else
            {
                text.Inlines.Add(new Run(segment.Text));
            }
        }
    }
}
