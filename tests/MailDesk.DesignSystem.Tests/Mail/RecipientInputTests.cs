using System.Collections.ObjectModel;
using System.Globalization;
using System.Windows;
using System.Windows.Automation.Peers;
using System.Windows.Automation.Provider;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Input;
using System.Windows.Interop;
using System.Windows.Threading;
using MailDesk.DesignSystem.Mail;

namespace MailDesk.DesignSystem.Tests.Mail;

public sealed class RecipientInputTests
{
    [Fact]
    public void A_chip_is_a_list_item_named_with_its_name_and_address_that_can_be_invoked_to_edit()
    {
        (AutomationControlType type, string name, int edits) = WpfThread.Invoke(_ => InEnglish(() =>
        {
            RecipientChip chip = MailTestHost.Layout(new RecipientChip { DisplayName = "Wang Ming", Address = "ming@example.com" });
            int count = 0;
            chip.EditRequested += (_, _) => count++;
            AutomationPeer peer = UIElementAutomationPeer.CreatePeerForElement(chip);
            ((IInvokeProvider)peer.GetPattern(PatternInterface.Invoke)).Invoke();
            return (peer.GetAutomationControlType(), peer.GetName(), count);
        }));

        Assert.Equal(AutomationControlType.ListItem, type);
        Assert.Equal("Wang Ming, ming@example.com", name);
        Assert.Equal(1, edits);
    }

    [Fact]
    public void A_chip_exposes_a_remove_button_that_assistive_technology_can_invoke()
    {
        (string? buttonName, int removals) = WpfThread.Invoke(_ => InEnglish(() =>
        {
            RecipientChip chip = MailTestHost.Layout(new RecipientChip { DisplayName = "Wang Ming", Address = "ming@example.com" });
            int count = 0;
            chip.RemoveRequested += (_, _) => count++;
            AutomationPeer remove = UIElementAutomationPeer.CreatePeerForElement(chip).GetChildren()
                .Single(child => child.GetAutomationId() == "RemoveRecipient");
            ((IInvokeProvider)remove.GetPattern(PatternInterface.Invoke)).Invoke();
            Pump();
            return (remove.GetName(), count);
        }));

        Assert.Equal("Remove", buttonName);
        Assert.Equal(1, removals);
    }

    [Fact]
    public void Double_clicking_a_chip_asks_to_edit_it()
    {
        int edits = WpfThread.Invoke(_ =>
        {
            RecipientChip chip = MailTestHost.Layout(new RecipientChip { Address = "ming@example.com" });
            int count = 0;
            chip.EditRequested += (_, _) => count++;
            chip.RaiseEvent(new MouseButtonEventArgs(Mouse.PrimaryDevice, 0, MouseButton.Left) { RoutedEvent = Control.MouseDoubleClickEvent });
            return count;
        });

        Assert.Equal(1, edits);
    }

    [Theory]
    [InlineData(RecipientProblem.Invalid, "ming@example, Invalid address")]
    [InlineData(RecipientProblem.Unsupported, "ming@example, International address not supported")]
    public void A_problem_chip_shows_an_icon_and_a_spoken_reason_not_only_a_color(RecipientProblem problem, string expectedName)
    {
        (Visibility icon, Visibility normalIcon, string name) = WpfThread.Invoke(_ => InEnglish(() =>
        {
            RecipientChip chip = MailTestHost.Layout(new RecipientChip { Address = "ming@example", Problem = problem });
            RecipientChip normal = MailTestHost.Layout(new RecipientChip { Address = "ming@example.com" });
            return (
                MailTestHost.Part<FrameworkElement>(chip, "ProblemIcon").Visibility,
                MailTestHost.Part<FrameworkElement>(normal, "ProblemIcon").Visibility,
                UIElementAutomationPeer.CreatePeerForElement(chip).GetName());
        }));

        Assert.Equal(Visibility.Visible, icon);
        Assert.Equal(Visibility.Collapsed, normalIcon);
        Assert.Equal(expectedName, name);
    }

    [Fact]
    public void The_field_reads_its_label_and_the_number_of_addresses_and_follows_changes()
    {
        (string empty, string one, string many, string input, AutomationControlType type) = WpfThread.Invoke(_ => InEnglish(() =>
        {
            var items = new ObservableCollection<Sample>();
            RecipientInput field = MailTestHost.Layout(new RecipientInput { Label = "To", ItemsSource = items });
            string none = UIElementAutomationPeer.CreatePeerForElement(field).GetName();
            items.Add(new Sample("Wang Ming", "ming@example.com"));
            string single = field.AccessibleName;
            items.Add(new Sample(null, "amy@example.com"));
            AutomationPeer peer = UIElementAutomationPeer.CreatePeerForElement(field);
            TextBox box = Input(field);
            return (none, single, peer.GetName(), UIElementAutomationPeer.CreatePeerForElement(box).GetName(), peer.GetAutomationControlType());
        }));

        Assert.Equal("To, no addresses", empty);
        Assert.Equal("To, 1 address", one);
        Assert.Equal("To, 2 addresses", many);
        Assert.Equal("To, 2 addresses", input);
        Assert.Equal(AutomationControlType.Group, type);
    }

