using MailDesk.Core.Operations;
using MailDesk.Presentation.Commands;
using MailDesk.Presentation.Operations;
using MailDesk.Presentation.Tests.Mailbox;
using MailDesk.Presentation.Workspace;

namespace MailDesk.Presentation.Tests.Operations;

public sealed class PickerTests
{
    private static FakeOperationFacts LabelFacts() => new FakeOperationFacts().With(Ops.LabelAccount(), 1, 2, 3, 4);

    [Fact]
    public void The_move_picker_lists_the_folders_of_the_account_without_sent_drafts_or_the_current_one()
    {
        using var harness = new OperationHarness(Ops.FolderView(Ops.Inbox));

        using (CultureScope.Chinese())
        {
            harness.MovePicker.Open(Ops.Ids(1));

            Assert.Equal(["封存", "垃圾郵件", "垃圾桶", "專案", "收據"], harness.MovePicker.Items.Select(item => item.Name));
            Assert.Same(harness.MovePicker, Assert.Single(harness.Overlays.Shown));
            Assert.True(harness.MovePicker.IsOpen);
        }
    }

    [Fact]
    public void For_an_account_that_uses_labels_the_picker_lists_all_mail_and_the_general_labels()
    {
        using var harness = new OperationHarness(Ops.LabelView(Ops.Travel), LabelFacts());

        using (CultureScope.Chinese())
        {
            harness.MovePicker.Open(Ops.Ids(1));

            Assert.Equal(["封存", "收件匣", "垃圾郵件", "垃圾桶", "新聞"], harness.MovePicker.Items.Select(item => item.Name));
        }
    }

    [Fact]
    public void Searching_matches_the_name_and_the_full_path()
    {
        using var harness = new OperationHarness(Ops.FolderView(Ops.Inbox));

        using (CultureScope.Chinese())
        {
            harness.MovePicker.Open(Ops.Ids(1));

            harness.MovePicker.SearchText = "收據";
            Assert.Equal(["收據"], harness.MovePicker.Items.Select(item => item.Name));
            Assert.Equal("專案 / 收據", harness.MovePicker.Items[0].Path);

            harness.MovePicker.SearchText = "專案";
            Assert.Equal(["專案", "收據"], harness.MovePicker.Items.Select(item => item.Name));

            harness.MovePicker.SearchText = "  ";
            Assert.Equal(5, harness.MovePicker.Items.Count);
        }
    }

    [Fact]
    public void The_result_count_is_read_out_whenever_the_list_changes()
    {
        using var harness = new OperationHarness(Ops.FolderView(Ops.Inbox));

        using (CultureScope.Chinese())
        {
            harness.MovePicker.Open(Ops.Ids(1));
            harness.MovePicker.SearchText = "收據";

            Assert.Equal(["5 個符合的項目", "1 個符合的項目"], harness.Announcer.Announcements);
        }
    }

    [Fact]
    public void The_keyboard_moves_the_highlight_and_chooses_the_destination()
    {
        using var harness = new OperationHarness(Ops.FolderView(Ops.Inbox));
        harness.MovePicker.Open(Ops.Ids(1, 2));

        harness.MovePicker.MoveHighlight(-1);
        Assert.Equal(0, harness.MovePicker.HighlightedIndex);

        harness.MovePicker.MoveHighlight(3);
        Assert.Equal(Ops.Projects, harness.MovePicker.Highlighted!.Id);

        harness.MovePicker.MoveHighlight(10);
        Assert.Equal(Ops.Receipts, harness.MovePicker.Highlighted!.Id);

        harness.MovePicker.ChooseHighlighted();

        Assert.False(harness.MovePicker.IsOpen);
        Assert.Equal(MailActionKind.MoveToFolder, harness.Operations.Last.Action.Kind);
        Assert.Equal(Ops.Receipts, harness.Operations.Last.Action.Target);
        Assert.Equal(Ops.Ids(1, 2), harness.Operations.Last.Threads);
    }

    [Fact]
    public void Choosing_a_label_sends_a_move_to_label()
    {
        using var harness = new OperationHarness(Ops.LabelView(Ops.News), LabelFacts());
        harness.MovePicker.Open(Ops.Ids(1));

        harness.MovePicker.Choose(harness.MovePicker.Items.Single(item => item.Id == Ops.Travel));

        Assert.Equal(MailActionKind.MoveToLabel, harness.Operations.Last.Action.Kind);
        Assert.Equal(Ops.Travel, harness.Operations.Last.Action.Target);
    }

