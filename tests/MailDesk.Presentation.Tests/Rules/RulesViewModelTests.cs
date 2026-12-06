using MailDesk.Core.Mailbox;
using MailDesk.Core.Rules;
using MailDesk.Presentation.Feedback;
using MailDesk.Presentation.Rules;
using MailDesk.Presentation.Tests.Mailbox;

namespace MailDesk.Presentation.Tests.Rules;

/// <summary>規則的管理：帳號的規則清單、新增、複製、刪除與排序（版本隨之改變）、啟用的開關、切換帳號與詢問未儲存的變更。</summary>
public sealed class RulesViewModelTests : IDisposable
{
    private readonly RulesHarness _harness = new();

    private RulesViewModel Rules => _harness.ViewModel;

    private FakeRules Store => _harness.Rules;

    public void Dispose() => _harness.Dispose();

    [Fact]
    public async Task Loading_shows_the_first_account_with_its_rules_in_order_their_status_and_the_local_only_notice()
    {
        Store.Add(Mail.Work, "電子報");
        Store.Add(Mail.Work, "收據", FakeRules.Definition("收據", enabled: false), RuleDisabledReason.DestinationMissing);
        Store.Add(Mail.Work, "暫停", FakeRules.Definition("暫停", enabled: false));

        await _harness.LoadAsync();

        Assert.Equal(["青嶼科技（me@example.com）", "個人信箱（me@example.org）"], Rules.Accounts.Select(account => account.Text));
        Assert.Equal(Mail.Work, Rules.SelectedAccount?.Id);
        Assert.Equal(["電子報", "收據", "暫停"], _harness.RowNames);
        Assert.Equal(["已啟用", "已停用：目的地已不存在", "已停用"], Rules.Rows.Select(row => row.StatusText));
        Assert.Equal([false, true, false], Rules.Rows.Select(row => row.IsAutoDisabled));
        Assert.Equal("收據，已停用：目的地已不存在", _harness.Row("收據").AutomationName);
        Assert.Equal("啟用「收據」", _harness.Row("收據").EnabledSwitchName);
        Assert.Equal("規則只存在這台電腦，只套用於之後新到達的郵件。要套用到已在信箱中的郵件，請使用「對資料夾重跑」。", Rules.LocalOnlyNotice);
        Assert.Null(Rules.Editor);
        Assert.Null(Rules.EmptyText);
    }

    [Fact]
    public async Task An_account_without_rules_says_so_and_without_any_account_the_page_explains_how_to_start()
    {
        await _harness.LoadAsync();
        Assert.Equal("這個帳號還沒有規則。", Rules.EmptyText);

        _harness.Directory.Change(Mail.Directory());
        await Rules.CurrentLoad;

        Assert.Empty(Rules.Accounts);
        Assert.Null(Rules.SelectedAccount);
        Assert.Equal("尚未新增帳號。新增帳號之後就能為它建立規則。", Rules.NoAccountsText);
        Assert.False(Rules.NewCommand.CanExecute(null));
    }

    [Fact]
    public async Task A_new_rule_is_saved_at_the_end_of_the_list_selected_and_the_version_goes_up()
    {
        Store.Add(Mail.Work, "電子報");
        await _harness.LoadAsync();
        long before = Rules.Version;

        await Rules.NewAsync();
        RuleEditorViewModel editor = _harness.Editor;
        Assert.True(editor.IsNew);
        Assert.Equal("新規則", editor.Title);
        Assert.False(editor.IsDirty);
        Assert.False(Rules.SaveCommand.CanExecute(null));

        editor.Name = "主管";
        editor.Conditions[0].Text = "boss@example.com";
        editor.Actions[0].SelectedKind = editor.Actions[0].Kinds.Single(kind => kind.Value == RuleActionKind.Star);
        Assert.True(Rules.SaveCommand.CanExecute(null));
        Assert.True(await Rules.SaveAsync());

        Assert.Equal(["Create 主管"], Store.Calls);
        Assert.Equal(["電子報", "主管"], _harness.RowNames);
        Assert.Equal("主管", Rules.SelectedRow?.Name);
        Assert.Equal(before + 1, Rules.Version);
        Assert.Equal(Store.VersionOf(Mail.Work), Rules.Version);
        Assert.False(_harness.Editor.IsNew);
        Assert.False(_harness.Editor.IsDirty);
        MailRule saved = Store.Of(Mail.Work)[1];
        Assert.Equal([new RuleCondition(RuleField.From, RuleComparison.Contains, "boss@example.com")], saved.Definition.Conditions);
        Assert.Equal([new RuleAction(RuleActionKind.Star)], saved.Definition.Actions);
    }

