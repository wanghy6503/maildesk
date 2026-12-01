using MailDesk.Presentation.Commands;

namespace MailDesk.Presentation.Tests.Commands;

public sealed class EscapeHandlingTests
{
    /// <summary>每個動作只清除自己的狀態並記錄下來，用來確認一次按鍵只處理一層。</summary>
    private sealed class FakeEscapeContext : IEscapeContext
    {
        public List<EscapeStep> Actions { get; } = [];

        public bool HasOpenPopup { get; set; }

        public bool HasModalOverlay { get; set; }

        public SearchBoxState SearchBox { get; set; }

        public bool FocusedControlHasTransientState { get; set; }

        public int SelectionCount { get; set; }

        public bool IsSearchResult { get; set; }

        public bool IsReadingViewInListPosition { get; set; }

        public void CloseTopmostPopup() => Record(EscapeStep.ClosePopup, () => HasOpenPopup = false);

        public void CancelModalOverlay() => Record(EscapeStep.CancelOverlay, () => HasModalOverlay = false);

        public void ClearSearchText() => Record(EscapeStep.ClearSearchText, () => SearchBox = SearchBoxState.FocusedEmpty);

        public void ReturnFocusToContentRegion() => Record(EscapeStep.ReturnFocusToContentRegion, () => SearchBox = SearchBoxState.NotFocused);

        public void CancelTransientState() => Record(EscapeStep.CancelTransientState, () => FocusedControlHasTransientState = false);

        public void CollapseSelection() => Record(EscapeStep.CollapseSelection, () => SelectionCount = 1);

        public void LeaveSearch() => Record(EscapeStep.LeaveSearch, () => IsSearchResult = false);

        public void ReturnToList() => Record(EscapeStep.ReturnToList, () => IsReadingViewInListPosition = false);

        private void Record(EscapeStep step, Action clear)
        {
            Actions.Add(step);
            clear();
        }
    }

    private static FakeEscapeContext Everything() => new()
    {
        HasOpenPopup = true,
        HasModalOverlay = true,
        SearchBox = SearchBoxState.FocusedWithText,
        FocusedControlHasTransientState = true,
        SelectionCount = 3,
        IsSearchResult = true,
        IsReadingViewInListPosition = true,
    };

    [Fact]
    public void Repeated_Esc_unwinds_one_layer_at_a_time_in_priority_order()
    {
        FakeEscapeContext context = Everything();
        List<EscapeStep> steps = [];

        for (int press = 0; press < 9; press++)
        {
            steps.Add(EscapeHandling.Escape(context));
        }

        Assert.Equal(
            [
                EscapeStep.ClosePopup,
                EscapeStep.CancelOverlay,
                EscapeStep.ClearSearchText,
                EscapeStep.ReturnFocusToContentRegion,
                EscapeStep.CancelTransientState,
                EscapeStep.CollapseSelection,
                EscapeStep.ReturnToList,
                EscapeStep.LeaveSearch,
                EscapeStep.None,
            ],
            steps);
        Assert.Equal(steps.Take(8), context.Actions);
    }

    [Fact]
    public void An_open_popup_is_closed_before_anything_else()
    {
        FakeEscapeContext context = Everything();

        Assert.Equal(EscapeStep.ClosePopup, EscapeHandling.Escape(context));
        Assert.Equal([EscapeStep.ClosePopup], context.Actions);
    }

    [Fact]
    public void A_modal_overlay_is_cancelled_when_no_popup_is_open()
    {
        FakeEscapeContext context = Everything();
        context.HasOpenPopup = false;

        Assert.Equal(EscapeStep.CancelOverlay, EscapeHandling.Escape(context));
        Assert.Equal([EscapeStep.CancelOverlay], context.Actions);
    }

    [Fact]
    public void The_first_Esc_in_the_search_box_clears_its_text_and_the_next_returns_focus_to_the_content()
    {
        FakeEscapeContext context = new() { SearchBox = SearchBoxState.FocusedWithText, SelectionCount = 3 };

        Assert.Equal(EscapeStep.ClearSearchText, EscapeHandling.Escape(context));
        Assert.Equal(EscapeStep.ReturnFocusToContentRegion, EscapeHandling.Escape(context));
        Assert.Equal(EscapeStep.CollapseSelection, EscapeHandling.Escape(context));
    }