    [Fact]
    public void Reopening_the_move_picker_starts_from_an_empty_search()
    {
        using var harness = new OperationHarness(Ops.FolderView(Ops.Inbox));
        harness.MovePicker.Open(Ops.Ids(1));
        harness.MovePicker.SearchText = "收據";
        harness.MovePicker.Close();

        harness.MovePicker.Open(Ops.Ids(2));

        Assert.Empty(harness.MovePicker.SearchText);
        Assert.Equal(5, harness.MovePicker.Items.Count);
    }

    [Fact]
    public async Task The_label_picker_shows_each_general_label_in_three_states()
    {
        using var harness = new OperationHarness(Ops.Unified, LabelFacts());
        harness.Labels.With(Ops.Travel, 2).With(Ops.News, 1);

        using (CultureScope.Chinese())
        {
            harness.LabelPicker.Open(Ops.Ids(1, 2));
            await harness.LabelPicker.CurrentWork;

            Assert.Equal(["旅行", "新聞"], harness.LabelPicker.Items.Select(item => item.Name));
            Assert.Equal(LabelState.All, harness.LabelPicker.Items[0].State);
            Assert.Equal(LabelState.Some, harness.LabelPicker.Items[1].State);
            Assert.Equal("全部帶有", harness.LabelPicker.StateText(LabelState.All));
        }
    }

    [Fact]
    public async Task A_label_nobody_carries_is_added_to_everyone()
    {
        using var harness = new OperationHarness(Ops.Unified, LabelFacts());
        harness.LabelPicker.Open(Ops.Ids(1, 2));
        await harness.LabelPicker.CurrentWork;

        harness.LabelPicker.Toggle(harness.LabelPicker.Items[0]);
        await harness.LabelPicker.CurrentWork;

        Assert.Equal(MailActionKind.AddLabel, harness.Operations.Last.Action.Kind);
        Assert.Equal(Ops.Travel, harness.Operations.Last.Action.Target);
        Assert.True(harness.LabelPicker.IsOpen);
    }

    [Fact]
    public async Task A_label_everyone_carries_is_removed_from_everyone()
    {
        using var harness = new OperationHarness(Ops.Unified, LabelFacts());
        harness.Labels.With(Ops.Travel, 2);
        harness.LabelPicker.Open(Ops.Ids(1, 2));
        await harness.LabelPicker.CurrentWork;

        harness.LabelPicker.Toggle(harness.LabelPicker.Items[0]);
        await harness.LabelPicker.CurrentWork;

        Assert.Equal(MailActionKind.RemoveLabel, harness.Operations.Last.Action.Kind);
    }

    [Fact]
    public async Task Several_labels_can_be_changed_in_a_row_and_each_click_is_its_own_batch()
    {
        using var harness = new OperationHarness(Ops.Unified, LabelFacts());
        harness.LabelPicker.Open(Ops.Ids(1));
        await harness.LabelPicker.CurrentWork;

        harness.LabelPicker.Toggle(harness.LabelPicker.Items[0]);
        await harness.LabelPicker.CurrentWork;
        harness.LabelPicker.MoveHighlight(1);
        harness.LabelPicker.ToggleHighlighted();
        await harness.LabelPicker.CurrentWork;

        Assert.Equal([Ops.Travel, Ops.News], harness.Operations.Calls.Select(call => call.Action.Target));
        Assert.Equal(2, harness.Undo.Pushed.Count);
        Assert.True(harness.LabelPicker.IsOpen);
    }

    [Fact]
    public async Task The_state_is_read_again_after_each_change()
    {
        using var harness = new OperationHarness(Ops.Unified, LabelFacts());
        harness.LabelPicker.Open(Ops.Ids(1, 2));
        await harness.LabelPicker.CurrentWork;
        Assert.Equal(LabelState.None, harness.LabelPicker.Items[0].State);

        harness.Labels.With(Ops.Travel, 2);
        harness.LabelPicker.Toggle(harness.LabelPicker.Items[0]);
        await harness.LabelPicker.CurrentWork;

        Assert.Equal(LabelState.All, harness.LabelPicker.Items[0].State);
        Assert.Equal(2, harness.Labels.Requests.Count);
    }

