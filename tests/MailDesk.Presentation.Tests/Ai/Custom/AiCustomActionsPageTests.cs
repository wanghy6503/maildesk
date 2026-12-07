using MailDesk.Core.Ai;
using MailDesk.Presentation.Ai.Custom;
using MailDesk.Presentation.Feedback;

namespace MailDesk.Presentation.Tests.Ai.Custom;

/// <summary>
/// 「自訂動作」分頁：清單與它的順序、新增、編輯與版本、刪除、排序、欄位的檢查（名稱與指示必填、長度上限、至少一種範圍）、
/// 未儲存的變更、別處的修改，以及只建構範本、不執行任何 AI 的預覽。
/// </summary>
public sealed class AiCustomActionsPageTests : IDisposable
{
    private readonly AiHarness _harness = new();
    private readonly FakeCustomActionService _actions;

    public AiCustomActionsPageTests()
    {
        _actions = new FakeCustomActionService(_harness.Gateway);
    }

    public void Dispose() => _harness.Dispose();

    [Fact]
    public async Task Without_custom_actions_the_page_explains_how_to_add_one()
    {
        AiCustomActionsPageViewModel page = await OpenAsync();

        Assert.Equal("自訂動作", page.Title);
        Assert.Empty(page.Actions);
        Assert.Null(page.Editor);
        Assert.False(page.IsEditing);
        Assert.Equal("還沒有自訂動作。按「新增」建立一個。", page.EmptyText);
        Assert.False(page.DeleteCommand.CanExecute(null));
        Assert.Contains("自訂動作沒有任何工具", page.Intro, StringComparison.Ordinal);
    }

    [Fact]
    public async Task The_list_follows_the_saved_order_and_the_first_action_is_selected()
    {
        _harness.Settings.SeedCustomAction("會議決定", AiCustomActionScopes.Thread | AiCustomActionScopes.Message);
        _harness.Settings.SeedCustomAction("婉拒", AiCustomActionScopes.Draft, AiCustomActionOutput.ReplySuggestions);

        AiCustomActionsPageViewModel page = await OpenAsync();

        Assert.Equal(["會議決定", "婉拒"], page.Actions.Select(row => row.Name));
        Assert.Equal(["單封郵件、整串　·　文字", "草稿　·　建議回覆"], page.Actions.Select(row => row.Detail));
        Assert.Equal("會議決定，單封郵件、整串　·　文字", page.Actions[0].AutomationName);
        Assert.Same(page.Actions[0], page.SelectedAction);
        AiCustomActionEditorViewModel editor = page.Editor!;
        Assert.False(editor.IsNew);
        Assert.Equal("會議決定", editor.Heading);
        Assert.Equal("版本 1", editor.VersionText);
        Assert.True(editor.AppliesToMessage);
        Assert.True(editor.AppliesToThread);
        Assert.False(editor.AppliesToDraft);
        Assert.Equal("List the decisions.", editor.Instructions);
        Assert.False(editor.IsDirty);
        Assert.False(page.SaveCommand.CanExecute(null));
        Assert.Null(page.EmptyText);
    }

