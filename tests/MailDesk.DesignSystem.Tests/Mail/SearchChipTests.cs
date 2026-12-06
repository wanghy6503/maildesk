using System.Globalization;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Automation.Peers;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Data;
using System.Windows.Documents;
using System.Windows.Input;
using System.Windows.Interop;
using MailDesk.DesignSystem.Mail;

namespace MailDesk.DesignSystem.Tests.Mail;

/// <summary>
/// 搜尋欄的範圍與條件 chip（顯示的時機、移除、不能移除與無效的樣式、輔助名稱與角色）、建議清單的鍵盤操作，
/// 以及主旨與摘要中符合文字的標示。
/// </summary>
public sealed class SearchChipTests
{
    [Fact]
    public void Scope_chips_show_only_while_the_box_has_focus_text_or_conditions()
    {
        (bool idle, bool withText, bool withConditions) = WpfThread.Invoke(_ =>
        {
            var box = new MailSearchBox { Scopes = Chips("Inbox") };
            MailTestHost.Layout(box);
            bool none = Visible(box, "ScopeChips");
            box.Text = "report";
            MailTestHost.Relayout(box);
            bool text = Visible(box, "ScopeChips");
            box.Text = string.Empty;
            box.Conditions = Chips("Unread");
            MailTestHost.Relayout(box);
            return (none, text, Visible(box, "ScopeChips"));
        });

        Assert.False(idle);
        Assert.True(withText);
        Assert.True(withConditions);
    }

    [Fact]
    public void The_close_button_of_a_scope_chip_asks_to_remove_that_scope()
    {
        (List<string> scopes, int conditions) = WpfThread.Invoke(_ =>
        {
            SearchChipItem[] items = Chips("Inbox", "Work");
            var box = new MailSearchBox { Scopes = items, Text = "x" };
            List<string> removed = [];
            int conditionRequests = 0;
            box.ScopeRemoveRequested += (_, e) => removed.Add(((SearchChipItem)e.Item).Label);
            box.ConditionRemoveRequested += (_, _) => conditionRequests++;
            MailTestHost.Layout(box);
            Button second = MailTestHost.Descendants(box).OfType<Button>().Where(button => button.Name == SearchChip.RemovePart).ElementAt(1);
            second.RaiseEvent(new RoutedEventArgs(ButtonBase.ClickEvent, second));
            return (removed, conditionRequests);
        });

        Assert.Equal(["Work"], scopes);
        Assert.Equal(0, conditions);
    }

    [Fact]
    public void A_chip_that_cannot_be_removed_has_no_close_button_and_backspace_leaves_it()
    {
        (Visibility close, int requests) = WpfThread.Invoke(_ =>
        {
            var box = new MailSearchBox { Conditions = new[] { new SearchChipItem { Label = "All mail", IsRemovable = false } } };
            int count = 0;
            box.ConditionRemoveRequested += (_, _) => count++;
            using HwndSource source = MailTestHost.Host(box);
            Button button = MailTestHost.Descendants(box).OfType<Button>().First(b => b.Name == SearchChip.RemovePart);
            MailTestHost.Part<TextBox>(box, "PART_Input").RaiseEvent(KeyPress(source, Key.Back));
            return (button.Visibility, count);
        });

        Assert.Equal(Visibility.Collapsed, close);
        Assert.Equal(0, requests);
    }

    [Fact]
    public void Chips_are_groups_named_by_their_text_and_problem_and_their_close_button_names_the_chip()
    {
        (AutomationControlType type, string name, string remove, string fallback, bool problem) = WpfThread.Invoke(_ =>
        {
            var box = new MailSearchBox
            {
                Conditions = new[]
                {
                    new SearchChipItem { Label = "after:2026-13-01", Problem = "Not a date", RemoveName = "Remove after:2026-13-01" },
                    new SearchChipItem { Label = "Unread" },
                },
            };
            MailTestHost.Layout(box);
            SearchChip[] chips = [.. MailTestHost.Descendants(box).OfType<SearchChip>()];
            AutomationPeer peer = UIElementAutomationPeer.CreatePeerForElement(chips[0]);
            Button invalidClose = MailTestHost.Part<Button>(chips[0], SearchChip.RemovePart);
            Button plainClose = MailTestHost.Part<Button>(chips[1], SearchChip.RemovePart);
            return (peer.GetAutomationControlType(), peer.GetName(), AutomationProperties.GetName(invalidClose), AutomationProperties.GetName(plainClose), chips[0].HasProblem);
        });

        Assert.Equal(AutomationControlType.Group, type);
        Assert.StartsWith("after:2026-13-01", name, StringComparison.Ordinal);
        Assert.EndsWith("Not a date", name, StringComparison.Ordinal);
        Assert.Equal("Remove after:2026-13-01", remove);
        Assert.Equal(MailStrings.Remove, fallback);
        Assert.True(problem);
    }