    [Fact]
    public async Task Searching_the_label_picker_keeps_the_keyboard_working()
    {
        using var harness = new OperationHarness(Ops.Unified, LabelFacts());

        using (CultureScope.Chinese())
        {
            harness.LabelPicker.Open(Ops.Ids(1));
            await harness.LabelPicker.CurrentWork;

            harness.LabelPicker.SearchText = "新";

            Assert.Equal(["新聞"], harness.LabelPicker.Items.Select(item => item.Name));
            Assert.Equal(Ops.News, harness.LabelPicker.Highlighted!.Id);
        }
    }

    [Fact]
    public async Task An_account_that_does_not_use_labels_offers_no_labels()
    {
        using var harness = new OperationHarness();

        harness.LabelPicker.Open(Ops.Ids(1));
        await harness.LabelPicker.CurrentWork;

        Assert.Empty(harness.LabelPicker.Items);
        Assert.Empty(harness.Labels.Requests);
    }

    [Fact]
    public async Task A_failure_while_applying_a_label_is_handed_to_the_failure_handler()
    {
        using var harness = new OperationHarness(Ops.Unified, LabelFacts());
        harness.LabelPicker.Open(Ops.Ids(1));
        await harness.LabelPicker.CurrentWork;
        harness.Operations.Failure = new InvalidOperationException("write failed");

        harness.LabelPicker.Toggle(harness.LabelPicker.Items[0]);
        await harness.LabelPicker.CurrentWork;

        Assert.IsType<InvalidOperationException>(Assert.Single(harness.Failures));
    }

    [Fact]
    public void Choosing_a_destination_closes_the_move_picker_and_focus_returns_to_where_it_was()
    {
        using var harness = new OperationHarness(Ops.FolderView(Ops.Inbox));
        var presenter = new FocusReturningPresenter(harness.Workspace.Focus);
        var picker = new MovePickerViewModel(presenter, harness.Facts, harness.Workspace, harness.Announcer, harness.Service, harness.Failures.Add);
        harness.Workspace.Focus.NotifyFocused(FocusRegion.List, "row-2");

        picker.Open(Ops.Ids(2));
        picker.ChooseHighlighted();

        Assert.False(picker.IsOpen);
        Assert.Equal(new FocusTarget(FocusRegion.List, "row-2"), Assert.Single(presenter.Returned));
    }

    [Fact]
    public async Task The_label_picker_stays_open_between_changes_and_returns_focus_when_closed()
    {
        using var harness = new OperationHarness(Ops.Unified, LabelFacts());
        var presenter = new FocusReturningPresenter(harness.Workspace.Focus);
        var picker = new LabelPickerViewModel(presenter, harness.Facts, harness.Labels, harness.Announcer, harness.Service, harness.Failures.Add);
        harness.Workspace.Focus.NotifyFocused(FocusRegion.Reading, "card-7");
        picker.Open(Ops.Ids(1));
        await picker.CurrentWork;

        picker.ToggleHighlighted();
        await picker.CurrentWork;

        Assert.True(picker.IsOpen);
        Assert.Empty(presenter.Returned);

        // Esc 由命令系統轉成關閉覆蓋介面
        picker.CloseCommand.Execute(null);

        Assert.Equal(new FocusTarget(FocusRegion.Reading, "card-7"), Assert.Single(presenter.Returned));
    }

    /// <summary>如同外殼：顯示覆蓋介面前記住焦點，覆蓋介面關閉時把焦點還回去。</summary>
    private sealed class FocusReturningPresenter(FocusRegions focus) : IOverlayPresenter
    {
        public List<FocusTarget> Returned { get; } = [];

        public void Show(OverlayViewModel overlay)
        {
            FocusTarget before = focus.Capture();
            overlay.PropertyChanged += (_, e) =>
            {
                if (e.PropertyName == nameof(OverlayViewModel.IsOpen) && !overlay.IsOpen)
                {
                    Returned.Add(before);
                    focus.Restore(before);
                }
            };
        }
    }
}