    [Fact]
    public async Task Duplicating_opens_an_unsaved_copy_that_is_created_only_when_saved()
    {
        MailRule source = Store.Add(Mail.Work, "電子報", FakeRules.Definition("電子報") with { StopProcessing = true });
        await _harness.LoadAsync(rule: source.Id);

        await Rules.DuplicateAsync();

        RuleEditorViewModel copy = _harness.Editor;
        Assert.True(copy.IsNew);
        Assert.True(copy.IsDirty);
        Assert.Equal("電子報（副本）", copy.Name);
        Assert.True(copy.StopProcessing);
        Assert.Null(Rules.SelectedRow);
        Assert.Empty(Store.Calls);

        Assert.True(await Rules.SaveAsync());
        Assert.Equal(["Create 電子報（副本）"], Store.Calls);
        Assert.Equal(["電子報", "電子報（副本）"], _harness.RowNames);
        Assert.Equal(source.Definition.Conditions, Store.Of(Mail.Work)[1].Definition.Conditions);
    }

    [Fact]
    public async Task Deleting_asks_first_with_cancel_as_the_default_and_then_selects_the_rule_in_the_same_place()
    {
        Store.Add(Mail.Work, "一");
        MailRule second = Store.Add(Mail.Work, "二");
        Store.Add(Mail.Work, "三");
        await _harness.LoadAsync(rule: second.Id);
        long before = Rules.Version;

        Task cancelled = Rules.DeleteAsync();
        ConfirmationDialog dialog = _harness.Dialogs.Shown.Single().Dialog;
        Assert.Equal(("刪除規則「二」？", "刪除規則"), (dialog.Title, dialog.PrimaryText));
        Assert.Equal("規則只存在這台電腦，刪除之後無法復原。已經執行過的動作不受影響。", dialog.Message);
        Assert.True(dialog.IsDestructive);
        Assert.Equal(ConfirmationChoice.Cancel, dialog.DefaultChoice);
        _harness.Answer(ConfirmationChoice.Cancel);
        await cancelled;
        Assert.Empty(Store.Calls);

        Task delete = Rules.DeleteAsync();
        _harness.Answer(ConfirmationChoice.Primary);
        await delete;

        Assert.Equal([$"Delete {second.Id.Value}"], Store.Calls);
        Assert.Equal(["一", "三"], _harness.RowNames);
        Assert.Equal("三", Rules.SelectedRow?.Name);
        Assert.Equal("三", _harness.Editor.Name);
        Assert.Equal(before + 1, Rules.Version);
    }

    [Fact]
    public async Task Moving_a_rule_reorders_the_rules_keeps_the_selection_and_raises_the_version()
    {
        MailRule first = Store.Add(Mail.Work, "一");
        MailRule second = Store.Add(Mail.Work, "二");
        MailRule third = Store.Add(Mail.Work, "三");
        await _harness.LoadAsync(rule: second.Id);
        RuleRowViewModel selected = Rules.SelectedRow!;
        Assert.True(Rules.MoveUpCommand.CanExecute(null));
        Assert.True(Rules.MoveDownCommand.CanExecute(null));

        await Rules.MoveUpCommand.ExecuteAsync(null);

        Assert.Equal([$"Reorder {second.Id.Value},{first.Id.Value},{third.Id.Value}"], Store.Calls);
        Assert.Equal(["二", "一", "三"], _harness.RowNames);
        Assert.Same(selected, Rules.SelectedRow);
        Assert.Equal(Store.VersionOf(Mail.Work), Rules.Version);
        Assert.False(Rules.MoveUpCommand.CanExecute(null));

        // 拖曳：把第一個移到最後
        await Rules.MoveAsync(0, 2);

        Assert.Equal(["一", "三", "二"], _harness.RowNames);
        Assert.Equal([0, 1, 2], Store.Of(Mail.Work).Select(rule => rule.Order));
        Assert.Same(selected, Rules.SelectedRow);
        Assert.False(Rules.MoveDownCommand.CanExecute(null));
        Assert.Equal(2, Store.VersionOf(Mail.Work));
    }

