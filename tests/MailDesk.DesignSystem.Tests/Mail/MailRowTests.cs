using System.Globalization;
using System.Reflection;
using System.Windows;
using System.Windows.Automation.Peers;
using System.Windows.Automation.Provider;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Input;
using System.Windows.Markup;
using System.Windows.Media;
using System.Windows.Shapes;
using MailDesk.DesignSystem.Interaction;
using MailDesk.DesignSystem.Mail;
using MailDesk.DesignSystem.Theming;

namespace MailDesk.DesignSystem.Tests.Mail;

public sealed class MailRowTests
{
    private static readonly MethodInfo OnClick = typeof(ButtonBase).GetMethod("OnClick", BindingFlags.Instance | BindingFlags.NonPublic)!;

    [Fact]
    public void Accessible_name_lists_every_true_item_in_the_specified_order()
    {
        string name = WpfThread.Invoke(_ => InCulture("zh-TW", () => Peer(FullRow()).GetName()));

        Assert.Equal("未讀，王小明，季報，2026年12月1日 下午 2:32，3 封郵件，含草稿，有附件，已加星號，待同步，需要處理，帳號：工作", name);
    }

    [Fact]
    public void Accessible_name_leaves_out_items_that_are_not_true()
    {
        string name = WpfThread.Invoke(_ => InCulture("zh-TW", () =>
            Peer(new MailRow { Sender = "王小明", Subject = "季報", TimeText = "下午 2:32", ThreadCount = 1 }).GetName()));

        Assert.Equal("王小明，季報，下午 2:32", name);
    }

    [Theory]
    [InlineData(true, false, false, false, "未讀，王小明，季報，下午 2:32")]
    [InlineData(false, true, false, false, "王小明，季報，下午 2:32，有附件")]
    [InlineData(false, false, true, true, "王小明，季報，下午 2:32，待同步，需要處理")]
    [InlineData(true, true, true, false, "未讀，王小明，季報，下午 2:32，有附件，待同步")]
    public void Accessible_name_follows_each_combination_of_states(bool unread, bool attachment, bool pending, bool attention, string expected)
    {
        string name = WpfThread.Invoke(_ => InCulture("zh-TW", () => Peer(new MailRow
        {
            Sender = "王小明",
            Subject = "季報",
            TimeText = "下午 2:32",
            IsUnread = unread,
            HasAttachment = attachment,
            IsPendingSync = pending,
            NeedsAttention = attention,
        }).GetName()));

        Assert.Equal(expected, name);
    }

    [Fact]
    public void Accessible_name_reads_the_missing_subject_and_uses_the_localized_words()
    {
        (string chinese, string english) = WpfThread.Invoke(_ =>
        {
            var row = new MailRow { Sender = "Ming", TimeText = "14:32", HasDraft = true, IsStarred = true };
            return (InCulture("zh-TW", () => Peer(row).GetName()), InCulture("en", () => Peer(row).GetName()));
        });

        Assert.Equal("Ming，（沒有主旨），14:32，含草稿，已加星號", chinese);
        Assert.Equal("Ming, (No subject), 14:32, Has a draft, Starred", english);
    }

    [Theory]
    [InlineData(380)]
    [InlineData(720)]
    public void A_conflicting_draft_copy_shows_its_tag_in_both_layouts_and_is_read_after_the_draft(double width)
    {
        (bool shown, bool hiddenWithout, string name) = WpfThread.Invoke(_ => InCulture("zh-TW", () =>
        {
            MailRow row = MailTestHost.Layout(new MailRow { Sender = "Ming", Subject = "季報", TimeText = "14:32", HasDraft = true, HasConflictDraft = true }, width);
            MailRow plain = MailTestHost.Layout(new MailRow { Sender = "Ming", Subject = "季報", TimeText = "14:32", HasDraft = true }, width);
            return (Visible(row, "ConflictTag"), !Visible(plain, "ConflictTag"), Peer(row).GetName());
        }));

        Assert.True(shown);
        Assert.True(hiddenWithout);
        Assert.Equal("Ming，季報，14:32，含草稿，衝突的版本", name);
    }

    [Fact]
    public void A_name_supplied_by_the_caller_replaces_the_composed_name()
    {
        (string supplied, string composed) = WpfThread.Invoke(_ => InCulture("zh-TW", () =>
        {
            MailRow row = FullRow();
            row.AccessibleName = "未讀，王小明，季報，2026年12月1日星期二 下午2:32，工作帳號";
            string withName = Peer(row).GetName();
            row.AccessibleName = null;
            return (withName, Peer(row).GetName());
        }));

        Assert.Equal("未讀，王小明，季報，2026年12月1日星期二 下午2:32，工作帳號", supplied);
        Assert.StartsWith("未讀，王小明，季報", composed, StringComparison.Ordinal);
    }