    [Fact]
    public async Task A_new_action_must_have_a_name_and_instructions_and_is_saved_at_the_end_of_the_list()
    {
        _harness.Settings.SeedCustomAction("會議決定", AiCustomActionScopes.Thread);
        AiCustomActionsPageViewModel page = await OpenAsync();

        await page.NewAsync();

        AiCustomActionEditorViewModel editor = page.Editor!;
        Assert.True(editor.IsNew);
        Assert.Null(page.SelectedAction);
        Assert.Equal("新的自訂動作", editor.Heading);
        Assert.Null(editor.VersionText);
        Assert.True(editor.AppliesToThread);
        Assert.Equal("文字", editor.Output.Text);
        Assert.Equal("請輸入名稱。", editor.NameError);
        Assert.Equal("請輸入指示。", editor.InstructionsError);
        Assert.False(editor.IsValid);
        Assert.False(page.SaveCommand.CanExecute(null));
        Assert.False(page.Save());
        Assert.Empty(_harness.Settings.Calls);

        editor.Name = "  列出日期 ";
        editor.Instructions = "列出郵件中提到的所有日期與地點。\r\n";
        editor.AppliesToSelection = true;
        editor.Output = editor.Outputs.Single(option => option.Value == AiCustomActionOutput.ReplySuggestions);

        Assert.Null(editor.NameError);
        Assert.Null(editor.InstructionsError);
        Assert.True(page.SaveCommand.CanExecute(null));
        Assert.True(page.Save());

        Assert.Equal(["AddCustomAction   列出日期 "], _harness.Settings.Calls);
        AiCustomAction saved = _harness.Settings.Current.CustomActions[^1];
        Assert.Equal("列出日期", saved.Name);
        Assert.Equal("列出郵件中提到的所有日期與地點。", saved.Instructions);
        Assert.Equal(AiCustomActionScopes.Thread | AiCustomActionScopes.Selection, saved.Scopes);
        Assert.Equal(AiCustomActionOutput.ReplySuggestions, saved.Output);
        Assert.Null(saved.Model);
        Assert.Equal(["會議決定", "列出日期"], page.Actions.Select(row => row.Name));
        Assert.Same(page.Actions[1], page.SelectedAction);
        Assert.False(page.Editor!.IsNew);
        Assert.Equal(saved.Id, page.Editor.Action);
        Assert.Equal("版本 1", page.Editor.VersionText);
        Assert.False(page.Editor.IsDirty);
        Assert.Null(page.Message);
    }

    [Fact]
    public async Task Names_and_instructions_are_limited_in_length_after_trimming_and_at_least_one_scope_is_required()
    {
        AiCustomActionsPageViewModel page = await OpenAsync();
        await page.NewAsync();
        AiCustomActionEditorViewModel editor = page.Editor!;

        editor.Name = new string('名', AiCustomActionRules.MaxNameLength + 1);
        editor.Instructions = new string('指', AiCustomActionRules.MaxInstructionsLength + 1);

        Assert.Equal("名稱最多 60 個字元。", editor.NameError);
        Assert.Equal("指示最多 4000 個字元。", editor.InstructionsError);
        Assert.Equal("4,001 / 4,000 個字元", editor.InstructionsCountText);
        Assert.False(page.SaveCommand.CanExecute(null));

        editor.Name = "  " + new string('名', AiCustomActionRules.MaxNameLength) + "  ";
        editor.Instructions = "\n" + new string('指', AiCustomActionRules.MaxInstructionsLength) + "\n";

        Assert.Null(editor.NameError);
        Assert.Null(editor.InstructionsError);
        Assert.Equal("4,000 / 4,000 個字元", editor.InstructionsCountText);
        Assert.True(editor.IsValid);

        editor.Name = "   ";
        editor.AppliesToThread = false;

        Assert.Equal("請輸入名稱。", editor.NameError);
        Assert.Equal("至少選擇一種適用範圍。", editor.ScopeError);
        Assert.False(page.Save());

        editor.Name = "日期";
        editor.AppliesToDraft = true;

        Assert.Null(editor.ScopeError);
        Assert.True(page.SaveCommand.CanExecute(null));
        Assert.True(page.Save());
        Assert.Equal(AiCustomActionScopes.Draft, _harness.Settings.Current.CustomActions.Single().Scopes);
    }

    [Fact]
    public async Task Editing_saves_a_new_version_and_returning_to_the_saved_content_is_not_a_change()
    {
        AiCustomAction action = _harness.Settings.SeedCustomAction("會議決定", AiCustomActionScopes.Thread);
        AiCustomActionsPageViewModel page = await OpenAsync();
        AiCustomActionEditorViewModel editor = page.Editor!;

        editor.Instructions = "List the open questions.";
        Assert.True(editor.IsDirty);
        Assert.True(page.RevertCommand.CanExecute(null));
        editor.Instructions = "List the decisions.";
        Assert.False(editor.IsDirty);
        Assert.False(page.SaveCommand.CanExecute(null));

        editor.Instructions = "List the open questions.";
        editor.AppliesToMessage = true;
        Assert.True(page.Save());

        Assert.Equal(["UpdateCustomAction 會議決定"], _harness.Settings.Calls);
        AiCustomAction saved = _harness.Settings.Current.FindCustomAction(action.Id)!;
        Assert.Equal(2, saved.Version);
        Assert.Equal("List the open questions.", saved.Instructions);
        Assert.Equal("版本 2", page.Editor!.VersionText);
        Assert.False(page.Editor.IsDirty);
        Assert.Equal("單封郵件、整串　·　文字", page.Actions.Single().Detail);
        Assert.Same(page.Actions.Single(), page.SelectedAction);
    }