    [Fact]
    public void The_input_explains_the_scope_and_the_suggestions_are_a_named_list()
    {
        (string help, string listName, AutomationControlType listType) = WpfThread.Invoke(_ =>
        {
            var box = new MailSearchBox { Scopes = Chips("Inbox", "Work") };
            MailTestHost.Layout(box);
            ListBox list = MailTestHost.Part<ListBox>(box, "PART_Suggestions");
            return (
                AutomationProperties.GetHelpText(MailTestHost.Part<TextBox>(box, "PART_Input")),
                AutomationProperties.GetName(list),
                UIElementAutomationPeer.CreatePeerForElement(list).GetAutomationControlType());
        });

        Assert.Equal(MailStrings.Format("SearchScope", MailStrings.Join(["Inbox", "Work"])), help);
        Assert.Equal(MailStrings.SearchSuggestions, listName);
        Assert.Equal(AutomationControlType.List, listType);
    }

    [Fact]
    public void Up_and_down_move_through_the_suggestions_and_enter_chooses_the_selected_one()
    {
        (List<int> selections, object? chosen, int submitted, bool listTookFocus) = WpfThread.Invoke(_ =>
        {
            var box = new MailSearchBox { Suggestions = new[] { "from:", "to:", "subject:" } };
            object? picked = null;
            int submits = 0;
            box.SuggestionChosen += (_, e) => picked = e.Item;
            box.QuerySubmitted += (_, _) => submits++;
            using HwndSource source = MailTestHost.Host(box);
            KeepPopupClosed(box);
            box.IsSuggestionListOpen = true;
            TextBox input = MailTestHost.Part<TextBox>(box, "PART_Input");
            ListBox list = MailTestHost.Part<ListBox>(box, "PART_Suggestions");
            List<int> indices = [];
            foreach (Key key in new[] { Key.Down, Key.Down, Key.Up, Key.Up, Key.Up })
            {
                input.RaiseEvent(KeyPress(source, key));
                indices.Add(list.SelectedIndex);
            }

            bool listTookFocus = list.IsKeyboardFocusWithin;
            input.RaiseEvent(KeyPress(source, Key.Enter));
            return (indices, picked, submits, listTookFocus);
        });

        Assert.Equal([0, 1, 0, 2, 1], selections);
        Assert.Equal("to:", chosen);
        Assert.Equal(0, submitted);
        Assert.False(listTookFocus);
    }

    [Fact]
    public void Enter_without_a_selected_suggestion_submits_and_new_suggestions_clear_the_selection()
    {
        (int submitted, int selectedAfterRefresh) = WpfThread.Invoke(_ =>
        {
            var box = new MailSearchBox { Suggestions = new[] { "from:", "to:" } };
            int submits = 0;
            box.QuerySubmitted += (_, _) => submits++;
            using HwndSource source = MailTestHost.Host(box);
            KeepPopupClosed(box);
            box.IsSuggestionListOpen = true;
            TextBox input = MailTestHost.Part<TextBox>(box, "PART_Input");
            ListBox list = MailTestHost.Part<ListBox>(box, "PART_Suggestions");
            input.RaiseEvent(KeyPress(source, Key.Down));
            box.Suggestions = new[] { "subject:" };
            int selected = list.SelectedIndex;
            input.RaiseEvent(KeyPress(source, Key.Enter));
            return (submits, selected);
        });

        Assert.Equal(1, submitted);
        Assert.Equal(-1, selectedAfterRefresh);
    }

    [Fact]
    public void Text_set_by_the_caller_leaves_the_caret_at_the_end_so_typing_continues_after_it()
    {
        int caret = WpfThread.Invoke(_ =>
        {
            var box = new MailSearchBox();
            MailTestHost.Layout(box);
            box.Text = "季報 from:";
            return MailTestHost.Part<TextBox>(box, "PART_Input").CaretIndex;
        });

        Assert.Equal("季報 from:".Length, caret);
    }

