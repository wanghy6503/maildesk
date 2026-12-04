using System.Globalization;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Automation.Peers;
using System.Windows.Automation.Provider;
using System.Windows.Controls;
using MailDesk.DesignSystem.Mail;

namespace MailDesk.DesignSystem.Tests.Mail;

/// <summary>附件的檔名與類型、徽章與數量的顯示，以及其他小元件的通知與輔助名稱。</summary>
public sealed class AttachmentAndCountTests
{
    [Theory]
    [InlineData("report.pdf", "report", ".pdf")]
    [InlineData("archive.tar.gz", "archive.tar", ".gz")]
    [InlineData("第三季營運報告.docx", "第三季營運報告", ".docx")]
    [InlineData(".gitignore", ".gitignore", "")]
    [InlineData("README", "README", "")]
    [InlineData("", "", "")]
    [InlineData(null, "", "")]
    public void File_names_split_into_a_stem_and_a_kept_extension(string? name, string stem, string extension) =>
        Assert.Equal((stem, extension), AttachmentItem.SplitFileName(name));

    [Theory]
    [InlineData("a.PDF", AttachmentKind.Pdf)]
    [InlineData("photo.jpeg", AttachmentKind.Image)]
    [InlineData("budget.xlsx", AttachmentKind.Spreadsheet)]
    [InlineData("deck.pptx", AttachmentKind.Presentation)]
    [InlineData("files.zip", AttachmentKind.Archive)]
    [InlineData("voice.m4a", AttachmentKind.Audio)]
    [InlineData("clip.mp4", AttachmentKind.Video)]
    [InlineData("data.json", AttachmentKind.Code)]
    [InlineData("notes.txt", AttachmentKind.Document)]
    [InlineData("setup.exe", AttachmentKind.Other)]
    [InlineData("noextension", AttachmentKind.Other)]
    public void Kind_follows_the_extension(string name, AttachmentKind kind) => Assert.Equal(kind, AttachmentItem.KindFor(name));

    [Fact]
    public void A_long_name_is_shortened_in_the_middle_and_keeps_its_whole_extension()
    {
        (double stemShown, double stemNeeded, double extensionShown, double extensionNeeded, bool extensionInside) = WpfThread.Invoke(service =>
        {
            service.Apply(MailTestHost.Light);
            var item = new AttachmentItem { FileName = "2026-Q4-cross-department-budget-reallocation-final-v3.xlsx", SizeText = "1 MB" };
            MailTestHost.Layout(item, 260);
            var stem = MailTestHost.Part<TextBlock>(item, "FileStem");
            var extension = MailTestHost.Part<TextBlock>(item, "FileExtension");
            double shownStem = stem.ActualWidth;
            double shownExtension = extension.ActualWidth;
            Point extensionEnd = extension.TranslatePoint(new Point(extension.ActualWidth, 0), item);
            stem.Measure(new Size(double.PositiveInfinity, double.PositiveInfinity));
            extension.Measure(new Size(double.PositiveInfinity, double.PositiveInfinity));
            return (shownStem, stem.DesiredSize.Width, shownExtension, extension.DesiredSize.Width, extensionEnd.X <= item.ActualWidth);
        });

        Assert.True(stemShown < stemNeeded, "The stem should be trimmed.");
        Assert.Equal(extensionNeeded, extensionShown, 0.5);
        Assert.True(extensionInside);
    }

    [Fact]
    public void Status_text_and_automation_name_describe_the_download_state()
    {
        (string downloading, string failed, string name) = WpfThread.Invoke(_ => InEnglish(() =>
        {
            var item = new AttachmentItem { FileName = "report.pdf", SizeText = "2 MB", State = AttachmentState.Downloading, Progress = 44.6, IsDangerous = true };
            string progress = item.StatusText;
            string automation = UIElementAutomationPeer.CreatePeerForElement(item).GetName();
            item.State = AttachmentState.Failed;
            return (progress, item.StatusText, automation);
        }));

        Assert.Equal("Downloading 45%", downloading);
        Assert.Equal("Download failed", failed);
        Assert.Equal("report.pdf, 2 MB, Downloading 45%, Files of this type can harm your computer. Open it only if you trust the sender.", name);
    }