    [Fact]
    public async Task Reverting_asks_first_and_restores_the_saved_content()
    {
        _harness.Settings.SeedCustomAction("會議決定", AiCustomActionScopes.Thread);
        AiCustomActionsPageViewModel page = await OpenAsync();
        page.Editor!.Name = "改過的名稱";

        Task reverting = page.RevertAsync();
        Assert.Equal("要捨棄變更嗎？", _harness.Dialogs.Shown[^1].Dialog.Title);
        _harness.Answer(ConfirmationChoice.Primary);
        await reverting;

        Assert.Equal("會議決定", page.Editor!.Name);
        Assert.False(page.Editor.IsDirty);
        Assert.Empty(_harness.Settings.Calls);
    }

    [Fact]
    public async Task Deleting_asks_first_and_then_selects_the_next_action_without_a_message()
    {
        _harness.Settings.SeedCustomAction("A", AiCustomActionScopes.Thread);
        AiCustomAction b = _harness.Settings.SeedCustomAction("B", AiCustomActionScopes.Thread);
        _harness.Settings.SeedCustomAction("C", AiCustomActionScopes.Thread);
        AiCustomActionsPageViewModel page = await OpenAsync();
        Assert.True(await page.ChangeSelectionAsync(page.Actions[1]));

        Task deleting = page.DeleteAsync();
        ConfirmationDialog dialog = _harness.Dialogs.Shown[^1].Dialog;
        Assert.Equal("要刪除「B」嗎？", dialog.Title);
        Assert.Equal("閱讀助手與撰寫助手不會再列出這個自訂動作。", dialog.Message);
        Assert.True(dialog.IsDestructive);
        Assert.Equal(ConfirmationChoice.Cancel, dialog.DefaultChoice);
        _harness.Answer(ConfirmationChoice.Cancel);
        await deleting;
        Assert.Equal(3, _harness.Settings.Current.CustomActions.Count);

        deleting = page.DeleteAsync();
        _harness.Answer(ConfirmationChoice.Primary);
        await deleting;

        Assert.Equal(["RemoveCustomAction B"], _harness.Settings.Calls);
        Assert.Null(_harness.Settings.Current.FindCustomAction(b.Id));
        Assert.Equal(["A", "C"], page.Actions.Select(row => row.Name));
        Assert.Same(page.Actions[1], page.SelectedAction);
        Assert.Equal("C", page.Editor!.Name);
        Assert.Null(page.Message);
    }

    [Fact]
    public async Task Deleting_the_last_action_leaves_the_empty_list()
    {
        _harness.Settings.SeedCustomAction("A", AiCustomActionScopes.Thread);
        AiCustomActionsPageViewModel page = await OpenAsync();

        Task deleting = page.DeleteAsync();
        _harness.Answer(ConfirmationChoice.Primary);
        await deleting;

        Assert.Empty(page.Actions);
        Assert.Null(page.SelectedAction);
        Assert.Null(page.Editor);
        Assert.Equal("還沒有自訂動作。按「新增」建立一個。", page.EmptyText);
        Assert.Null(page.Message);
    }

    [Fact]
    public async Task A_failed_delete_keeps_the_action_and_its_unsaved_edits()
    {
        _harness.Settings.SeedCustomAction("A", AiCustomActionScopes.Thread);
        AiCustomActionsPageViewModel page = await OpenAsync();
        AiCustomActionEditorViewModel editor = page.Editor!;
        editor.Name = "A renamed";
        _harness.Settings.NextWriteFailure = new IOException("locked");

        Task deleting = page.DeleteAsync();
        _harness.Answer(ConfirmationChoice.Primary);
        await deleting;

        Assert.Equal("無法完成這個動作。請再試一次。", page.Message);
        Assert.Single(_harness.Settings.Current.CustomActions);
        Assert.Same(page.Actions.Single(), page.SelectedAction);
        Assert.Same(editor, page.Editor);
        Assert.Equal("A renamed", editor.Name);
        Assert.True(page.SaveCommand.CanExecute(null));
    }

