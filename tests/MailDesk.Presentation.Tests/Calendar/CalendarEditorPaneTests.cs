using MailDesk.Core.Calendar;
using MailDesk.Presentation.Calendar;
using MailDesk.Presentation.Calendar.Editing;
using MailDesk.Presentation.Feedback;
using MailDesk.Presentation.Tests.Calendar.Editing;

namespace MailDesk.Presentation.Tests.Calendar;

/// <summary>
/// 右側的事件編輯器：新增與編輯事件時取代詳情；Esc 先交給編輯器；換事件之前先離開編輯器，有修改時由使用者決定；
/// 沒有事件的編輯服務時行事曆只能檢視。
/// </summary>
public sealed class CalendarEditorPaneTests : IDisposable
{
    private readonly EditorFixture _editing = new();
    private readonly CalendarHarness _harness;

    public CalendarEditorPaneTests()
    {
        _harness = new CalendarHarness(editor: _editing.Factory);
        _harness.Occurrences.Data.Add(CalendarData.Timed(CalendarData.Work, "設計審查", new DateTime(2026, 12, 22, 10, 0, 0), new DateTime(2026, 12, 22, 11, 0, 0)));
        _harness.Occurrences.Data.Add(CalendarData.Timed(CalendarData.Work, "週會", new DateTime(2026, 12, 23, 9, 0, 0), new DateTime(2026, 12, 23, 10, 0, 0)));
    }

    private CalendarViewModel Calendar => _harness.Calendar;

    public void Dispose() => _harness.Dispose();

    [Fact]
    public async Task Without_an_editing_service_the_calendar_only_shows_events()
    {
        using var harness = new CalendarHarness();
        await harness.OpenAsync();

        Assert.False(harness.Calendar.CanEditEvents);
        Assert.False(await harness.Calendar.NewEventAsync());
        Assert.False(harness.Calendar.IsEditorOpen);
    }

    [Fact]
    public async Task A_new_event_opens_the_editor_in_place_of_the_details()
    {
        await _harness.OpenAsync();
        Calendar.Activate(_harness.Item("設計審查"));
        await _harness.SettleAsync();
        Assert.True(Calendar.IsDetailsOpen);

        Assert.True(await Calendar.NewEventAsync());

        Assert.True(Calendar.CanEditEvents);
        Assert.True(Calendar.IsEditorOpen);
        Assert.True(Calendar.Editor!.IsNew);
        Assert.False(Calendar.IsDetailsOpen);
        Assert.True(Calendar.IsSidePaneOpen);
        Assert.Same(_harness.Item("設計審查"), Calendar.SelectedItem);
    }

    [Fact]
    public async Task Editing_the_selected_event_opens_its_editor()
    {
        await _harness.OpenAsync();
        Calendar.Select(_harness.Item("設計審查"));
        _editing.Editing.Loaded = EditorFixture.Event(EditorFixture.Meeting());

        Assert.True(await Calendar.EditAsync());

        Assert.False(Calendar.Editor!.IsNew);
        Assert.Equal("Design review", Calendar.Editor.Summary);
    }

    [Fact]
    public async Task An_event_that_cannot_be_edited_does_not_open_the_editor_and_says_why()
    {
        await _harness.OpenAsync();
        Calendar.Select(_harness.Item("設計審查"));
        _editing.Editing.Loaded = null;

        Assert.False(await Calendar.EditAsync());

        Assert.False(Calendar.IsEditorOpen);
        Assert.Equal([CalendarStrings.Get("Notice.NotEditable")], _harness.Notices);
    }

    [Fact]
    public async Task Without_a_selection_there_is_nothing_to_edit()
    {
        await _harness.OpenAsync();

        Assert.False(await Calendar.EditAsync());
        Assert.False(Calendar.IsEditorOpen);
    }

    [Fact]
    public async Task Escape_goes_to_the_editor_and_closes_an_unchanged_editor()
    {
        await _harness.OpenAsync();
        await Calendar.NewEventAsync();
        CalendarEventEditorViewModel editor = Calendar.Editor!;

        Assert.True(Calendar.HandleEscape());
        await editor.CurrentClose;

        Assert.False(Calendar.IsEditorOpen);
        Assert.False(Calendar.IsSidePaneOpen);
        Assert.Empty(_editing.Confirmations.Shown);
    }

    [Fact]
    public async Task Without_the_editor_escape_closes_the_details()
    {
        await _harness.OpenAsync();
        Calendar.Activate(_harness.Item("設計審查"));
        await _harness.SettleAsync();

        Assert.True(Calendar.HandleEscape());

        Assert.False(Calendar.IsDetailsOpen);
        Assert.False(Calendar.HandleEscape());
    }

    [Fact]
    public async Task Pressing_another_event_while_editing_asks_first_and_keeping_the_changes_keeps_the_editor()
    {
        await _harness.OpenAsync();
        await Calendar.NewEventAsync();
        CalendarEventEditorViewModel editor = Calendar.Editor!;
        editor.Summary = "新的會議";

        _editing.Confirmations.Answers.Enqueue(ConfirmationChoice.Cancel);
        Calendar.Activate(_harness.Item("週會"));
        await Calendar.CurrentEditorChange;

        Assert.Same(editor, Calendar.Editor);
        Assert.Null(Calendar.SelectedItem);
        Assert.Single(_editing.Confirmations.Shown);

        _editing.Confirmations.Answers.Enqueue(ConfirmationChoice.Primary);
        Calendar.Activate(_harness.Item("週會"));
        await Calendar.CurrentEditorChange;
        await _harness.SettleAsync();

        Assert.False(Calendar.IsEditorOpen);
        Assert.Same(_harness.Item("週會"), Calendar.SelectedItem);
        Assert.True(Calendar.IsDetailsOpen);
    }

    [Fact]
    public async Task A_new_event_while_editing_another_keeps_the_first_when_the_user_keeps_editing()
    {
        await _harness.OpenAsync();
        Calendar.Select(_harness.Item("設計審查"));
        _editing.Editing.Loaded = EditorFixture.Event(EditorFixture.Meeting());
        await Calendar.EditAsync();
        CalendarEventEditorViewModel first = Calendar.Editor!;
        first.Summary = "Design review (moved)";
        _editing.Confirmations.Answers.Enqueue(ConfirmationChoice.Cancel);

        Assert.False(await Calendar.NewEventAsync(CalendarTime.At(EditorFixture.Taipei(2026, 12, 24, 14)), CalendarTime.At(EditorFixture.Taipei(2026, 12, 24, 15))));

        Assert.Same(first, Calendar.Editor);
    }
}