    [Theory]
    [InlineData(-1, "")]
    [InlineData(0, "")]
    [InlineData(1, "1")]
    [InlineData(999, "999")]
    [InlineData(1000, "999+")]
    [InlineData(48213, "999+")]
    public void Counts_hide_zero_and_cap_at_999(int count, string expected) => Assert.Equal(expected, CountFormat.Format(count));

    [Fact]
    public void Filter_chips_show_their_count_and_include_it_in_the_name()
    {
        (Visibility withCount, Visibility withoutCount, string text, string name) = WpfThread.Invoke(_ => InEnglish(() =>
        {
            FilterChip counted = MailTestHost.Layout(new FilterChip { Content = "Unread", Count = 1500 });
            FilterChip plain = MailTestHost.Layout(new FilterChip { Content = "All" });
            return (MailTestHost.Part<TextBlock>(counted, "Count").Visibility, MailTestHost.Part<TextBlock>(plain, "Count").Visibility,
                counted.CountText, UIElementAutomationPeer.CreatePeerForElement(counted).GetName());
        }));

        Assert.Equal(Visibility.Visible, withCount);
        Assert.Equal(Visibility.Collapsed, withoutCount);
        Assert.Equal("999+", text);
        Assert.Equal("Unread, 999+", name);
    }

    [Fact]
    public void Toggling_a_filter_chip_from_assistive_technology_raises_click_like_the_mouse()
    {
        (int clicks, bool? isChecked, ToggleState state) = WpfThread.Invoke(_ =>
        {
            FilterChip chip = MailTestHost.Layout(new FilterChip { Content = "Attachments" });
            int count = 0;
            chip.Click += (_, _) => count++;
            var toggle = (IToggleProvider)UIElementAutomationPeer.CreatePeerForElement(chip).GetPattern(PatternInterface.Toggle);
            toggle.Toggle();
            return (count, chip.IsChecked, toggle.ToggleState);
        });

        Assert.Equal(1, clicks);
        Assert.True(isChecked);
        Assert.Equal(ToggleState.On, state);
    }

    [Fact]
    public void Navigation_counts_use_plain_text_or_the_attention_badge()
    {
        ((Visibility Plain, Visibility Badge) unread, (Visibility Plain, Visibility Badge) attention, (Visibility Plain, Visibility Badge) none, string name) =
            WpfThread.Invoke(_ => InEnglish(() =>
            {
                NavItem unreadItem = MailTestHost.Layout(new NavItem { Label = "Inbox", Count = 12 });
                NavItem attentionItem = MailTestHost.Layout(new NavItem { Label = "Needs attention", Count = 3, IsCountAttention = true });
                NavItem empty = MailTestHost.Layout(new NavItem { Label = "Sent", IsCountAttention = true });
                return (Counts(unreadItem), Counts(attentionItem), Counts(empty), UIElementAutomationPeer.CreatePeerForElement(attentionItem).GetName());
            }));

        Assert.Equal((Visibility.Visible, Visibility.Collapsed), unread);
        Assert.Equal((Visibility.Collapsed, Visibility.Visible), attention);
        Assert.Equal((Visibility.Collapsed, Visibility.Collapsed), none);
        Assert.Equal("Needs attention, 3 need attention", name);
    }