    [Fact]
    public void Assistive_technology_sees_a_list_item_with_its_selection_state()
    {
        (AutomationControlType type, bool before, bool after, int requests, bool stillSelected) = WpfThread.Invoke(_ =>
        {
            var row = new MailRow { Sender = "Ming" };
            int count = 0;
            row.SelectionToggleRequested += (_, _) => count++;
            AutomationPeer peer = Peer(row);
            var selection = (ISelectionItemProvider)peer.GetPattern(PatternInterface.SelectionItem);
            bool wasSelected = selection.IsSelected;
            selection.AddToSelection();
            selection.RemoveFromSelection();
            row.IsSelected = true;
            return (peer.GetAutomationControlType(), wasSelected, selection.IsSelected, count, row.IsSelected);
        });

        Assert.Equal(AutomationControlType.ListItem, type);
        Assert.False(before);
        Assert.True(after);

        // 加入選取發出一次切換的請求；尚未選取時移除選取不需要請求。元件自己不改變選取狀態
        Assert.Equal(1, requests);
        Assert.True(stillSelected);
    }

    [Fact]
    public void Selecting_through_assistive_technology_asks_for_this_row_alone_even_when_it_is_already_selected()
    {
        (int selects, int toggles, bool stillSelected) = WpfThread.Invoke(_ =>
        {
            var row = new MailRow { Sender = "Ming", IsSelected = true };
            int selectCount = 0;
            int toggleCount = 0;
            row.SelectRequested += (_, _) => selectCount++;
            row.SelectionToggleRequested += (_, _) => toggleCount++;
            var selection = (ISelectionItemProvider)Peer(row).GetPattern(PatternInterface.SelectionItem);

            // 這一列已在多選之中：「選取」要取代整個選取，不能因為它已被選取就不做事，也不能當成切換
            selection.Select();
            row.IsSelected = false;
            selection.Select();
            return (selectCount, toggleCount, row.IsSelected);
        });

        Assert.Equal(2, selects);
        Assert.Equal(0, toggles);

        // 元件自己不改變選取狀態，由呼叫端的選取模型決定
        Assert.False(stillSelected);
    }

    [Fact]
    public void Invoking_the_row_asks_the_caller_to_open_it_without_changing_its_selection()
    {
        (int opens, int toggles, bool selected) = WpfThread.Invoke(_ =>
        {
            var row = new MailRow { Sender = "Ming" };
            int openCount = 0;
            int toggleCount = 0;
            row.OpenRequested += (_, e) =>
            {
                Assert.Same(row, e.OriginalSource);
                openCount++;
            };
            row.SelectionToggleRequested += (_, _) => toggleCount++;
            var invoke = (IInvokeProvider)Peer(row).GetPattern(PatternInterface.Invoke);
            invoke.Invoke();
            return (openCount, toggleCount, row.IsSelected);
        });

        // 叫用只發出開啟的請求；選取與開啟的結果由呼叫端決定
        Assert.Equal(1, opens);
        Assert.Equal(0, toggles);
        Assert.False(selected);
    }

    [Theory]
    [InlineData(380, MailRowLayout.ThreeLine)]
    [InlineData(559, MailRowLayout.ThreeLine)]
    [InlineData(560, MailRowLayout.SingleLine)]
    [InlineData(720, MailRowLayout.SingleLine)]
    public void Layout_follows_the_available_width(double width, MailRowLayout expected)
    {
        MailRowLayout layout = WpfThread.Invoke(service =>
        {
            service.Apply(MailTestHost.Light);
            return MailTestHost.Layout(FullRow(), width).Layout;
        });

        Assert.Equal(expected, layout);
    }

    [Fact]
    public void Compact_density_uses_the_two_line_composite_layout()
    {
        (MailRowLayout narrow, MailRowLayout wide, double height) = WpfThread.Invoke(service =>
        {
            service.Apply(MailTestHost.Light with { Density = Density.Compact });
            try
            {
                MailRow row = MailTestHost.Layout(FullRow(), 380);
                return (row.Layout, MailTestHost.Layout(FullRow(), 720).Layout, row.ActualHeight);
            }
            finally
            {
                service.Apply(MailTestHost.Light);
            }
        });

        Assert.Equal(MailRowLayout.TwoLine, narrow);
        Assert.Equal(MailRowLayout.SingleLine, wide);
        Assert.True(height >= 52, $"The two-line row is {height} DIP tall.");
    }

