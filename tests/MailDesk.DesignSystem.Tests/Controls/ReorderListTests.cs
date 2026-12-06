using System.Collections.ObjectModel;
using System.Globalization;
using System.Windows.Automation;
using System.Windows.Input;
using MailDesk.DesignSystem.Controls;

namespace MailDesk.DesignSystem.Tests.Controls;

/// <summary>可以調整順序的清單：Alt+方向鍵的對應、要求移動的位置、移動之後選取跟著項目，以及輔助技術聽到的說明。</summary>
public sealed class ReorderListTests
{
    [Theory]
    [InlineData(Key.Up, ModifierKeys.Alt, -1)]
    [InlineData(Key.Down, ModifierKeys.Alt, 1)]
    [InlineData(Key.Up, ModifierKeys.None, 0)]
    [InlineData(Key.Down, ModifierKeys.Control, 0)]
    [InlineData(Key.Up, ModifierKeys.Alt | ModifierKeys.Shift, 0)]
    [InlineData(Key.Left, ModifierKeys.Alt, 0)]
    public void Alt_with_up_or_down_moves_the_selected_item_and_other_keys_do_not(Key key, ModifierKeys modifiers, int offset) =>
        Assert.Equal(offset, ReorderList.MoveOffset(key, modifiers));

    [Fact]
    public void Moving_asks_with_the_old_and_new_positions_and_the_item_stays_selected_after_the_owner_moves_it()
    {
        (bool requested, List<(object, int, int)> requests, string[] items, object? selected, int index) = WpfThread.Invoke(_ =>
        {
            (ReorderList list, ObservableCollection<string> source, List<(object, int, int)> moves) = Create("一", "二", "三");
            list.SelectedIndex = 1;
            bool result = list.RequestMove(-1);
            return (result, moves, source.ToArray(), list.SelectedItem, list.SelectedIndex);
        });

        Assert.True(requested);
        Assert.Equal([((object)"二", 1, 0)], requests);
        Assert.Equal(["二", "一", "三"], items);
        Assert.Equal("二", selected);
        Assert.Equal(0, index);
    }

    [Fact]
    public void Moving_down_twice_follows_the_item_to_the_end()
    {
        (string[] items, object? selected) = WpfThread.Invoke(theme =>
        {
            (ReorderList list, ObservableCollection<string> source, _) = Create("一", "二", "三");
            list.SelectedIndex = 0;
            list.RequestMove(1);
            list.RequestMove(1);
            return (source.ToArray(), list.SelectedItem);
        });

        Assert.Equal(["二", "三", "一"], items);
        Assert.Equal("一", selected);
    }

    [Fact]
    public void Moving_past_either_end_or_without_a_selection_asks_nothing()
    {
        (bool withoutSelection, bool beforeFirst, bool afterLast, int requests) = WpfThread.Invoke(theme =>
        {
            (ReorderList list, _, List<(object, int, int)> moves) = Create("一", "二");
            bool none = list.RequestMove(1);
            list.SelectedIndex = 0;
            bool up = list.RequestMove(-1);
            list.SelectedIndex = 1;
            bool down = list.RequestMove(1);
            return (none, up, down, moves.Count);
        });

        Assert.False(withoutSelection);
        Assert.False(beforeFirst);
        Assert.False(afterLast);
        Assert.Equal(0, requests);
    }

    [Fact]
    public void A_plain_arrow_key_is_left_to_the_list_for_moving_the_selection()
    {
        int requests = WpfThread.Invoke(theme =>
        {
            (ReorderList list, _, List<(object, int, int)> moves) = Create("一", "二");
            Layout.Host(list);
            list.SelectedIndex = 0;
            FakeSource.Press(list, Key.Down);
            return moves.Count;
        });

        Assert.Equal(0, requests);
    }

    [Fact]
    public void Assistive_technology_hears_how_to_change_the_order_unless_the_caller_says_otherwise()
    {
        (string defaultHelp, string custom) = WpfThread.Invoke(_ =>
        {
            CultureInfo original = CultureInfo.CurrentUICulture;
            CultureInfo.CurrentUICulture = CultureInfo.GetCultureInfo("en");
            try
            {
                var list = new ReorderList();
                var other = new ReorderList();
                AutomationProperties.SetHelpText(other, "Drag to reorder");
                return (AutomationProperties.GetHelpText(list), AutomationProperties.GetHelpText(other));
            }
            finally
            {
                CultureInfo.CurrentUICulture = original;
            }
        });

        Assert.Equal("Press Alt+Up or Alt+Down to change the order", defaultHelp);
        Assert.Equal("Drag to reorder", custom);
    }

    [Fact]
    public void The_move_announcement_names_the_new_position_in_chinese()
    {
        string text = WpfThread.Invoke(_ =>
        {
            CultureInfo original = CultureInfo.CurrentUICulture;
            CultureInfo.CurrentUICulture = CultureInfo.GetCultureInfo("zh-TW");
            try
            {
                return string.Format(CultureInfo.CurrentCulture, System.Text.CompositeFormat.Parse(ControlStrings.MovedTo), 2, 5);
            }
            finally
            {
                CultureInfo.CurrentUICulture = original;
            }
        });

        Assert.Equal("已移到第 2 個，共 5 個", text);
    }

    /// <summary>擁有資料的一方在收到要求時立即移動項目，與規則清單的做法相同（移動而不是重建）。</summary>
    private static (ReorderList List, ObservableCollection<string> Source, List<(object, int, int)> Moves) Create(params string[] items)
    {
        var source = new ObservableCollection<string>(items);
        var moves = new List<(object, int, int)>();
        var list = new ReorderList { ItemsSource = source, Width = 320, Height = 240 };
        list.MoveRequested += (_, e) =>
        {
            moves.Add((e.Item, e.From, e.To));
            source.Move(e.From, e.To);
        };
        return (list, source, moves);
    }
}
