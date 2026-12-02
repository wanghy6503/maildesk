using System.Windows.Automation;
using System.Windows.Automation.Peers;
using System.Windows.Automation.Provider;
using System.Windows.Controls;
using System.Windows.Input;
using MailDesk.DesignSystem.Controls;

namespace MailDesk.DesignSystem.Tests.Controls;

public sealed class PaneSplitterTests
{
    // 鍵盤步距來自設計 token，而不是控制項裡寫死的值
    private static double Step => Repository.Tokens.Layout.Single(value => value.Name == "SplitterKeyboardStep").Value;

    [Theory]
    [InlineData(Orientation.Vertical, Key.Right, false, 1)]
    [InlineData(Orientation.Vertical, Key.Left, false, -1)]
    [InlineData(Orientation.Vertical, Key.Right, true, -1)]
    [InlineData(Orientation.Vertical, Key.Left, true, 1)]
    [InlineData(Orientation.Horizontal, Key.Down, false, 1)]
    [InlineData(Orientation.Horizontal, Key.Up, false, -1)]
    [InlineData(Orientation.Horizontal, Key.Down, true, -1)]
    public void Arrow_keys_move_the_divider_by_one_step(Orientation orientation, Key key, bool paneAfter, int direction)
    {
        double value = WpfThread.Invoke(_ =>
        {
            PaneSplitter splitter = Create(orientation);
            splitter.IsPaneAfter = paneAfter;
            Press(splitter, key);
            return splitter.Value;
        });

        Assert.Equal(200 + (direction * Step), value);
    }

    [Theory]
    [InlineData(Orientation.Vertical, Key.Up)]
    [InlineData(Orientation.Vertical, Key.Down)]
    [InlineData(Orientation.Horizontal, Key.Left)]
    [InlineData(Orientation.Horizontal, Key.Right)]
    public void Arrow_keys_across_the_divider_do_nothing(Orientation orientation, Key key)
    {
        (double value, bool handled) = WpfThread.Invoke(_ =>
        {
            PaneSplitter splitter = Create(orientation);
            bool wasHandled = Press(splitter, key);
            return (splitter.Value, wasHandled);
        });

        Assert.Equal(200, value);
        Assert.False(handled);
    }

    [Fact]
    public void Home_and_end_go_to_the_minimum_and_maximum()
    {
        (double home, double end) = WpfThread.Invoke(_ =>
        {
            PaneSplitter splitter = Create(Orientation.Vertical);
            Press(splitter, Key.Home);
            double atHome = splitter.Value;
            Press(splitter, Key.End);
            return (atHome, splitter.Value);
        });

        Assert.Equal(120, home);
        Assert.Equal(320, end);
    }

    [Fact]
    public void Arrow_keys_stop_at_the_range()
    {
        (double upper, double lower) = WpfThread.Invoke(_ =>
        {
            PaneSplitter splitter = Create(Orientation.Vertical);
            splitter.Value = 315;
            Press(splitter, Key.Right);
            double atUpper = splitter.Value;
            splitter.Value = 125;
            Press(splitter, Key.Left);
            return (atUpper, splitter.Value);
        });

        Assert.Equal(320, upper);
        Assert.Equal(120, lower);
    }

    [Fact]
    public void Enter_and_reset_restore_the_default()
    {
        (double afterEnter, double afterReset) = WpfThread.Invoke(_ =>
        {
            PaneSplitter splitter = Create(Orientation.Vertical);
            Press(splitter, Key.End);
            Press(splitter, Key.Enter);
            double entered = splitter.Value;

            // 雙擊分隔線呼叫的是同一個方法
            splitter.Value = 150;
            splitter.Reset();
            return (entered, splitter.Value);
        });

        Assert.Equal(200, afterEnter);
        Assert.Equal(200, afterReset);
    }

    [Fact]
    public void Assistive_technology_reads_and_sets_the_value_and_range()
    {
        (string name, AutomationControlType type, bool focusable, double value, double minimum, double maximum, bool readOnly, double afterSet) = WpfThread.Invoke(_ =>
        {
            PaneSplitter splitter = Create(Orientation.Vertical);
            AutomationProperties.SetName(splitter, "Folder pane width");
            AutomationPeer peer = UIElementAutomationPeer.CreatePeerForElement(splitter);
            var range = (IRangeValueProvider)peer.GetPattern(PatternInterface.RangeValue);
            (double Value, double Minimum, double Maximum, bool IsReadOnly) before = (range.Value, range.Minimum, range.Maximum, range.IsReadOnly);
            range.SetValue(250);
            return (peer.GetName(), peer.GetAutomationControlType(), splitter.Focusable && splitter.IsTabStop, before.Value, before.Minimum, before.Maximum, before.IsReadOnly, splitter.Value);
        });

        Assert.Equal("Folder pane width", name);
        Assert.Equal(AutomationControlType.Thumb, type);
        Assert.True(focusable);
        Assert.Equal(200, value);
        Assert.Equal(120, minimum);
        Assert.Equal(320, maximum);
        Assert.False(readOnly);
        Assert.Equal(250, afterSet);
    }

    private static PaneSplitter Create(Orientation orientation) =>
        Layout.Host(new PaneSplitter { Orientation = orientation, Minimum = 120, Maximum = 320, DefaultValue = 200, Value = 200 });

    private static bool Press(PaneSplitter splitter, Key key) => FakeSource.Press(splitter, key);
}