    [Fact]
    public async Task A_list_that_clears_its_selection_while_the_rules_are_rearranged_keeps_the_rule_and_its_unsaved_changes()
    {
        Store.Add(Mail.Work, "一");
        MailRule second = Store.Add(Mail.Work, "二");
        Store.Add(Mail.Work, "三");
        await _harness.LoadAsync(rule: second.Id);
        RuleRowViewModel selected = Rules.SelectedRow!;
        RuleEditorViewModel editor = _harness.Editor;
        editor.Name = "二（改）";

        // 像清單控制項：項目移動或移除時暫時清除選取並寫回
        Rules.Rows.CollectionChanged += (_, _) => Rules.SelectedRow = null;
        await Rules.MoveAsync(1, 0);

        Assert.Equal(["二", "一", "三"], _harness.RowNames);
        Assert.Same(selected, Rules.SelectedRow);
        Assert.Same(editor, Rules.Editor);
        Assert.Equal("二（改）", editor.Name);
        Assert.Empty(_harness.Dialogs.Shown);
    }

    [Fact]
    public async Task A_drop_down_that_clears_its_selection_while_the_accounts_change_keeps_the_shown_account()
    {
        MailRule rule = Store.Add(Mail.Personal, "收據");
        await _harness.LoadAsync(Mail.Personal, rule.Id);
        RuleEditorViewModel editor = _harness.Editor;
        editor.Name = "收據（改）";
        Rules.Accounts.CollectionChanged += (_, _) => Rules.SelectedAccount = null;
        MailboxDirectory directory = _harness.Directory.Value;

        _harness.Directory.Change(directory with
        {
            Accounts =
            [
                directory.Accounts[0],
                directory.Accounts[1] with
                {
                    Folders = [.. directory.Accounts[1].Folders, RulesHarness.Folder(new FolderId(25), "旅遊", FolderRole.General, isLabel: true)],
                },
            ],
        });
        await Rules.CurrentLoad;

        Assert.Equal(Mail.Personal, Rules.SelectedAccount?.Id);
        Assert.Contains("旅遊", Rules.SelectedAccount!.Destinations.Select(destination => destination.Path));
        Assert.Same(editor, Rules.Editor);
        Assert.Equal(["收據"], _harness.RowNames);
        Assert.Empty(_harness.Dialogs.Shown);
    }

    [Fact]
    public async Task Moving_outside_the_list_or_onto_the_same_place_does_nothing()
    {
        Store.Add(Mail.Work, "一");
        Store.Add(Mail.Work, "二");
        await _harness.LoadAsync();

        await Rules.MoveAsync(0, 0);
        await Rules.MoveAsync(-1, 1);
        await Rules.MoveAsync(1, 2);

        Assert.Empty(Store.Calls);
    }

    [Fact]
    public async Task The_enabled_switch_writes_only_the_enabled_state_and_turning_an_auto_disabled_rule_back_on_clears_its_reason()
    {
        MailRule rule = Store.Add(Mail.Work, "收據", FakeRules.Definition("收據", enabled: false), RuleDisabledReason.RegexTimeout);
        await _harness.LoadAsync();
        RuleRowViewModel row = _harness.Row("收據");

        await Rules.SetEnabledAsync(row, true);

        Assert.Equal([$"Update {rule.Id.Value} 收據 on"], Store.Calls);
        Assert.True(row.IsEnabled);
        Assert.Equal("已啟用", row.StatusText);
        Assert.Null(Store.Of(Mail.Work)[0].DisabledReason);
        Assert.Equal(rule.Definition.Conditions, Store.Of(Mail.Work)[0].Definition.Conditions);
        Assert.Equal(1, Rules.Version);
    }

    [Fact]
    public async Task A_rule_whose_destination_is_gone_cannot_be_turned_on_and_the_switch_returns_to_off()
    {
        Store.Add(
            Mail.Work,
            "電子報",
            FakeRules.Definition("電子報", false, new RuleAction(RuleActionKind.MoveToFolder, RulesHarness.WorkNews)),
            RuleDisabledReason.DestinationMissing);
        Store.CheckDestination = (_, _) => RuleValidationError.DestinationMissing;
        await _harness.LoadAsync();
        RuleRowViewModel row = _harness.Row("電子報");

        row.IsEnabled = true;
        await Rules.CurrentLoad;

        Assert.False(row.IsEnabled);
        Assert.Equal("已停用：目的地已不存在", row.StatusText);
        Assert.Equal("無法啟用「電子報」：動作 1：目的資料夾或標籤已不存在，請選擇其他目的地。", Rules.Message);
    }