    [Fact]
    public void The_text_input_is_an_editable_text_box_in_the_automation_tree_so_assistive_tools_can_type_an_address()
    {
        (AutomationControlType type, string text, int chips) = WpfThread.Invoke(_ =>
        {
            var items = new ObservableCollection<Sample> { new("Wang Ming", "ming@example.com") };
            RecipientInput field = MailTestHost.Layout(new RecipientInput { Label = "To", ItemsSource = items }, 600);
            List<AutomationPeer> peers = [];
            Collect(UIElementAutomationPeer.CreatePeerForElement(field), peers);
            AutomationPeer edit = peers.Single(peer => peer.GetAutomationId() == "RecipientInput");
            ((IValueProvider)edit.GetPattern(PatternInterface.Value)).SetValue("amy@example.com");
            return (edit.GetAutomationControlType(), field.Text, peers.Count(peer => peer.GetClassName() == nameof(RecipientChip)));
        });

        Assert.Equal(AutomationControlType.Edit, type);
        Assert.Equal("amy@example.com", text);
        Assert.Equal(1, chips);
    }

    private static void Collect(AutomationPeer peer, List<AutomationPeer> peers)
    {
        foreach (AutomationPeer child in peer.GetChildren() ?? [])
        {
            peers.Add(child);
            Collect(child, peers);
        }
    }
    [Fact]
    public void Chips_come_from_the_items_and_the_text_input_follows_them()
    {
        (string[] shown, bool selected, RecipientProblem problem, bool inputIsLast, object? item) = WpfThread.Invoke(_ =>
        {
            Sample first = new("Wang Ming", "ming@example.com") { IsSelected = true };
            Sample second = new(null, "bad") { Problem = RecipientProblem.Invalid };
            RecipientInput field = MailTestHost.Layout(new RecipientInput { Label = "To", ItemsSource = new[] { first, second } }, 600);
            RecipientChip[] chips = [.. MailTestHost.Descendants(field).OfType<RecipientChip>()];
            Panel panel = MailTestHost.Descendants(field).OfType<RecipientWrapPanel>().Single();
            TextBlock text = MailTestHost.Descendants(chips[1]).OfType<TextBlock>().First(block => block.Text == "bad");
            return (
                chips.Select(chip => chip.ShownText).ToArray(),
                chips[0].IsSelected,
                chips[1].Problem,
                panel.Children[^1] is TextBox,
                field.ItemFromElement(text));
        });

        Assert.Equal(["Wang Ming", "bad"], shown);
        Assert.True(selected);
        Assert.Equal(RecipientProblem.Invalid, problem);
        Assert.True(inputIsLast);
        Assert.Equal(new Sample(null, "bad") { Problem = RecipientProblem.Invalid }, item);
    }

    [Fact]
    public void Typing_updates_the_text_but_composed_text_only_when_the_composition_ends()
    {
        (List<string> during, string after, bool composingDuring, bool composingAfter) = WpfThread.Invoke(_ =>
        {
            RecipientInput field = MailTestHost.Layout(new RecipientInput());
            List<string> changes = [];
            var descriptor = System.ComponentModel.DependencyPropertyDescriptor.FromProperty(RecipientInput.TextProperty, typeof(RecipientInput));
            descriptor.AddValueChanged(field, (_, _) => changes.Add(field.Text));
            TextBox box = Input(field);

            box.Text = "m";
            box.RaiseEvent(Composition(box, "ㄨ", TextCompositionManager.PreviewTextInputStartEvent));
            box.Text = "mㄨ";
            box.Text = "m王";
            List<string> whileComposing = [.. changes];
            bool composing = field.IsComposing;

            box.RaiseEvent(Composition(box, string.Empty, TextCompositionManager.TextInputEvent));
            return (whileComposing, field.Text, composing, field.IsComposing);
        });

        Assert.Equal(["m"], during);
        Assert.Equal("m王", after);
        Assert.True(composingDuring);
        Assert.False(composingAfter);
    }