    [Fact]
    public void Transient_state_of_the_focused_control_is_cancelled_before_the_selection_collapses()
    {
        FakeEscapeContext context = new() { FocusedControlHasTransientState = true, SelectionCount = 3, IsSearchResult = true };

        Assert.Equal(EscapeStep.CancelTransientState, EscapeHandling.Escape(context));
        Assert.Equal([EscapeStep.CancelTransientState], context.Actions);
    }

    [Fact]
    public void A_multiple_selection_collapses_before_leaving_the_search()
    {
        FakeEscapeContext context = new() { SelectionCount = 2, IsSearchResult = true, IsReadingViewInListPosition = true };

        Assert.Equal(EscapeStep.CollapseSelection, EscapeHandling.Escape(context));
        Assert.Equal([EscapeStep.CollapseSelection], context.Actions);
    }

    [Theory]
    [InlineData(0)]
    [InlineData(1)]
    public void A_single_or_empty_selection_does_not_collapse(int count)
    {
        FakeEscapeContext context = new() { SelectionCount = count };

        Assert.Equal(EscapeStep.None, EscapeHandling.Escape(context));
        Assert.Empty(context.Actions);
    }

    [Fact]
    public void A_reading_view_opened_from_search_results_returns_to_the_results_before_the_search_is_left()
    {
        FakeEscapeContext context = new() { SelectionCount = 1, IsSearchResult = true, IsReadingViewInListPosition = true };

        Assert.Equal(EscapeStep.ReturnToList, EscapeHandling.Escape(context));
        Assert.Equal([EscapeStep.ReturnToList], context.Actions);
    }

    [Fact]
    public void Search_results_are_left_when_no_reading_view_covers_the_list()
    {
        FakeEscapeContext context = new() { SelectionCount = 1, IsSearchResult = true };

        Assert.Equal(EscapeStep.LeaveSearch, EscapeHandling.Escape(context));
        Assert.Equal([EscapeStep.LeaveSearch], context.Actions);
    }

    [Fact]
    public void A_reading_view_in_the_list_position_returns_to_the_list()
    {
        FakeEscapeContext context = new() { SelectionCount = 1, IsReadingViewInListPosition = true };

        Assert.Equal(EscapeStep.ReturnToList, EscapeHandling.Escape(context));
    }

    [Fact]
    public void With_nothing_to_cancel_Esc_does_nothing()
    {
        FakeEscapeContext context = new();

        Assert.Equal(EscapeStep.None, EscapeHandling.Escape(context));
        Assert.Empty(context.Actions);
    }

    [Fact]
    public void Back_only_leaves_search_results_or_the_reading_view_in_the_list_position()
    {
        FakeEscapeContext context = Everything();

        Assert.Equal(EscapeStep.ReturnToList, EscapeHandling.Back(context));
        Assert.Equal(EscapeStep.LeaveSearch, EscapeHandling.Back(context));
        Assert.Equal(EscapeStep.None, EscapeHandling.Back(context));
        Assert.Equal([EscapeStep.ReturnToList, EscapeStep.LeaveSearch], context.Actions);
        Assert.True(context.HasOpenPopup);
        Assert.True(context.HasModalOverlay);
        Assert.Equal(3, context.SelectionCount);
    }

    [Fact]
    public void Escape_and_back_commands_run_this_logic_from_their_shortcuts()
    {
        CommandHarness harness = new();
        FakeEscapeContext context = new() { SelectionCount = 2, IsSearchResult = true };
        EscapeHandling.Bind(harness.Registry, context);

        harness.Press("Esc", CommandScope.List);
        harness.Press("Alt+Left", CommandScope.List);

        Assert.Equal([EscapeStep.CollapseSelection, EscapeStep.LeaveSearch], context.Actions);
    }

    [Fact]
    public void Esc_is_left_to_the_input_method_while_it_is_composing()
    {
        CommandHarness harness = new();
        FakeEscapeContext context = new() { HasOpenPopup = true };
        EscapeHandling.Bind(harness.Registry, context);

        Assert.Equal(KeyResolution.Unhandled, harness.Press("Esc", textInput: true, composing: true));
        Assert.Empty(context.Actions);
    }
}