    [Fact]
    public void Resizing_the_same_row_switches_its_template_and_minimum_height()
    {
        (MailRowLayout first, bool compositeParts, MailRowLayout second, bool singleLineParts, double narrowHeight, double wideHeight) = WpfThread.Invoke(service =>
        {
            service.Apply(MailTestHost.Light);
            MailRow row = MailTestHost.Layout(new MailRow { Sender = "Ming", Subject = "Report", TimeText = "14:32" }, 380);
            MailRowLayout narrow = row.Layout;
            bool composite = row.Template.FindName("PreviewText", row) is not null;
            double compositeHeight = row.ActualHeight;

            var host = (Border)VisualTreeHelper.GetParent(row);
            host.Width = 720;
            host.Measure(new Size(720, double.PositiveInfinity));
            host.Arrange(new Rect(host.DesiredSize));
            host.UpdateLayout();
            return (narrow, composite, row.Layout, row.Template.FindName("PreviewText", row) is null, compositeHeight, row.ActualHeight);
        });

        Assert.Equal(MailRowLayout.ThreeLine, first);
        Assert.True(compositeParts);
        Assert.Equal(MailRowLayout.SingleLine, second);
        Assert.True(singleLineParts);
        Assert.Equal(76, narrowHeight, 0.5);
        Assert.Equal(44, wideHeight, 0.5);
    }

    [Theory]
    [InlineData(380)]
    [InlineData(720)]
    public void Unread_selected_and_keyboard_focus_each_keep_their_own_visual(double width)
    {
        (Visibility dot, Visibility bar, Visibility ring, FontWeight weight, Brush background, Color expected) = WpfThread.Invoke(service =>
        {
            service.Apply(MailTestHost.Light);
            MailRow row = FullRow();
            row.IsRegionFocused = true;
            InteractionState.SetPreview(row, InteractionPreview.Focus);
            MailTestHost.Layout(row, width);
            return (
                MailTestHost.Part<Ellipse>(row, "UnreadDot").Visibility,
                MailTestHost.Part<Rectangle>(row, "SelectionBar").Visibility,
                MailTestHost.Part<Border>(row, "FocusRing").Visibility,
                MailTestHost.Part<TextBlock>(row, "SenderText").FontWeight,
                MailTestHost.Part<Grid>(row, "Root").Background,
                ResourceColor("Md.Color.Surface.Selected"));
        });

        Assert.Equal(Visibility.Visible, dot);
        Assert.Equal(Visibility.Visible, bar);
        Assert.Equal(Visibility.Visible, ring);
        Assert.Equal(FontWeights.SemiBold, weight);
        Assert.Equal(expected, ((SolidColorBrush)background).Color);
    }

    [Fact]
    public void The_selection_bar_and_background_tell_whether_the_region_has_focus()
    {
        (Color[] actual, Color[] expected) = WpfThread.Invoke(service =>
        {
            service.Apply(MailTestHost.Light);
            MailRow focused = MailTestHost.Layout(new MailRow { Sender = "Ming", IsSelected = true, IsRegionFocused = true });
            MailRow unfocused = MailTestHost.Layout(new MailRow { Sender = "Ming", IsSelected = true });
            Color[] actual =
            [
                Background(focused),
                Background(unfocused),
                ((SolidColorBrush)MailTestHost.Part<Rectangle>(focused, "SelectionBar").Fill).Color,
                ((SolidColorBrush)MailTestHost.Part<Rectangle>(unfocused, "SelectionBar").Fill).Color,
            ];
            Color[] expected =
            [
                ResourceColor("Md.Color.Surface.Selected"),
                ResourceColor("Md.Color.Surface.SelectedInactive"),
                ResourceColor("Md.Color.Accent.Fill"),
                ResourceColor("Md.Color.Text.Tertiary"),
            ];
            return (actual, expected);
        });

        Assert.Equal(expected, actual);
    }

