using System.Collections.ObjectModel;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Automation.Peers;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Markup;
using System.Windows.Media;
using MailDesk.DesignSystem.Controls;
using WpfButton = System.Windows.Controls.Button;

namespace MailDesk.DesignSystem.Tests.Controls;

/// <summary>
/// 可以新增與移除的編輯列：按鈕的命令與輔助名稱、新增與移除之後焦點的去處（焦點不遺失），以及每一列以群組回報給輔助技術。
/// </summary>
/// <remarks>
/// 測試沒有視窗，鍵盤焦點無法真的移動；控制項要求焦點時會落到所在焦點範圍的邏輯焦點，測試以它判斷焦點的去處，
/// 每次動作之前先清除它（已有邏輯焦點時要求焦點不會取代它）。
/// </remarks>
public sealed class RowListTests
{
    [Fact]
    public void Each_remove_button_asks_to_remove_its_own_row_is_named_by_it_and_is_a_tab_stop()
    {
        (List<string> removed, List<(string Name, string? ToolTip, bool TabStop)> buttons) = WpfThread.Invoke(_ =>
        {
            Fixture fixture = Fixture.Create(removes: false, "一", "二", "三");
            WpfButton second = Buttons(fixture.List, "RemoveRow")[1];
            second.Command.Execute(second.CommandParameter);
            List<(string, string?, bool)> named = [.. Buttons(fixture.List, "RemoveRow").Select(button =>
                (AutomationProperties.GetName(button), button.ToolTip as string, button.IsTabStop && button.Focusable))];
            return (fixture.Removed, named);
        });

        Assert.Equal(["二"], removed);
        Assert.Equal([("移除條件 一", "移除條件 一", true), ("移除條件 二", "移除條件 二", true), ("移除條件 三", "移除條件 三", true)], buttons);
    }

    [Fact]
    public void The_add_button_asks_for_a_new_row_and_is_named_by_its_label()
    {
        (int added, string name, bool tabStop) = WpfThread.Invoke(_ =>
        {
            Fixture fixture = Fixture.Create(removes: true, "一");
            WpfButton add = Buttons(fixture.List, "AddRow").Single();
            add.Command.Execute(null);
            return (fixture.Source.Count, AutomationProperties.GetName(add), add.IsTabStop && add.Focusable);
        });

        Assert.Equal(2, added);
        Assert.Equal("新增條件", name);
        Assert.True(tabStop);
    }

    [Fact]
    public void After_adding_focus_moves_to_the_first_field_of_the_new_row()
    {
        string? focused = WpfThread.Invoke(_ =>
        {
            Fixture fixture = Fixture.Create(removes: true, "一", "二");
            fixture.ClearFocus();
            Buttons(fixture.List, "AddRow").Single().Command.Execute(null);
            return fixture.FocusedText();
        });

        Assert.Equal("新的", focused);
    }

    [Fact]
    public void After_removing_focus_moves_to_the_row_that_takes_its_place_then_the_new_last_row_then_the_add_button()
    {
        (string? first, string? last, string? onlyButton) = WpfThread.Invoke(_ =>
        {
            Fixture fixture = Fixture.Create(removes: true, "一", "二", "三");

            fixture.ClearFocus();
            Remove(fixture, 0);
            string? afterFirst = fixture.FocusedText();

            fixture.ClearFocus();
            Remove(fixture, 1);
            string? afterLast = fixture.FocusedText();

            fixture.ClearFocus();
            Remove(fixture, 0);
            object? focusedElement = FocusManager.GetFocusedElement(fixture.Root);
            return (afterFirst, afterLast, focusedElement is WpfButton button ? AutomationProperties.GetAutomationId(button) : null);
        });

        Assert.Equal("二", first);
        Assert.Equal("二", last);
        Assert.Equal("AddRow", onlyButton);
    }

    [Fact]
    public void Assistive_technology_sees_a_list_of_rows_each_a_group_named_by_the_row()
    {
        (AutomationControlType listType, List<(AutomationControlType Type, string Name)> rows) = WpfThread.Invoke(_ =>
        {
            Fixture fixture = Fixture.Create(removes: true, "一", "二");
            AutomationPeer peer = UIElementAutomationPeer.CreatePeerForElement(fixture.List);
            List<(AutomationControlType, string)> children = [.. peer.GetChildren()
                .Where(child => child.GetClassName() == nameof(RowListItem))
                .Select(child => (child.GetAutomationControlType(), child.GetName()))];
            return (peer.GetAutomationControlType(), children);
        });

        Assert.Equal(AutomationControlType.List, listType);
        Assert.Equal([(AutomationControlType.Group, "條件 一"), (AutomationControlType.Group, "條件 二")], rows);
    }

    private static void Remove(Fixture fixture, int index)
    {
        WpfButton button = Buttons(fixture.List, "RemoveRow")[index];
        button.Command.Execute(button.CommandParameter);
    }

    private static List<WpfButton> Buttons(DependencyObject root, string automationId)
    {
        var found = new List<WpfButton>();
        for (int i = 0; i < VisualTreeHelper.GetChildrenCount(root); i++)
        {
            DependencyObject child = VisualTreeHelper.GetChild(root, i);
            if (child is WpfButton button && AutomationProperties.GetAutomationId(button) == automationId)
            {
                found.Add(button);
            }

            found.AddRange(Buttons(child, automationId));
        }

        return found;
    }

    /// <summary>測試的一列：輔助名稱、移除按鈕的名稱與欄位的文字。</summary>
    public sealed record Row(string Name, string RemoveName, string Text);

    private sealed record Fixture(Border Root, RowList List, ObservableCollection<Row> Source, List<string> Removed)
    {
        /// <summary>
        /// 每一列是一個文字框；<paramref name="removes"/> 時移除的命令真的移除那一列，否則只記下要求。
        /// 新增的命令加入文字是「新的」的一列。根元素是焦點範圍。
        /// </summary>
        public static Fixture Create(bool removes, params string[] texts)
        {
            var source = new ObservableCollection<Row>(texts.Select(text => new Row("條件 " + text, "移除條件 " + text, text)));
            var removed = new List<string>();
            var list = new RowList
            {
                ItemsSource = source,
                AddLabel = "新增條件",
                ItemNamePath = nameof(Row.Name),
                RemoveNamePath = nameof(Row.RemoveName),
                ItemTemplate = (DataTemplate)XamlReader.Parse(
                    """
                    <DataTemplate xmlns="http://schemas.microsoft.com/winfx/2006/xaml/presentation">
                      <TextBox Text="{Binding Text, Mode=OneWay}" />
                    </DataTemplate>
                    """),
                AddCommand = new Command(_ => source.Add(new Row("條件 新的", "移除條件 新的", "新的"))),
                RemoveCommand = new Command(item =>
                {
                    var row = (Row)item!;
                    removed.Add(row.Text);
                    if (removes)
                    {
                        source.Remove(row);
                    }
                }),
                Width = 400,
            };
            var root = new Border { Child = list };
            FocusManager.SetIsFocusScope(root, true);
            Layout.Arrange(root);
            return new Fixture(root, list, source, removed);
        }

        public void ClearFocus() => FocusManager.SetFocusedElement(Root, null);

        public string? FocusedText() => FocusManager.GetFocusedElement(Root) is TextBox box ? box.Text : null;
    }

    private sealed class Command(Action<object?> execute) : ICommand
    {
        public event EventHandler? CanExecuteChanged
        {
            add { }
            remove { }
        }

        public bool CanExecute(object? parameter) => true;

        public void Execute(object? parameter) => execute(parameter);
    }
}