    [Fact]
    public async Task Moving_changes_the_order_that_the_assistants_use_and_keeps_the_selection()
    {
        _harness.Settings.SeedCustomAction("A", AiCustomActionScopes.Thread);
        _harness.Settings.SeedCustomAction("B", AiCustomActionScopes.Thread);
        _harness.Settings.SeedCustomAction("C", AiCustomActionScopes.Thread);
        AiCustomActionsPageViewModel page = await OpenAsync();
        Assert.False(page.MoveUpCommand.CanExecute(null));
        Assert.True(page.MoveDownCommand.CanExecute(null));
        AiCustomActionRowViewModel c = page.Actions[2];
        await page.ChangeSelectionAsync(c);
        Assert.False(page.MoveDownCommand.CanExecute(null));

        page.MoveUpCommand.Execute(null);
        page.MoveUpCommand.Execute(null);

        Assert.Equal(["MoveCustomAction C 1", "MoveCustomAction C 0"], _harness.Settings.Calls);
        Assert.Equal(["C", "A", "B"], _harness.Settings.Current.CustomActions.Select(action => action.Name));
        Assert.Equal(["C", "A", "B"], page.Actions.Select(row => row.Name));
        Assert.Same(c, page.SelectedAction);
        Assert.Same(c, page.Actions[0]);
        Assert.False(page.MoveUpCommand.CanExecute(null));

        page.MoveDownCommand.Execute(null);

        Assert.Equal(["A", "C", "B"], page.Actions.Select(row => row.Name));
        Assert.Equal(["A", "C", "B"], _harness.Settings.Current.CustomActionsFor(AiCustomActionScopes.Thread).Select(action => action.Name));
    }

    [Fact]
    public async Task Leaving_an_edited_action_asks_and_cancel_keeps_the_edit_while_discard_leaves_it_unsaved()
    {
        _harness.Settings.SeedCustomAction("A", AiCustomActionScopes.Thread);
        _harness.Settings.SeedCustomAction("B", AiCustomActionScopes.Thread);
        AiCustomActionsPageViewModel page = await OpenAsync();
        page.Editor!.Name = "A renamed";

        Task<bool> change = page.ChangeSelectionAsync(page.Actions[1]);
        ConfirmationDialog dialog = _harness.Dialogs.Shown[^1].Dialog;
        Assert.Equal("要儲存變更嗎？", dialog.Title);
        Assert.Equal("自訂動作有尚未儲存的變更。", dialog.Message);
        Assert.Equal("不要儲存", dialog.SecondaryText);
        _harness.Answer(ConfirmationChoice.Cancel);

        Assert.False(await change);
        Assert.Same(page.Actions[0], page.SelectedAction);
        Assert.Equal("A renamed", page.Editor!.Name);

        change = page.ChangeSelectionAsync(page.Actions[1]);
        _harness.Answer(ConfirmationChoice.Secondary);

        Assert.True(await change);
        Assert.Equal("B", page.Editor!.Name);
        Assert.Equal("A", _harness.Settings.Current.CustomActions[0].Name);
        Assert.Empty(_harness.Settings.Calls);
    }

    [Fact]
    public async Task Choosing_save_when_leaving_saves_valid_content_and_stays_when_the_content_is_not_valid()
    {
        _harness.Settings.SeedCustomAction("A", AiCustomActionScopes.Thread);
        AiCustomActionsPageViewModel page = await OpenAsync();
        page.Editor!.Name = "A renamed";

        Task<bool> leaving = page.ConfirmLeaveAsync();
        _harness.Answer(ConfirmationChoice.Primary);

        Assert.True(await leaving);
        Assert.Equal("A renamed", _harness.Settings.Current.CustomActions.Single().Name);

        page.Editor!.Instructions = " ";
        leaving = page.ConfirmLeaveAsync();
        _harness.Answer(ConfirmationChoice.Primary);

        Assert.False(await leaving);
        Assert.Equal("List the decisions.", _harness.Settings.Current.CustomActions.Single().Instructions);
        Assert.Equal("請輸入指示。", page.Editor!.InstructionsError);
    }

