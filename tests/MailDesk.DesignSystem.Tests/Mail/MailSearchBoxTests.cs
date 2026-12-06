using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Input;
using System.Windows.Interop;
using MailDesk.DesignSystem.Interaction;
using MailDesk.DesignSystem.Mail;

namespace MailDesk.DesignSystem.Tests.Mail;

public sealed class MailSearchBoxTests
{
    [Fact]
    public void Typing_without_an_input_method_updates_the_query_and_notifies_once_per_change()
    {
        (List<string> notified, bool hasText) = WpfThread.Invoke(_ =>
        {
            var box = new MailSearchBox();
            List<string> changes = [];
            box.QueryChanged += (_, _) => changes.Add(box.Text);
            MailTestHost.Layout(box);
            TextBox input = Input(box);
            input.Text = "r";
            input.Text = "re";
            return (changes, box.HasText);
        });

        Assert.Equal(["r", "re"], notified);
        Assert.True(hasText);
    }

    [Fact]
    public void Text_composed_with_an_input_method_is_reported_only_when_the_composition_ends()
    {
        (List<string> during, List<string> after, string textDuring, string textAfter) = WpfThread.Invoke(_ =>
        {
            var box = new MailSearchBox();
            List<string> changes = [];
            box.QueryChanged += (_, _) => changes.Add(box.Text);
            MailTestHost.Layout(box);
            TextBox input = Input(box);

            input.RaiseEvent(Composition(input, "ㄨ", TextCompositionManager.PreviewTextInputStartEvent));
            input.Text = "ㄨ";
            input.Text = "王";
            List<string> whileComposing = [.. changes];
            string boxTextWhileComposing = box.Text;

            input.RaiseEvent(Composition(input, string.Empty, TextCompositionManager.PreviewTextInputEvent));
            input.RaiseEvent(Composition(input, string.Empty, TextCompositionManager.TextInputEvent));
            return (whileComposing, changes, boxTextWhileComposing, box.Text);
        });

        Assert.Empty(during);
        Assert.Equal(string.Empty, textDuring);
        Assert.Equal(["王"], after);
        Assert.Equal("王", textAfter);
    }

    [Fact]
    public void Enter_submits_the_query_but_not_while_composing()
    {
        (int whileComposing, int afterComposition) = WpfThread.Invoke(_ =>
        {
            var box = new MailSearchBox();
            int submitted = 0;
            box.QuerySubmitted += (_, _) => submitted++;
            using HwndSource source = MailTestHost.Host(box);
            TextBox input = Input(box);

            input.RaiseEvent(Composition(input, "ㄨ", TextCompositionManager.PreviewTextInputStartEvent));
            input.RaiseEvent(KeyPress(source, Key.Enter, Keyboard.PreviewKeyDownEvent));
            int during = submitted;

            input.RaiseEvent(Composition(input, string.Empty, TextCompositionManager.TextInputEvent));
            input.RaiseEvent(KeyPress(source, Key.Enter, Keyboard.PreviewKeyDownEvent));
            return (during, submitted);
        });

        Assert.Equal(0, whileComposing);
        Assert.Equal(1, afterComposition);
    }

    [Fact]
    public void Backspace_at_the_start_of_the_input_asks_to_remove_the_last_condition()
    {
        (List<string> removed, bool handled) = WpfThread.Invoke(_ =>
        {
            var box = new MailSearchBox { Conditions = Chips("From: Ming", "Has attachments") };
            List<string> requests = [];
            box.ConditionRemoveRequested += (_, e) => requests.Add(((SearchChipItem)e.Item).Label);
            using HwndSource source = MailTestHost.Host(box);
            KeyEventArgs args = KeyPress(source, Key.Back, Keyboard.PreviewKeyDownEvent);
            Input(box).RaiseEvent(args);
            return (requests, args.Handled);
        });

        Assert.Equal(["Has attachments"], removed);
        Assert.True(handled);
    }

    [Fact]
    public void Backspace_after_some_text_edits_the_text_instead()
    {
        int requests = WpfThread.Invoke(_ =>
        {
            var box = new MailSearchBox { Conditions = Chips("From: Ming"), Text = "abc" };
            int count = 0;
            box.ConditionRemoveRequested += (_, _) => count++;
            using HwndSource source = MailTestHost.Host(box);
            TextBox input = Input(box);
            input.CaretIndex = 3;
            input.RaiseEvent(KeyPress(source, Key.Back, Keyboard.PreviewKeyDownEvent));
            return count;
        });

        Assert.Equal(0, requests);
    }

    [Fact]
    public void The_close_button_of_a_condition_asks_to_remove_that_condition()
    {
        List<string> removed = WpfThread.Invoke(_ =>
        {
            var box = new MailSearchBox { Conditions = Chips("From: Ming", "Has attachments") };
            List<string> requests = [];
            box.ConditionRemoveRequested += (_, e) => requests.Add(((SearchChipItem)e.Item).Label);
            MailTestHost.Layout(box);
            Button first = MailTestHost.Descendants(box).OfType<Button>().First(button => button.Name == SearchChip.RemovePart);
            first.RaiseEvent(new RoutedEventArgs(ButtonBase.ClickEvent, first));
            return requests;
        });

        Assert.Equal(["From: Ming"], removed);
    }