    [Fact]
    public void The_box_reports_while_an_input_method_is_composing()
    {
        (bool during, bool after) = WpfThread.Invoke(_ =>
        {
            var box = new MailSearchBox();
            MailTestHost.Layout(box);
            TextBox input = MailTestHost.Part<TextBox>(box, "PART_Input");
            input.RaiseEvent(Composition(input, "ㄨ", TextCompositionManager.PreviewTextInputStartEvent));
            bool composing = box.IsComposing;
            input.RaiseEvent(Composition(input, string.Empty, TextCompositionManager.TextInputEvent));
            return (composing, box.IsComposing);
        });

        Assert.True(during);
        Assert.False(after);
    }

    [Theory]
    [InlineData("ＲＥＰＯＲＴ and report", "report", "0:6,11:6")]
    [InlineData("季度報表與報表", "報表", "2:2,5:2")]
    [InlineData("Quarterly reports", "port,report", "10:6")]
    [InlineData("abc", " ", "")]
    [InlineData("", "a", "")]
    public void Matches_ignore_width_and_case_and_overlapping_matches_merge(string text, string terms, string expected)
    {
        IReadOnlyList<(int Start, int Length)> matches = TextHighlight.FindMatches(text, terms.Split(','));

        Assert.Equal(expected, string.Join(",", matches.Select(m => string.Create(CultureInfo.InvariantCulture, $"{m.Start}:{m.Length}"))));
    }

    [Fact]
    public void A_mail_row_marks_matching_text_in_its_subject_and_preview_only_while_there_are_terms()
    {
        (string[] marked, int plainRuns, string subject) = WpfThread.Invoke(_ =>
        {
            var row = new MailRow { Sender = "Ming", Subject = "Q3 季報 Report", Preview = "Please see the report", HighlightTerms = ["report"] };
            MailTestHost.Layout(row, 380);
            TextBlock subjectText = MailTestHost.Part<TextBlock>(row, "SubjectText");
            TextBlock previewText = MailTestHost.Part<TextBlock>(row, "PreviewText");
            string[] bold = [.. subjectText.Inlines.Concat(previewText.Inlines).OfType<Run>().Where(run => run.FontWeight == FontWeights.SemiBold).Select(run => run.Text)];

            row.HighlightTerms = null;
            MailTestHost.Relayout(row);
            return (bold, subjectText.Inlines.Count, new TextRange(subjectText.ContentStart, subjectText.ContentEnd).Text);
        });

        Assert.Equal(["Report", "report"], marked);
        Assert.Equal(1, plainRuns);
        Assert.Equal("Q3 季報 Report", subject);
    }

    [Fact]
    public void A_mail_row_without_a_subject_still_says_so_when_highlighting()
    {
        string subject = WpfThread.Invoke(_ =>
        {
            var row = new MailRow { Sender = "Ming", HighlightTerms = ["report"] };
            MailTestHost.Layout(row, 380);
            TextBlock subjectText = MailTestHost.Part<TextBlock>(row, "SubjectText");
            return new TextRange(subjectText.ContentStart, subjectText.ContentEnd).Text;
        });

        Assert.Equal(MailStrings.NoSubject, subject);
    }

    private static SearchChipItem[] Chips(params string[] labels) => [.. labels.Select(label => new SearchChipItem { Label = label })];

    private static bool Visible(MailSearchBox box, string part) => MailTestHost.Part<FrameworkElement>(box, part).Visibility == Visibility.Visible;

    /// <summary>建議清單的彈出層不跟著開啟：測試不在使用者的桌面上開出視窗，只檢查清單的選取與事件。</summary>
    private static void KeepPopupClosed(MailSearchBox box) => BindingOperations.ClearBinding(MailTestHost.Part<Popup>(box, "Popup"), Popup.IsOpenProperty);

    private static KeyEventArgs KeyPress(PresentationSource source, Key key) =>
        new(Keyboard.PrimaryDevice, source, 0, key) { RoutedEvent = Keyboard.PreviewKeyDownEvent };

    private static TextCompositionEventArgs Composition(IInputElement target, string text, RoutedEvent routedEvent) =>
        new(InputManager.Current.PrimaryKeyboardDevice, new TextComposition(InputManager.Current, target, text)) { RoutedEvent = routedEvent };
}