    [Fact]
    public void Keys_are_reported_with_the_caret_position_but_not_while_composing()
    {
        (List<(Key, bool, bool)> keys, bool handled) = WpfThread.Invoke(_ =>
        {
            var field = new RecipientInput();
            List<(Key, bool, bool)> reported = [];
            field.InputKeyDown += (_, e) =>
            {
                reported.Add((e.Key, e.IsCaretAtStart, e.IsInputFocused));
                e.Handled = e.Key == Key.Back;
            };
            using HwndSource source = MailTestHost.Host(field);
            TextBox box = Input(field);

            box.RaiseEvent(Composition(box, "ㄨ", TextCompositionManager.PreviewTextInputStartEvent));
            box.RaiseEvent(KeyPress(source, Key.Enter));
            box.RaiseEvent(Composition(box, string.Empty, TextCompositionManager.TextInputEvent));

            box.RaiseEvent(KeyPress(source, Key.ImeProcessed));
            KeyEventArgs back = KeyPress(source, Key.Back);
            box.RaiseEvent(back);
            box.Text = "ab";
            box.CaretIndex = 2;
            box.RaiseEvent(KeyPress(source, Key.Left));
            return (reported, back.Handled);
        });

        Assert.Equal([(Key.Back, false, false), (Key.Left, false, false)], keys);
        Assert.True(handled);
    }

    [Fact]
    public void Text_set_by_the_caller_reaches_the_input_with_the_caret_at_the_end()
    {
        (string text, int caret) = WpfThread.Invoke(_ =>
        {
            RecipientInput field = MailTestHost.Layout(new RecipientInput());
            field.Text = "\"Wang Ming\" <ming@example.com>";
            TextBox box = Input(field);
            return (box.Text, box.CaretIndex);
        });

        Assert.Equal("\"Wang Ming\" <ming@example.com>", text);
        Assert.Equal(text.Length, caret);
    }

    [Fact]
    public void A_handled_paste_is_not_inserted_by_the_text_input()
    {
        (string? pasted, bool cancelled, bool passedThrough) = WpfThread.Invoke(_ =>
        {
            RecipientInput field = MailTestHost.Layout(new RecipientInput());
            string? seen = null;
            field.Pasting += (_, e) =>
            {
                seen = e.Data.GetData(DataFormats.UnicodeText) as string;
                e.Handled = seen?.Contains(',', StringComparison.Ordinal) == true;
            };
            TextBox box = Input(field);

            var handledPaste = new DataObjectPastingEventArgs(new DataObject(DataFormats.UnicodeText, "a@example.com, b@example.com"), isDragDrop: false, DataFormats.UnicodeText);
            box.RaiseEvent(handledPaste);
            var plainPaste = new DataObjectPastingEventArgs(new DataObject(DataFormats.UnicodeText, "Wang"), isDragDrop: false, DataFormats.UnicodeText);
            box.RaiseEvent(plainPaste);
            return (seen, handledPaste.CommandCancelled, !plainPaste.CommandCancelled);
        });

        Assert.Equal("Wang", pasted);
        Assert.True(cancelled);
        Assert.True(passedThrough);
    }

    [Fact]
    public void Text_rewritten_by_the_caller_while_committing_replaces_the_input()
    {
        string input = WpfThread.Invoke(_ =>
        {
            RecipientInput field = MailTestHost.Layout(new RecipientInput());
            var descriptor = System.ComponentModel.DependencyPropertyDescriptor.FromProperty(RecipientInput.TextProperty, typeof(RecipientInput));
            descriptor.AddValueChanged(field, (_, _) =>
            {
                if (field.Text.EndsWith(',', StringComparison.Ordinal))
                {
                    field.Text = string.Empty;
                }
            });
            TextBox box = Input(field);
            box.Text = "a@example.com,";
            return box.Text;
        });

        Assert.Equal(string.Empty, input);
    }

    [Fact]
    public void A_bound_source_that_rewrites_the_text_while_it_is_set_wins()
    {
        (string input, string source) = WpfThread.Invoke(_ =>
        {
            var model = new RewritingSource();
            RecipientInput field = MailTestHost.Layout(new RecipientInput());
            field.SetBinding(RecipientInput.TextProperty, new System.Windows.Data.Binding(nameof(RewritingSource.Value)) { Source = model, Mode = System.Windows.Data.BindingMode.TwoWay });
            TextBox box = Input(field);
            box.Text = "a@example.com, b";
            return (box.Text, model.Value);
        });

        Assert.Equal("b", input);
        Assert.Equal("b", source);
    }

