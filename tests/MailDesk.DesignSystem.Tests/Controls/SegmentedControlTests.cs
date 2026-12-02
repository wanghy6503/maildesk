using System.Windows.Automation;
using System.Windows.Automation.Peers;
using System.Windows.Input;
using MailDesk.DesignSystem.Controls;

namespace MailDesk.DesignSystem.Tests.Controls;

public sealed class SegmentedControlTests
{
    [Theory]
    [InlineData(0, Key.Right, 1)]
    [InlineData(1, Key.Right, 2)]
    [InlineData(2, Key.Left, 1)]
    [InlineData(1, Key.Down, 2)]
    [InlineData(1, Key.Up, 0)]
    [InlineData(2, Key.Home, 0)]
    [InlineData(0, Key.End, 2)]
    public void Arrow_keys_move_the_selection_and_report_the_change(int start, Key key, int expected)
    {
        (int selected, List<int> added, bool handled) = WpfThread.Invoke(_ =>
        {
            SegmentedControl control = Create(start);
            List<int> changes = [];
            control.SelectionChanged += (_, e) => changes.AddRange(e.AddedItems.Cast<object>().Select(control.Items.IndexOf));
            bool wasHandled = FakeSource.Press(control, key);
            return (control.SelectedIndex, changes, wasHandled);
        });

        Assert.Equal(expected, selected);
        Assert.True(handled);
        Assert.Equal([expected], added);
    }

    [Theory]
    [InlineData(0, Key.Left)]
    [InlineData(2, Key.Right)]
    public void Arrow_keys_stop_at_the_ends_without_reporting_a_change(int start, Key key)
    {
        (int selected, int changes) = WpfThread.Invoke(_ =>
        {
            SegmentedControl control = Create(start);
            int count = 0;
            control.SelectionChanged += (_, _) => count++;
            FakeSource.Press(control, key);
            return (control.SelectedIndex, count);
        });

        Assert.Equal(start, selected);
        Assert.Equal(0, changes);
    }

    [Fact]
    public void A_segment_is_always_selected()
    {
        int selected = WpfThread.Invoke(_ =>
        {
            SegmentedControl control = Create(1);
            control.SelectedItem = null;
            return control.SelectedIndex;
        });

        Assert.Equal(1, selected);
    }

    [Fact]
    public void Assistive_technology_sees_a_group_of_radio_buttons()
    {
        (AutomationControlType group, string name, List<(AutomationControlType Type, string Name, bool Selectable)> items) = WpfThread.Invoke(_ =>
        {
            SegmentedControl control = Create(0);
            AutomationProperties.SetName(control, "Reading pane");
            AutomationPeer peer = UIElementAutomationPeer.CreatePeerForElement(control);
            List<(AutomationControlType, string, bool)> children = [.. peer.GetChildren().Select(child =>
                (child.GetAutomationControlType(), child.GetName(), child.GetPattern(PatternInterface.SelectionItem) is not null))];
            return (peer.GetAutomationControlType(), peer.GetName(), children);
        });

        Assert.Equal(AutomationControlType.Group, group);
        Assert.Equal("Reading pane", name);
        Assert.Equal(3, items.Count);
        Assert.All(items, item => Assert.Equal(AutomationControlType.RadioButton, item.Type));
        Assert.All(items, item => Assert.True(item.Selectable));
        Assert.Equal(["Right", "Bottom", "Off"], items.Select(item => item.Name));
    }

    private static SegmentedControl Create(int selected)
    {
        var control = new SegmentedControl();
        foreach (string option in new[] { "Right", "Bottom", "Off" })
        {
            control.Items.Add(new SegmentedItem { Content = option });
        }

        control.SelectedIndex = selected;
        return Layout.Host(control);
    }
}