    [Fact]
    public async Task Changing_the_selection_with_unsaved_changes_asks_and_cancel_keeps_the_editor()
    {
        MailRule first = Store.Add(Mail.Work, "一");
        Store.Add(Mail.Work, "二");
        await _harness.LoadAsync(rule: first.Id);
        RuleEditorViewModel editor = _harness.Editor;
        editor.Name = "一（改）";
        Assert.True(editor.IsDirty);

        Task<bool> change = Rules.ChangeSelectionAsync(_harness.Row("二"));
        ConfirmationDialog dialog = _harness.Dialogs.Shown.Single().Dialog;
        Assert.Equal(("要儲存規則的變更嗎？", "儲存", "不要儲存"), (dialog.Title, dialog.PrimaryText, dialog.SecondaryText));
        _harness.Answer(ConfirmationChoice.Cancel);

        Assert.False(await change);
        Assert.Same(editor, Rules.Editor);
        Assert.Equal("一", Rules.SelectedRow?.Name);
        Assert.Empty(Store.Calls);
    }

    [Fact]
    public async Task Saving_from_the_question_writes_the_changes_and_then_moves_to_the_other_rule()
    {
        MailRule first = Store.Add(Mail.Work, "一");
        Store.Add(Mail.Work, "二");
        await _harness.LoadAsync(rule: first.Id);
        _harness.Editor.Name = "一（改）";

        Task<bool> change = Rules.ChangeSelectionAsync(_harness.Row("二"));
        _harness.Answer(ConfirmationChoice.Primary);

        Assert.True(await change);
        Assert.Equal([$"Update {first.Id.Value} 一（改） on"], Store.Calls);
        Assert.Equal("二", Rules.SelectedRow?.Name);
        Assert.Equal("二", _harness.Editor.Name);
    }

    [Fact]
    public async Task Discarding_changes_asks_first_and_returns_to_the_saved_rule()
    {
        MailRule rule = Store.Add(Mail.Work, "一");
        await _harness.LoadAsync(rule: rule.Id);
        _harness.Editor.Name = "一（改）";

        Task revert = Rules.RevertAsync();
        Assert.Equal("捨棄規則的變更？", _harness.Dialogs.Shown.Single().Dialog.Title);
        _harness.Answer(ConfirmationChoice.Primary);
        await revert;

        Assert.Equal("一", _harness.Editor.Name);
        Assert.False(_harness.Editor.IsDirty);
        Assert.Empty(Store.Calls);
    }

    [Fact]
    public async Task Switching_accounts_asks_about_unsaved_changes_and_shows_that_accounts_rules()
    {
        MailRule work = Store.Add(Mail.Work, "工作的規則");
        Store.Add(Mail.Personal, "個人的規則");
        await _harness.LoadAsync(rule: work.Id);
        _harness.Editor.Name = "改了";
        RuleAccountOption personal = Rules.Accounts[1];

        Task<bool> cancelled = Rules.ChangeAccountAsync(personal);
        _harness.Answer(ConfirmationChoice.Cancel);
        Assert.False(await cancelled);
        Assert.Equal(Mail.Work, Rules.SelectedAccount?.Id);

        Task<bool> switched = Rules.ChangeAccountAsync(personal);
        _harness.Answer(ConfirmationChoice.Secondary);
        Assert.True(await switched);

        Assert.Equal(Mail.Personal, Rules.SelectedAccount?.Id);
        Assert.Equal(["個人的規則"], _harness.RowNames);
        Assert.Null(Rules.Editor);
        Assert.Empty(Store.Calls);
    }

    [Fact]
    public async Task Opening_a_rule_from_the_notice_switches_to_its_account_selects_it_and_explains_why_it_is_off()
    {
        Store.Add(Mail.Work, "工作的規則");
        MailRule disabled = Store.Add(Mail.Personal, "收據", FakeRules.Definition("收據", enabled: false), RuleDisabledReason.RegexInvalid);
        await _harness.LoadAsync();

        await Rules.ShowAsync(Mail.Personal, disabled.Id);

        Assert.Equal(Mail.Personal, Rules.SelectedAccount?.Id);
        Assert.Equal("收據", Rules.SelectedRow?.Name);
        Assert.Equal("這條規則已自動停用：它的正規表示式無法使用。修改條件之後再啟用它。", _harness.Editor.DisabledReasonText);

        await Rules.ShowAsync(Mail.Personal, new RuleId(999));
        Assert.Equal("這條規則已不存在，可能已在別處刪除。", Rules.Message);
    }