    [Fact]
    public void Clear_empties_the_text_and_notifies_the_caller()
    {
        (string text, bool hasText, int notifications, string input) = WpfThread.Invoke(_ =>
        {
            var box = new MailSearchBox { Text = "report" };
            int count = 0;
            box.QueryChanged += (_, _) => count++;
            MailTestHost.Layout(box);
            box.Clear();
            return (box.Text, box.HasText, count, Input(box).Text);
        });

        Assert.Equal(string.Empty, text);
        Assert.False(hasText);
        Assert.Equal(1, notifications);
        Assert.Equal(string.Empty, input);
    }

    [Fact]
    public void The_clear_button_appears_only_with_text_and_clears_it()
    {
        (Visibility empty, Visibility withText, string after) = WpfThread.Invoke(_ =>
        {
            var box = new MailSearchBox();
            MailTestHost.Layout(box);
            var clear = MailTestHost.Part<Button>(box, "PART_Clear");
            Visibility before = clear.Visibility;
            box.Text = "report";
            Visibility shown = clear.Visibility;
            clear.RaiseEvent(new RoutedEventArgs(ButtonBase.ClickEvent, clear));
            return (before, shown, box.Text);
        });

        Assert.Equal(Visibility.Collapsed, empty);
        Assert.Equal(Visibility.Visible, withText);
        Assert.Equal(string.Empty, after);
    }

    [Fact]
    public void Text_set_by_the_caller_reaches_the_input_without_a_change_notification()
    {
        (string input, int notifications) = WpfThread.Invoke(_ =>
        {
            var box = new MailSearchBox();
            int count = 0;
            box.QueryChanged += (_, _) => count++;
            MailTestHost.Layout(box);
            box.Text = "from view model";
            return (Input(box).Text, count);
        });

        Assert.Equal("from view model", input);
        Assert.Equal(0, notifications);
    }

    [Fact]
    public void The_describe_button_appears_only_with_a_label_and_asks_the_caller_to_describe()
    {
        (Visibility without, Visibility with, string name, int requests) = WpfThread.Invoke(_ =>
        {
            var box = new MailSearchBox();
            int count = 0;
            box.DescribeRequested += (_, _) => count++;
            MailTestHost.Layout(box);
            var describe = MailTestHost.Part<Button>(box, "PART_Describe");
            Visibility hidden = describe.Visibility;
            box.DescribeLabel = "Search by description";
            describe.RaiseEvent(new RoutedEventArgs(ButtonBase.ClickEvent, describe));
            return (hidden, describe.Visibility, AutomationProperties.GetName(describe), count);
        });

        Assert.Equal(Visibility.Collapsed, without);
        Assert.Equal(Visibility.Visible, with);
        Assert.Equal("Search by description", name);
        Assert.Equal(1, requests);
    }

    [Fact]
    public void An_unavailable_describe_button_explains_why_and_still_asks_the_caller()
    {
        (bool unavailable, string help, bool enabled, int requests, bool cleared) = WpfThread.Invoke(_ =>
        {
            var box = new MailSearchBox { DescribeLabel = "Search by description", DescribeUnavailableReason = "AI is not set up" };
            int count = 0;
            box.DescribeRequested += (_, _) => count++;
            MailTestHost.Layout(box);
            var describe = MailTestHost.Part<Button>(box, "PART_Describe");
            describe.RaiseEvent(new RoutedEventArgs(ButtonBase.ClickEvent, describe));
            bool marked = Availability.GetIsUnavailable(describe);
            string reason = AutomationProperties.GetHelpText(describe);
            box.DescribeUnavailableReason = null;
            return (marked, reason, describe.IsEnabled, count, !Availability.GetIsUnavailable(describe));
        });

        Assert.True(unavailable);
        Assert.Equal("AI is not set up", help);
        Assert.True(enabled);
        Assert.Equal(1, requests);
        Assert.True(cleared);
    }

    private static TextBox Input(MailSearchBox box) => MailTestHost.Part<TextBox>(box, "PART_Input");

    private static SearchChipItem[] Chips(params string[] labels) => [.. labels.Select(label => new SearchChipItem { Label = label })];

    private static TextCompositionEventArgs Composition(IInputElement target, string text, RoutedEvent routedEvent) =>
        new(InputManager.Current.PrimaryKeyboardDevice, new TextComposition(InputManager.Current, target, text)) { RoutedEvent = routedEvent };

    private static KeyEventArgs KeyPress(PresentationSource source, Key key, RoutedEvent routedEvent) =>
        new(Keyboard.PrimaryDevice, source, 0, key) { RoutedEvent = routedEvent };
}