    [Fact]
    public void The_check_box_asks_the_caller_to_toggle_and_keeps_showing_the_bound_selection()
    {
        (int requests, object? source, bool rowSelected, bool? checkedAfterClick, bool? checkedAfterCallerSelects) = WpfThread.Invoke(service =>
        {
            service.Apply(MailTestHost.Light);
            var row = new MailRow { Sender = "Ming", ShowCheckBox = true };
            int count = 0;
            object? origin = null;
            row.SelectionToggleRequested += (_, e) =>
            {
                count++;
                origin = e.Source;
            };
            MailTestHost.Layout(row);
            var checkBox = MailTestHost.Part<SelectionCheckBox>(row, "CheckBox");
            OnClick.Invoke(checkBox, null);
            bool? afterClick = checkBox.IsChecked;

            // 呼叫端依通知改變選取後，勾選方塊跟著顯示：繫結沒有被點擊破壞
            row.IsSelected = true;
            return (count, origin, row.IsSelected, afterClick, checkBox.IsChecked);
        });

        Assert.Equal(1, requests);
        Assert.IsType<MailRow>(source);
        Assert.True(rowSelected);
        Assert.False(checkedAfterClick);
        Assert.True(checkedAfterCallerSelects);
    }

    [Fact]
    public void Quick_actions_appear_on_hover_and_run_their_commands()
    {
        (Visibility before, Visibility hovered, Visibility time, int runs, int buttons) = WpfThread.Invoke(service =>
        {
            service.Apply(MailTestHost.Light);
            var command = new CountingCommand();
            var row = new MailRow
            {
                Sender = "Ming",
                TimeText = "14:32",
                QuickActions = [new CommandItem { Id = "mail.archive", Label = "Archive", Icon = "Archive20", Command = command }],
            };
            MailTestHost.Layout(row);
            var actions = MailTestHost.Part<ItemsControl>(row, "QuickActions");
            Visibility hidden = actions.Visibility;

            InteractionState.SetPreview(row, InteractionPreview.Hover);
            MailTestHost.Relayout(row);
            Button[] found = [.. MailTestHost.Descendants(actions).OfType<Button>()];
            OnClick.Invoke(found[0], null);
            return (hidden, actions.Visibility, MailTestHost.Part<TextBlock>(row, "TimeText").Visibility, command.Runs, found.Length);
        });

        Assert.Equal(Visibility.Collapsed, before);
        Assert.Equal(Visibility.Visible, hovered);
        Assert.Equal(Visibility.Hidden, time);
        Assert.Equal(1, buttons);
        Assert.Equal(1, runs);
    }

    [Fact]
    public void At_most_four_quick_actions_are_accepted()
    {
        (bool four, bool five) = WpfThread.Invoke(_ =>
        {
            CommandItem item = new() { Id = "a", Label = "A" };
            var row = new MailRow { QuickActions = [item, item, item, item] };
            try
            {
                row.QuickActions = [item, item, item, item, item];
                return (row.HasQuickActions, false);
            }
            catch (ArgumentException)
            {
                return (row.HasQuickActions, true);
            }
        });

        Assert.True(four);
        Assert.True(five);
    }

    [Theory]
    [InlineData(380)]
    [InlineData(720)]
    public void Quick_actions_appear_on_the_keyboard_lead_while_the_list_has_focus_in_both_layouts(double width)
    {
        (Visibility focusedLead, Visibility unfocusedLead, Visibility otherRow, Visibility time) = WpfThread.Invoke(service =>
        {
            service.Apply(MailTestHost.Light);
            CommandItem[] actions =
            [
                new() { Id = "mail.archive", Label = "Archive", Icon = "Archive20" },
                new() { Id = "mail.delete", Label = "Delete", Icon = "Delete20" },
                new() { Id = "mail.markRead", Label = "Mark as read", Icon = "MailRead20" },
                new() { Id = "mail.toggleStar", Label = "Add star", Icon = "Star20" },
            ];
            MailRow Row(bool lead, bool focused) => MailTestHost.Layout(
                new MailRow { Sender = "Ming", TimeText = "14:32", QuickActions = actions, IsLead = lead, IsRegionFocused = focused },
                width);
            Visibility Of(MailRow row) => MailTestHost.Part<ItemsControl>(row, "QuickActions").Visibility;

            MailRow shown = Row(lead: true, focused: true);
            return (Of(shown), Of(Row(lead: true, focused: false)), Of(Row(lead: false, focused: true)), MailTestHost.Part<TextBlock>(shown, "TimeText").Visibility);
        });

        Assert.Equal(Visibility.Visible, focusedLead);
        Assert.Equal(Visibility.Hidden, time);
        Assert.Equal(Visibility.Collapsed, unfocusedLead);
        Assert.Equal(Visibility.Collapsed, otherRow);
    }