    [Fact]
    public async Task Loading_with_an_account_and_a_rule_opens_straight_to_that_rule()
    {
        MailRule disabled = Store.Add(Mail.Personal, "收據", FakeRules.Definition("收據", enabled: false), RuleDisabledReason.RegexTimeout);

        await _harness.LoadAsync(Mail.Personal, disabled.Id);

        Assert.Equal(Mail.Personal, Rules.SelectedAccount?.Id);
        Assert.Equal("收據", Rules.SelectedRow?.Name);
    }

    [Fact]
    public async Task A_rule_turned_off_while_it_is_edited_keeps_the_unsaved_changes_and_shows_the_reason()
    {
        MailRule rule = Store.Add(Mail.Work, "電子報");
        Store.Add(Mail.Work, "收據");
        await _harness.LoadAsync(rule: rule.Id);
        RuleEditorViewModel editor = _harness.Editor;
        editor.Conditions[0].Text = "promo@example.com";

        Store.Disable(rule.Id, RuleDisabledReason.RegexTimeout);
        await Rules.CurrentLoad;

        Assert.Same(editor, Rules.Editor);
        Assert.Equal("promo@example.com", editor.Conditions[0].Text);
        Assert.False(editor.Enabled);
        Assert.True(editor.IsDirty);
        Assert.Equal("這條規則已自動停用：它的正規表示式比對一封郵件超過 100 毫秒，為了不拖慢收信已停用。修改條件之後再啟用它。", editor.DisabledReasonText);
        Assert.Equal("已停用：正規表示式比對逾時", Rules.SelectedRow?.StatusText);
    }

    [Fact]
    public async Task A_rule_turned_off_while_shown_without_changes_shows_the_new_state()
    {
        MailRule rule = Store.Add(Mail.Work, "電子報");
        await _harness.LoadAsync(rule: rule.Id);
        RuleEditorViewModel editor = _harness.Editor;

        Store.Disable(rule.Id, RuleDisabledReason.DestinationMissing);
        await Rules.CurrentLoad;

        Assert.NotSame(editor, Rules.Editor);
        Assert.False(_harness.Editor.Enabled);
        Assert.False(_harness.Editor.IsDirty);
        Assert.NotNull(_harness.Editor.DisabledReasonText);
    }

    [Fact]
    public async Task A_rule_deleted_elsewhere_while_it_is_edited_closes_the_editor_and_says_so()
    {
        MailRule rule = Store.Add(Mail.Work, "電子報");
        await _harness.LoadAsync(rule: rule.Id);

        await Store.DeleteAsync(rule.Id, TestContext.Current.CancellationToken);
        await Rules.CurrentLoad;

        Assert.Null(Rules.Editor);
        Assert.Null(Rules.SelectedRow);
        Assert.Equal("這條規則已不存在，可能已在別處刪除。", Rules.Message);
    }

    [Fact]
    public async Task A_failed_write_is_recorded_and_explained_in_place()
    {
        MailRule rule = Store.Add(Mail.Work, "電子報");
        await _harness.LoadAsync(rule: rule.Id);
        _harness.Editor.Name = "改了";
        var failure = new InvalidOperationException("disk");
        Store.NextWriteFailure = failure;

        Assert.False(await Rules.SaveAsync());

        Assert.Equal([failure], _harness.Failures);
        Assert.Equal("無法完成這個動作，請再試一次。", Rules.Message);
        Assert.True(_harness.Editor.IsDirty);
    }

    [Fact]
    public async Task Closing_asks_about_unsaved_changes()
    {
        MailRule rule = Store.Add(Mail.Work, "電子報");
        await _harness.LoadAsync(rule: rule.Id);
        Assert.True(await Rules.ConfirmCloseAsync());

        _harness.Editor.Name = "改了";
        Task<bool> close = Rules.ConfirmCloseAsync();
        _harness.Answer(ConfirmationChoice.Cancel);

        Assert.False(await close);
    }
}