    [Fact]
    public async Task Starting_a_new_action_with_unsaved_changes_asks_first()
    {
        _harness.Settings.SeedCustomAction("A", AiCustomActionScopes.Thread);
        AiCustomActionsPageViewModel page = await OpenAsync();
        page.Editor!.Name = "A renamed";

        Task creating = page.NewAsync();
        _harness.Answer(ConfirmationChoice.Cancel);
        await creating;

        Assert.False(page.Editor!.IsNew);
        Assert.Equal("A renamed", page.Editor.Name);
    }

    [Fact]
    public async Task Changes_made_elsewhere_update_the_list_and_keep_unsaved_fields()
    {
        AiCustomAction a = _harness.Settings.SeedCustomAction("A", AiCustomActionScopes.Thread);
        AiCustomAction b = _harness.Settings.SeedCustomAction("B", AiCustomActionScopes.Thread);
        AiCustomActionsPageViewModel page = await OpenAsync();
        AiCustomActionRowViewModel rowA = page.Actions[0];
        page.Editor!.Name = "A renamed";

        _harness.Settings.Replace(settings => settings with
        {
            CustomActions =
            [
                b with { Name = "B elsewhere", Version = 2 },
                a with { Instructions = "Changed elsewhere.", Version = 2 },
            ],
        });

        Assert.Equal(["B elsewhere", "A"], page.Actions.Select(row => row.Name));
        Assert.Same(rowA, page.SelectedAction);
        Assert.Equal("A renamed", page.Editor!.Name);
        Assert.Equal("List the decisions.", page.Editor.Instructions);
        Assert.Equal("版本 2", page.Editor.VersionText);
        Assert.True(page.Editor.IsDirty);

        _harness.Settings.Replace(settings => settings with { CustomActions = [settings.CustomActions[0]] });

        Assert.Null(page.Editor);
        Assert.Null(page.SelectedAction);
        Assert.Equal(["B elsewhere"], page.Actions.Select(row => row.Name));
        Assert.Equal("這個項目已經不存在，清單已重新整理。", page.Message);
    }

    [Fact]
    public async Task The_model_can_be_left_to_the_default_or_chosen_and_a_removed_model_returns_to_the_default()
    {
        AiProviderSettings provider = _harness.Settings.Seed(AiHarness.Remote("Local", "http://127.0.0.1:11434/v1"));
        _harness.Settings.SeedModel(provider.Id, "local-model", makeDefault: true);
        AiModelProfile other = _harness.Settings.SeedModel(provider.Id, "other-model");
        _harness.Settings.SeedCustomAction("A", AiCustomActionScopes.Thread);
        AiCustomActionsPageViewModel page = await OpenAsync();
        AiCustomActionEditorViewModel editor = page.Editor!;

        Assert.Equal(["自訂動作的預設（local-model）", "local-model", "other-model"], editor.Models.Select(option => option.Text));
        Assert.Null(editor.Model.Value);

        editor.Model = editor.Models.Single(option => option.Value == other.Id);
        Assert.True(page.Save());
        Assert.Equal(other.Id, _harness.Settings.Current.CustomActions.Single().Model);
        Assert.Equal(other.Id, page.Editor!.Model.Value);

        _harness.Settings.RemoveModel(other.Id);

        Assert.Null(_harness.Settings.Current.CustomActions.Single().Model);
        Assert.Equal(["自訂動作的預設（local-model）", "local-model"], page.Editor!.Models.Select(option => option.Text));
        Assert.Null(page.Editor.Model.Value);
        Assert.Equal("版本 3", page.Editor.VersionText);
        Assert.False(page.Editor.IsDirty);
    }