    [Fact]
    public void High_contrast_switches_every_text_on_the_highlight_background_to_highlight_text()
    {
        (bool plain, bool selected, Brush sender, Brush preview, object expected) = WpfThread.Invoke(service =>
        {
            service.Apply(MailTestHost.Light with { Theme = ThemePreference.HighContrast });
            try
            {
                MailRow normal = MailTestHost.Layout(new MailRow { Sender = "Ming", Preview = "Preview" });
                MailRow row = MailTestHost.Layout(new MailRow { Sender = "Ming", Preview = "Preview", IsSelected = true, IsRegionFocused = true });
                return (normal.IsOnHighlight, row.IsOnHighlight, MailTestHost.Part<System.Windows.Controls.TextBlock>(row, "SenderText").Foreground,
                    MailTestHost.Part<System.Windows.Controls.TextBlock>(row, "PreviewText").Foreground, Application.Current.FindResource("Md.Brush.Text.OnSelected"));
            }
            finally
            {
                service.Apply(MailTestHost.Light);
            }
        });

        Assert.False(plain);
        Assert.True(selected);
        Assert.Same(expected, sender);
        Assert.Same(expected, preview);
    }

    [Fact]
    public void Only_the_lead_row_is_a_tab_stop()
    {
        (bool lead, bool other) = WpfThread.Invoke(_ =>
            (MailTestHost.Layout(new MailRow { IsLead = true }).IsTabStop, MailTestHost.Layout(new MailRow()).IsTabStop));

        Assert.True(lead);
        Assert.False(other);
    }

    [Fact]
    public void Recycled_containers_show_only_the_state_of_their_current_item()
    {
        (List<string> mismatches, int visited, int containers) = WpfThread.Invoke(service =>
        {
            service.Apply(MailTestHost.Light);
            RowData[] items = [.. Enumerable.Range(0, 120).Select(RowData.For)];
            var list = new ListBox
            {
                Height = 400,
                ItemsSource = items,
                ItemTemplate = (DataTemplate)XamlReader.Parse(RowTemplate),
            };
            VirtualizingPanel.SetIsVirtualizing(list, true);
            VirtualizingPanel.SetVirtualizationMode(list, VirtualizationMode.Recycling);
            ScrollViewer.SetCanContentScroll(list, true);
            MailTestHost.Layout(list, 380);
            ScrollViewer viewer = MailTestHost.Descendants(list).OfType<ScrollViewer>().First();

            List<string> problems = [];
            HashSet<MailRow> rows = [];
            HashSet<RowData> seen = [];
            for (int offset = 0; offset < items.Length; offset += 3)
            {
                viewer.ScrollToVerticalOffset(offset);
                list.UpdateLayout();
                IEnumerable<MailRow> realized = Enumerable.Range(0, items.Length)
                    .Select(index => list.ItemContainerGenerator.ContainerFromIndex(index))
                    .OfType<DependencyObject>()
                    .Select(container => MailTestHost.Descendants(container).OfType<MailRow>().Single());
                foreach (MailRow row in realized)
                {
                    rows.Add(row);
                    var data = (RowData)row.DataContext;
                    seen.Add(data);
                    problems.AddRange(Compare(row, data));
                }
            }

            return (problems, seen.Count, rows.Count);
        });

        Assert.True(mismatches.Count == 0, string.Join(Environment.NewLine, mismatches.Take(20)));

        // 確實捲過大部分的項目，而且列的數量遠少於項目數：容器被回收給不同的資料
        Assert.True(visited > 100, $"Only {visited} items were realized.");
        Assert.True(containers < 30, $"{containers} rows were created; the containers were not recycled.");
    }

    private const string RowTemplate = """
        <DataTemplate xmlns="http://schemas.microsoft.com/winfx/2006/xaml/presentation"
                      xmlns:mail="clr-namespace:MailDesk.DesignSystem.Mail;assembly=MailDesk.DesignSystem">
          <mail:MailRow Sender="{Binding Sender}" Subject="{Binding Subject}" Preview="{Binding Preview}" TimeText="{Binding Time}"
                        IsUnread="{Binding IsUnread}" IsSelected="{Binding IsSelected}" IsRegionFocused="True" IsStarred="{Binding IsStarred}"
                        HasAttachment="{Binding HasAttachment}" IsPendingSync="{Binding IsPendingSync}" NeedsAttention="{Binding NeedsAttention}"
                        HasDraft="{Binding HasDraft}" ThreadCount="{Binding ThreadCount}" AccountName="{Binding AccountName}" />
        </DataTemplate>
        """;