    [Fact]
    public void The_wrap_panel_wraps_chips_and_stretches_the_last_child_over_the_rest_of_its_line()
    {
        Rect[] bounds = WpfThread.Invoke(_ =>
        {
            var panel = new RecipientWrapPanel();
            panel.Children.Add(new Border { Width = 120, Height = 20 });
            panel.Children.Add(new Border { Width = 120, Height = 24 });
            panel.Children.Add(new Border { Width = 120, Height = 20 });
            panel.Children.Add(new Border { MinWidth = 100, Height = 20 });
            panel.Measure(new Size(300, double.PositiveInfinity));
            panel.Arrange(new Rect(0, 0, 300, panel.DesiredSize.Height));
            return panel.Children.Cast<FrameworkElement>().Select(child => LayoutInformation.GetLayoutSlot(child)).ToArray();
        });

        Assert.Equal(new Rect(0, 2, 120, 20), bounds[0]);
        Assert.Equal(new Rect(120, 0, 120, 24), bounds[1]);
        Assert.Equal(new Rect(0, 24, 120, 20), bounds[2]);
        Assert.Equal(new Rect(120, 24, 180, 20), bounds[3]);
    }

    [Fact]
    public void The_last_child_moves_to_a_new_line_when_less_than_its_minimum_width_is_left()
    {
        Rect last = WpfThread.Invoke(_ =>
        {
            var panel = new RecipientWrapPanel();
            panel.Children.Add(new Border { Width = 250, Height = 20 });
            panel.Children.Add(new Border { MinWidth = 100, Height = 20 });
            panel.Measure(new Size(300, double.PositiveInfinity));
            panel.Arrange(new Rect(0, 0, 300, panel.DesiredSize.Height));
            return LayoutInformation.GetLayoutSlot((FrameworkElement)panel.Children[1]);
        });

        Assert.Equal(new Rect(0, 20, 300, 20), last);
    }

    [Fact]
    public void With_a_hanging_indent_wrapped_lines_start_after_the_label()
    {
        Rect[] bounds = WpfThread.Invoke(_ =>
        {
            var panel = new RecipientWrapPanel { HangingIndent = true };
            panel.Children.Add(new Border { Width = 50, Height = 20 });
            panel.Children.Add(new Border { Width = 200, Height = 20 });
            panel.Children.Add(new Border { Width = 200, Height = 20 });
            panel.Children.Add(new Border { MinWidth = 100, Height = 20 });
            panel.Measure(new Size(300, double.PositiveInfinity));
            panel.Arrange(new Rect(0, 0, 300, panel.DesiredSize.Height));
            return panel.Children.Cast<FrameworkElement>().Select(child => LayoutInformation.GetLayoutSlot(child)).ToArray();
        });

        Assert.Equal(new Rect(50, 0, 200, 20), bounds[1]);
        Assert.Equal(new Rect(50, 20, 200, 20), bounds[2]);
        Assert.Equal(new Rect(50, 40, 250, 20), bounds[3]);
    }

    private static TextBox Input(RecipientInput field) => MailTestHost.Descendants(field).OfType<TextBox>().Single();

    private static TextCompositionEventArgs Composition(IInputElement target, string text, RoutedEvent routedEvent) =>
        new(InputManager.Current.PrimaryKeyboardDevice, new TextComposition(InputManager.Current, target, text)) { RoutedEvent = routedEvent };

    private static KeyEventArgs KeyPress(PresentationSource source, Key key) =>
        new(Keyboard.PrimaryDevice, source, 0, key) { RoutedEvent = Keyboard.PreviewKeyDownEvent };

    /// <summary>讓排入佇列的工作（例如輔助技術叫用按鈕後的點擊）執行完。</summary>
    private static void Pump()
    {
        var frame = new DispatcherFrame();
        Dispatcher.CurrentDispatcher.BeginInvoke(DispatcherPriority.Background, () => frame.Continue = false);
        Dispatcher.PushFrame(frame);
    }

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

    /// <summary>像收件者欄位的檢視模型一樣，在設定文字時把分隔字元之前的部分取走、只留下剩下的文字。</summary>
    private sealed class RewritingSource : System.ComponentModel.INotifyPropertyChanged
    {
        private string _value = string.Empty;

        public event System.ComponentModel.PropertyChangedEventHandler? PropertyChanged;

        public string Value
        {
            get => _value;
            set
            {
                _value = value;
                PropertyChanged?.Invoke(this, new(nameof(Value)));
                int comma = value.LastIndexOf(',');
                if (comma >= 0)
                {
                    _value = value[(comma + 1)..].TrimStart();
                    PropertyChanged?.Invoke(this, new(nameof(Value)));
                }
            }
        }
    }

    private sealed record Sample(string? DisplayName, string Address)
    {
        public bool IsSelected { get; init; }

        public RecipientProblem Problem { get; init; }
    }
}