    [Theory]
    [InlineData(1, "", false)]
    [InlineData(2, "2", true)]
    [InlineData(1200, "999+", true)]
    public void Thread_count_shows_only_for_more_than_one_message(int count, string text, bool visible)
    {
        (string shown, Visibility visibility) = WpfThread.Invoke(_ =>
        {
            MailRow row = MailTestHost.Layout(new MailRow { Sender = "Ming", ThreadCount = count });
            return (row.ThreadCountText, MailTestHost.Part<TextBlock>(row, "ThreadCount").Visibility);
        });

        Assert.Equal(text, shown);
        Assert.Equal(visible ? Visibility.Visible : Visibility.Collapsed, visibility);
    }

    [Fact]
    public void Recipient_chips_ask_to_be_removed_by_button_or_key_and_expose_the_address()
    {
        (int requests, string name, string shown) = WpfThread.Invoke(_ => InEnglish(() =>
        {
            var chip = new RecipientChip { Address = "ming@example", Problem = RecipientProblem.Invalid };
            int count = 0;
            chip.RemoveRequested += (_, _) => count++;
            using System.Windows.Interop.HwndSource source = MailTestHost.Host(chip);
            var remove = MailTestHost.Part<Button>(chip, "PART_Remove");
            remove.RaiseEvent(new RoutedEventArgs(System.Windows.Controls.Primitives.ButtonBase.ClickEvent, remove));
            chip.RaiseEvent(new System.Windows.Input.KeyEventArgs(System.Windows.Input.Keyboard.PrimaryDevice, source, 0, System.Windows.Input.Key.Delete)
            {
                RoutedEvent = System.Windows.Input.Keyboard.KeyDownEvent,
            });
            return (count, UIElementAutomationPeer.CreatePeerForElement(chip).GetName(), chip.ShownText);
        }));

        Assert.Equal(2, requests);
        Assert.Equal("ming@example, Invalid address", name);
        Assert.Equal("ming@example", shown);
    }

    [Fact]
    public void Navigation_items_expand_and_collapse_with_the_arrow_keys()
    {
        (bool afterRight, bool afterLeft) = WpfThread.Invoke(_ =>
        {
            var item = new NavItem { Label = "Projects", IsExpandable = true };
            using System.Windows.Interop.HwndSource source = MailTestHost.Host(item);
            item.RaiseEvent(new System.Windows.Input.KeyEventArgs(System.Windows.Input.Keyboard.PrimaryDevice, source, 0, System.Windows.Input.Key.Right)
            {
                RoutedEvent = System.Windows.Input.Keyboard.KeyDownEvent,
            });
            bool expanded = item.IsExpanded;
            item.RaiseEvent(new System.Windows.Input.KeyEventArgs(System.Windows.Input.Keyboard.PrimaryDevice, source, 0, System.Windows.Input.Key.Left)
            {
                RoutedEvent = System.Windows.Input.Keyboard.KeyDownEvent,
            });
            return (expanded, item.IsExpanded);
        });

        Assert.True(afterRight);
        Assert.False(afterLeft);
    }

    [Fact]
    public void Inline_notice_names_its_severity_title_and_message()
    {
        string name = WpfThread.Invoke(_ => InEnglish(() =>
            UIElementAutomationPeer.CreatePeerForElement(new InlineNotice { Severity = NoticeSeverity.Error, Title = "Cannot send", Message = "The attachment is too large." }).GetName()));

        Assert.Equal("Error, Cannot send, The attachment is too large.", name);
    }

    private static (Visibility Plain, Visibility Badge) Counts(NavItem item) =>
        (MailTestHost.Part<TextBlock>(item, "Count").Visibility, MailTestHost.Part<Border>(item, "AttentionBadge").Visibility);

    private static T InEnglish<T>(Func<T> action)
    {
        CultureInfo ui = CultureInfo.CurrentUICulture;
        CultureInfo format = CultureInfo.CurrentCulture;
        CultureInfo.CurrentUICulture = CultureInfo.CurrentCulture = CultureInfo.GetCultureInfo("en");
        try
        {
            return action();
        }
        finally
        {
            CultureInfo.CurrentUICulture = ui;
            CultureInfo.CurrentCulture = format;
        }
    }
}
