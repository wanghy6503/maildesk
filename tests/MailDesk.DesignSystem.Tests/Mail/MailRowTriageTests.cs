using System.Globalization;
using System.Windows;
using System.Windows.Automation.Peers;
using System.Windows.Controls;
using System.Windows.Documents;
using MailDesk.DesignSystem.Mail;

namespace MailDesk.DesignSystem.Tests.Mail;

/// <summary>
/// 郵件列的智慧整理：重點取代摘要的位置並以 AI 的圖示標示、「可能需要處理」的提示圖示，以及輔助名稱。
/// 版面的檢查在同一次呼叫中先套用標準密度的淺色主題：主題是整個測試組件共用的，其他測試可能在兩次呼叫之間換掉它。
/// </summary>
public sealed class MailRowTriageTests
{
    [Fact]
    public void The_gist_takes_the_place_of_the_preview_in_the_three_line_layout_with_the_ai_mark()
    {
        (string? shown, bool previewVisible, bool gistIcon, bool hintIcon) = WpfThread.Invoke(service =>
        {
            service.Apply(MailTestHost.Light);
            MailRow row = MailTestHost.Layout(new MailRow { Sender = "Ming", Subject = "Report", Preview = "Snippet", Gist = "Ming asks for the report" }, 380);
            TextBlock preview = MailTestHost.Part<TextBlock>(row, "PreviewText");
            return (TextHighlight.GetText(preview), preview.Visibility == Visibility.Visible, Visible(row, "GistIcon"), Visible(row, "HintIcon"));
        });

        Assert.Equal("Ming asks for the report", shown);
        Assert.True(previewVisible);
        Assert.True(gistIcon);
        Assert.False(hintIcon);
    }

    [Fact]
    public void A_gist_is_shown_even_before_the_body_gives_a_preview()
    {
        bool visible = WpfThread.Invoke(service =>
        {
            service.Apply(MailTestHost.Light);
            return MailTestHost.Part<TextBlock>(MailTestHost.Layout(new MailRow { Sender = "Ming", Gist = "Gist" }, 380), "PreviewText").Visibility == Visibility.Visible;
        });

        Assert.True(visible);
    }

    [Fact]
    public void The_single_line_layout_puts_the_gist_after_the_subject_and_shows_the_hint()
    {
        (string? run, bool gistIcon, bool hintIcon) = WpfThread.Invoke(service =>
        {
            service.Apply(MailTestHost.Light);
            MailRow row = MailTestHost.Layout(new MailRow { Sender = "Ming", Subject = "Report", Preview = "Snippet", Gist = "Gist", TriageHint = "May need action" }, 1200);
            Assert.Equal(MailRowLayout.SingleLine, row.Layout);
            return (TextHighlight.GetText((Span)row.Template.FindName("PreviewRun", row)), Visible(row, "GistIcon"), Visible(row, "HintIcon"));
        });

        Assert.Equal(" — Gist", run);
        Assert.True(gistIcon);
        Assert.True(hintIcon);
    }

    [Fact]
    public void Without_a_gist_the_row_looks_as_before()
    {
        (string? shown, bool gistIcon, bool hintIcon) = WpfThread.Invoke(service =>
        {
            service.Apply(MailTestHost.Light);
            MailRow row = MailTestHost.Layout(new MailRow { Sender = "Ming", Subject = "Report", Preview = "Snippet" }, 380);
            return (TextHighlight.GetText(MailTestHost.Part<TextBlock>(row, "PreviewText")), Visible(row, "GistIcon"), Visible(row, "HintIcon"));
        });

        Assert.Equal("Snippet", shown);
        Assert.False(gistIcon);
        Assert.False(hintIcon);
    }

    [Fact]
    public void The_composed_name_reads_the_hint_and_the_gist_before_the_account()
    {
        string name = WpfThread.Invoke(_ =>
        {
            CultureInfo previous = CultureInfo.CurrentUICulture;
            CultureInfo.CurrentUICulture = CultureInfo.GetCultureInfo("en");
            try
            {
                var row = new MailRow { Sender = "Ming", Subject = "Report", TimeText = "14:32", Gist = "Ming asks for the report", TriageHint = "May need action", AccountName = "Work" };
                return UIElementAutomationPeer.CreatePeerForElement(row).GetName();
            }
            finally
            {
                CultureInfo.CurrentUICulture = previous;
            }
        });

        Assert.Equal("Ming, Report, 14:32, May need action, Ming asks for the report, Account: Work", name);
    }

    private static bool Visible(MailRow row, string part) => MailTestHost.Part<UIElement>(row, part).Visibility == Visibility.Visible;
}