    [Fact]
    public async Task The_preview_builds_the_template_for_the_chosen_scope_without_running_any_ai()
    {
        AiProviderSettings provider = _harness.Settings.Seed(AiHarness.Remote("Local", "http://127.0.0.1:11434/v1"));
        _harness.Settings.SeedModel(provider.Id, "local-model", makeDefault: true);
        AiCustomActionsPageViewModel page = await OpenAsync();
        await page.NewAsync();
        AiCustomActionEditorViewModel editor = page.Editor!;
        Assert.Equal("整串", editor.PreviewScope.Text);
        Assert.Equal(["單封郵件", "整串", "選取的文字", "草稿"], editor.PreviewScopes.Select(option => option.Text));
        Assert.False(editor.CanPreview);
        Assert.False(editor.PreviewCommand.CanExecute(null));

        editor.Instructions = "改成正式的語氣。";
        editor.PreviewScope = editor.PreviewScopes.Single(option => option.Value == AiCustomActionScopes.Draft);
        Assert.True(editor.PreviewCommand.CanExecute(null));
        editor.PreviewCommand.Execute(null);

        Assert.True(editor.HasPreview);
        Assert.Contains("改成正式的語氣。", editor.PreviewText, StringComparison.Ordinal);
        Assert.Contains("（執行時，這裡是草稿的文字）", editor.PreviewText, StringComparison.Ordinal);
        Assert.Contains("模型：local-model（local-model）", editor.PreviewDetails, StringComparison.Ordinal);
        Assert.Null(editor.PreviewMessage);
        (AiCustomActionDraft draft, AiCustomActionScopes scope, string placeholder) = Assert.Single(_actions.Previews);
        Assert.Equal(AiCustomActionScopes.Draft, scope);
        Assert.Equal("改成正式的語氣。", draft.Instructions);
        Assert.Equal("（執行時，這裡是草稿的文字）", placeholder);
        Assert.DoesNotContain(_harness.Gateway.Calls, call => call is "StartTask" or "OpenSession");
        Assert.Empty(_harness.Settings.Calls);

        editor.Instructions = "改成友善的語氣。";

        Assert.False(editor.HasPreview);
        Assert.Null(editor.PreviewText);
    }

    [Fact]
    public async Task Without_ai_or_the_service_there_is_no_preview()
    {
        AiCustomActionsPageViewModel page = await OpenAsync();
        await page.NewAsync();
        AiCustomActionEditorViewModel editor = page.Editor!;
        editor.Instructions = "改成正式的語氣。";

        editor.PreviewCommand.Execute(null);

        Assert.False(editor.HasPreview);
        Assert.Equal("尚未設定 AI，無法預覽。", editor.PreviewMessage);

        var withoutService = new AiCustomActionsPageViewModel(_harness.Services, null, _harness.Context);
        await withoutService.LoadAsync();
        await withoutService.NewAsync();
        withoutService.Editor!.Instructions = "改成正式的語氣。";

        Assert.False(withoutService.Editor.CanPreview);
        Assert.False(withoutService.Editor.PreviewCommand.CanExecute(null));
    }

    [Fact]
    public async Task An_unexpected_preview_failure_is_reported_and_explained()
    {
        AiCustomActionsPageViewModel page = await OpenAsync();
        await page.NewAsync();
        AiCustomActionEditorViewModel editor = page.Editor!;
        editor.Instructions = "改成正式的語氣。";
        _actions.PreviewFailure = new InvalidOperationException("boom");

        editor.PreviewCommand.Execute(null);

        Assert.Equal("無法完成這個動作。請再試一次。", editor.PreviewMessage);
        Assert.IsType<InvalidOperationException>(Assert.Single(_harness.Failures));
    }

    [Fact]
    public async Task A_failed_save_keeps_the_editor_and_says_so()
    {
        _harness.Settings.SeedCustomAction("A", AiCustomActionScopes.Thread);
        AiCustomActionsPageViewModel page = await OpenAsync();
        page.Editor!.Name = "A renamed";
        _harness.Settings.NextWriteFailure = new IOException("locked");

        Assert.False(page.Save());

        Assert.Equal("無法完成這個動作。請再試一次。", page.Message);
        Assert.Equal("A renamed", page.Editor!.Name);
        Assert.True(page.Editor.IsDirty);
        Assert.Equal("A", _harness.Settings.Current.CustomActions.Single().Name);
    }

    private async Task<AiCustomActionsPageViewModel> OpenAsync()
    {
        var page = new AiCustomActionsPageViewModel(_harness.Services, _actions, _harness.Context);
        await page.LoadAsync();
        return page;
    }
}