    private static IEnumerable<string> Compare(MailRow row, RowData data)
    {
        string label = $"item {data.Index}";
        if (Visible(row, "UnreadDot") != data.IsUnread)
        {
            yield return $"{label}: unread dot";
        }

        if (MailTestHost.Part<TextBlock>(row, "SenderText").FontWeight != (data.IsUnread ? FontWeights.SemiBold : FontWeights.Normal))
        {
            yield return $"{label}: sender weight";
        }

        if (Visible(row, "SelectionBar") != data.IsSelected)
        {
            yield return $"{label}: selection bar";
        }

        if (Background(row) != (data.IsSelected ? ResourceColor("Md.Color.Surface.Selected") : Colors.Transparent))
        {
            yield return $"{label}: background";
        }

        foreach ((string part, bool expected) in new[]
        {
            ("StarIcon", data.IsStarred), ("AttachmentIcon", data.HasAttachment), ("SyncIcon", data.IsPendingSync),
            ("AttentionIcon", data.NeedsAttention), ("DraftTag", data.HasDraft), ("ThreadCount", data.ThreadCount > 1),
            ("PreviewText", data.Preview is not null), ("Account", data.AccountName is not null),
        })
        {
            if (Visible(row, part) != expected)
            {
                yield return $"{label}: {part}";
            }
        }

        if (MailTestHost.Part<TextBlock>(row, "SenderText").Text != data.Sender || row.Subject != data.Subject)
        {
            yield return $"{label}: text";
        }
    }

    private static bool Visible(MailRow row, string part) => MailTestHost.Part<UIElement>(row, part).Visibility == Visibility.Visible;

    private static Color Background(MailRow row) => ((SolidColorBrush)MailTestHost.Part<Grid>(row, "Root").Background).Color;

    // 在套用主題的同一次 Invoke 中呼叫：主題是整個測試組件共用的，其他測試類別平行執行時可能在兩次 Invoke 之間換掉主題
    private static Color ResourceColor(string key) => (Color)Application.Current.FindResource(key);

    private static MailRow FullRow() => new()
    {
        Sender = "王小明",
        Subject = "季報",
        Preview = "請在週五前回覆。",
        TimeText = "下午 2:32",
        TimeFullText = "2026年12月1日 下午 2:32",
        IsUnread = true,
        ThreadCount = 3,
        HasDraft = true,
        HasAttachment = true,
        IsStarred = true,
        IsPendingSync = true,
        NeedsAttention = true,
        AccountName = "工作",
        IsSelected = true,
    };

    private static AutomationPeer Peer(MailRow row) => UIElementAutomationPeer.CreatePeerForElement(row);

    private static T InCulture<T>(string culture, Func<T> action)
    {
        CultureInfo ui = CultureInfo.CurrentUICulture;
        CultureInfo format = CultureInfo.CurrentCulture;
        CultureInfo.CurrentUICulture = CultureInfo.CurrentCulture = CultureInfo.GetCultureInfo(culture);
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

    public sealed record RowData(int Index, string Sender, string? Subject, string? Preview, string Time, bool IsUnread, bool IsSelected,
        bool IsStarred, bool HasAttachment, bool IsPendingSync, bool NeedsAttention, bool HasDraft, int ThreadCount, string? AccountName)
    {
        // 相鄰的項目狀態各不相同，回收的容器每次都要改變外觀
        public static RowData For(int i) => new(
            i,
            $"Sender {i}",
            i % 5 == 0 ? null : $"Subject {i}",
            i % 4 == 0 ? null : $"Preview {i}",
            "14:32",
            IsUnread: i % 2 == 0,
            IsSelected: i % 3 == 0,
            IsStarred: i % 4 == 1,
            HasAttachment: i % 5 == 2,
            IsPendingSync: i % 6 == 3,
            NeedsAttention: i % 7 == 4,
            HasDraft: i % 3 == 1,
            ThreadCount: i % 2 == 1 ? 3 : 1,
            AccountName: i % 2 == 0 ? "Work" : null);
    }

    private sealed class CountingCommand : ICommand
    {
        public event EventHandler? CanExecuteChanged
        {
            add { }
            remove { }
        }

        public int Runs { get; private set; }

        public bool CanExecute(object? parameter) => true;

        public void Execute(object? parameter) => Runs++;
    }
}
