using System.Globalization;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Automation.Peers;
using System.Windows.Input;
using System.Windows.Media;
using MailDesk.DesignSystem.Controls;
using WpfButton = System.Windows.Controls.Button;

namespace MailDesk.DesignSystem.Tests.Controls;

/// <summary>可以移除項目的文字清單：Delete 鍵移除選取的項目並選取接替的項目、移除按鈕的命令，以及輔助技術看到的名稱。</summary>
public sealed class TermListTests
{
    [Fact]
    public void Delete_asks_to_remove_the_selected_item_and_selects_the_item_that_takes_its_place()
    {
        (bool handled, List<object?> removed, string?[] items, object? selected) = WpfThread.Invoke(_ =>
        {
            (TermList list, List<object?> requests) = Create("张三", "青嶼科技", "MailDesk");
            list.SelectedIndex = 1;
            bool wasHandled = FakeSource.Press(list, Key.Delete);
            return (wasHandled, requests, Items(list), list.SelectedItem);
        });

        Assert.True(handled);
        Assert.Equal(["青嶼科技"], removed);
        Assert.Equal(["张三", "MailDesk"], items);
        Assert.Equal("MailDesk", selected);
    }

    [Fact]
    public void Deleting_the_last_item_selects_the_new_last_item()
    {
        (string?[] items, object? selected) = WpfThread.Invoke(_ =>
        {
            TermList list = Create("张三", "青嶼科技", "MailDesk").List;
            list.SelectedIndex = 2;
            FakeSource.Press(list, Key.Delete);
            return (Items(list), list.SelectedItem);
        });

        Assert.Equal(["张三", "青嶼科技"], items);
        Assert.Equal("青嶼科技", selected);
    }

    [Fact]
    public void Deleting_the_only_item_leaves_an_empty_list_without_a_selection()
    {
        (int count, int selected) = WpfThread.Invoke(_ =>
        {
            TermList list = Create("张三").List;
            list.SelectedIndex = 0;
            FakeSource.Press(list, Key.Delete);
            return (list.Items.Count, list.SelectedIndex);
        });

        Assert.Equal(0, count);
        Assert.Equal(-1, selected);
    }

    [Fact]
    public void Delete_does_nothing_without_a_selection_or_when_the_command_cannot_run()
    {
        (bool withoutSelection, bool refused, int requests) = WpfThread.Invoke(_ =>
        {
            (TermList list, List<object?> removed) = Create("张三", "李四");
            bool first = FakeSource.Press(list, Key.Delete);

            list.SelectedIndex = 0;
            list.RemoveCommand = new RemoveCommand(_ => { }, canRemove: false);
            bool second = FakeSource.Press(list, Key.Delete);
            return (first, second, removed.Count);
        });

        Assert.False(withoutSelection);
        Assert.False(refused);
        Assert.Equal(0, requests);
    }

    [Fact]
    public void Each_remove_button_asks_to_remove_its_own_item()
    {
        List<object?> removed = WpfThread.Invoke(_ =>
        {
            (TermList list, List<object?> requests) = Create("张三", "青嶼科技", "MailDesk");
            Layout.Host(list);
            WpfButton button = RemoveButtons(list)[1];
            button.Command.Execute(button.CommandParameter);
            return requests;
        });

        Assert.Equal(["青嶼科技"], removed);
    }

    [Fact]
    public void Assistive_technology_sees_each_item_by_its_text_and_a_named_remove_button_that_is_not_a_tab_stop()
    {
        (List<string> items, List<(string Name, string? ToolTip, bool TabStop, bool Focusable)> buttons) = WpfThread.Invoke(_ =>
        {
            CultureInfo original = CultureInfo.CurrentUICulture;
            CultureInfo.CurrentUICulture = CultureInfo.GetCultureInfo("en");
            try
            {
                TermList list = Create("张三", "MailDesk").List;
                AutomationProperties.SetName(list, "Protected terms");
                Layout.Host(list);
                AutomationPeer peer = UIElementAutomationPeer.CreatePeerForElement(list);
                List<string> names = [.. peer.GetChildren().Select(child => child.GetName())];
                List<(string, string?, bool, bool)> removeButtons = [.. RemoveButtons(list).Select(button =>
                    (AutomationProperties.GetName(button), button.ToolTip as string, button.IsTabStop, button.Focusable))];
                return (names, removeButtons);
            }
            finally
            {
                CultureInfo.CurrentUICulture = original;
            }
        });

        Assert.Equal(["张三", "MailDesk"], items);
        Assert.Equal(
            [("Remove 张三", "Remove 张三", false, false), ("Remove MailDesk", "Remove MailDesk", false, false)],
            buttons);
    }

    /// <summary>以新的陣列取代項目來源來移除，與呈現模型的做法相同。</summary>
    private static (TermList List, List<object?> Removed) Create(params string[] terms)
    {
        var removed = new List<object?>();
        var list = new TermList { ItemsSource = terms, Width = 320, Height = 240 };
        list.RemoveCommand = new RemoveCommand(item =>
        {
            removed.Add(item);
            list.ItemsSource = list.Items.Cast<string>().Where(term => !Equals(term, item)).ToArray();
        });
        return (list, removed);
    }

    private static string?[] Items(TermList list) => [.. list.Items.Cast<string>()];

    private static List<WpfButton> RemoveButtons(DependencyObject root)
    {
        var found = new List<WpfButton>();
        for (int i = 0; i < VisualTreeHelper.GetChildrenCount(root); i++)
        {
            DependencyObject child = VisualTreeHelper.GetChild(root, i);
            if (child is WpfButton { } button && AutomationProperties.GetAutomationId(button) == "RemoveItem")
            {
                found.Add(button);
            }

            found.AddRange(RemoveButtons(child));
        }

        return found;
    }

    private sealed class RemoveCommand(Action<object?> remove, bool canRemove = true) : ICommand
    {
        public event EventHandler? CanExecuteChanged
        {
            add { }
            remove { }
        }

        public bool CanExecute(object? parameter) => canRemove;

        public void Execute(object? parameter) => remove(parameter);
    }
}
