using MailDesk.Core.Mailbox;
using MailDesk.Core.Rules;
using MailDesk.Presentation.Rules;
using MailDesk.Presentation.Tests.Mailbox;

namespace MailDesk.Presentation.Tests.Rules;

/// <summary>規則的編輯器：不能儲存的原因、正規表示式的即時檢查、附件的條件、依帳號的動作與目的地、條件列與動作列的名稱。</summary>
public sealed class RuleEditorTests : IDisposable
{
    private readonly RulesHarness _harness = new();

    private RulesViewModel Rules => _harness.ViewModel;

    public void Dispose() => _harness.Dispose();

    [Fact]
    public async Task A_new_rule_cannot_be_saved_until_it_has_a_name_and_a_value_and_the_reasons_are_listed()
    {
        await _harness.LoadAsync();
        await Rules.NewAsync();
        RuleEditorViewModel editor = _harness.Editor;

        Assert.Equal(["輸入規則的名稱。", "條件 1：輸入要比對的文字。"], editor.Problems);
        Assert.False(editor.IsValid);
        Assert.Equal("還不能儲存：" + Environment.NewLine + "輸入規則的名稱。" + Environment.NewLine + "條件 1：輸入要比對的文字。", editor.CannotSaveText);
        Assert.Equal("輸入要比對的文字。", editor.Conditions[0].Error);

        editor.Name = "電子報";
        editor.Conditions[0].Text = "news@example.com";

        Assert.Empty(editor.Problems);
        Assert.Null(editor.CannotSaveText);
        Assert.Null(editor.Conditions[0].Error);
        Assert.True(Rules.SaveCommand.CanExecute(null));
    }

    [Fact]
    public async Task Removing_every_condition_or_every_action_is_explained_and_blocks_saving()
    {
        await _harness.LoadAsync();
        await Rules.NewAsync();
        RuleEditorViewModel editor = _harness.Editor;
        editor.Name = "空的";

        editor.RemoveConditionCommand.Execute(editor.Conditions[0]);
        editor.RemoveActionCommand.Execute(editor.Actions[0]);

        Assert.Equal(["至少要有一個條件。", "至少要有一個動作。"], editor.Problems);
        Assert.False(Rules.SaveCommand.CanExecute(null));
        Assert.False(editor.Simulation.RunCommand.CanExecute(null));
        Assert.False(await Rules.SaveAsync());
        Assert.Empty(_harness.Rules.Calls);
    }

    [Theory]
    [InlineData("(abc", "正規表示式的語法有誤：缺少右括號「)」（第 4 個字元附近）。")]
    [InlineData("a**", "正規表示式的語法有誤：連續的量詞要以括號分開（第 3 個字元附近）。")]
    [InlineData("[abc", "正規表示式的語法有誤：字元集合缺少「]」（第 4 個字元附近）。")]
    [InlineData("(?<=re:)news", "不支援反向參照、環視、原子群組與條件式等需要回溯的構造。")]
    [InlineData(@"(a)\1", "不支援反向參照、環視、原子群組與條件式等需要回溯的構造。")]
    public async Task A_regular_expression_is_checked_as_it_is_typed_with_an_explanation(string pattern, string error)
    {
        await _harness.LoadAsync();
        await Rules.NewAsync();
        RuleEditorViewModel editor = _harness.Editor;
        editor.Name = "樣式";
        RuleConditionRowViewModel condition = editor.Conditions[0];
        condition.SelectedComparison = condition.Comparisons.Single(choice => choice.Value == RuleComparison.MatchesRegex);

        condition.Text = pattern;

        Assert.Equal(error, condition.Error);
        Assert.Equal(["條件 1：正規表示式無法使用。"], editor.Problems);

        condition.Text = @"^news-\d+@example\.com$";
        Assert.Null(condition.Error);
        Assert.Empty(editor.Problems);
    }

    [Fact]
    public async Task A_pattern_that_is_not_a_regular_expression_is_fine_as_plain_text()
    {
        await _harness.LoadAsync();
        await Rules.NewAsync();
        RuleConditionRowViewModel condition = _harness.Editor.Conditions[0];

        condition.Text = "(abc";

        Assert.Null(condition.Error);
    }

    [Fact]
    public async Task The_attachment_field_offers_has_or_has_no_attachments_instead_of_a_comparison_and_text()
    {
        await _harness.LoadAsync();
        await Rules.NewAsync();
        RuleConditionRowViewModel condition = _harness.Editor.Conditions[0];
        Assert.Equal(
            ["寄件者", "收件者（To、Cc、Bcc）", "副本（Cc）", "回覆地址", "主旨", "內文", "附件檔名", "附件"],
            condition.Fields.Select(field => field.Text));
        Assert.Equal(["包含", "不包含", "開頭是", "結尾是", "等於", "符合正規表示式"], condition.Comparisons.Select(choice => choice.Text));

        condition.SelectedField = condition.Fields.Single(field => field.Value == RuleField.HasAttachment);

        Assert.True(condition.IsAttachmentField);
        Assert.False(condition.IsTextField);
        Assert.Null(condition.Error);
        Assert.Equal(["有附件", "沒有附件"], condition.AttachmentChoices.Select(choice => choice.Text));
        Assert.Equal(RuleCondition.HasAttachment(true), condition.Condition);

        condition.SelectedAttachment = condition.AttachmentChoices[1];
        Assert.Equal(RuleCondition.HasAttachment(false), condition.Condition);
    }

    [Fact]
    public async Task An_account_with_folders_offers_moving_to_a_folder_and_a_move_needs_a_destination()
    {
        await _harness.LoadAsync();
        await Rules.NewAsync();
        RuleEditorViewModel editor = _harness.Editor;
        editor.Name = "電子報";
        editor.Conditions[0].Text = "news@example.com";
        RuleActionRowViewModel action = editor.Actions[0];
        Assert.Equal(["標為已讀", "加上星號", "搬移到資料夾", "封存", "移到垃圾桶"], action.Kinds.Select(kind => kind.Text));
        Assert.False(action.NeedsDestination);

        action.SelectedKind = action.Kinds.Single(kind => kind.Value == RuleActionKind.MoveToFolder);

        Assert.True(action.NeedsDestination);
        Assert.Equal(["收件匣", "電子報", "電子報 / 促銷", "封存", "垃圾桶"], action.Destinations.Select(destination => destination.Path));
        Assert.Equal("選擇目的地。", action.Error);
        Assert.Equal(["動作 1：選擇目的地。"], editor.Problems);

        action.SelectedDestination = action.Destinations.Single(destination => destination.Id == RulesHarness.WorkPromotions);

        Assert.Null(action.Error);
        Assert.Equal(new RuleAction(RuleActionKind.MoveToFolder, RulesHarness.WorkPromotions), action.Action);
        Assert.True(await Rules.SaveAsync());
        Assert.Equal([new RuleAction(RuleActionKind.MoveToFolder, RulesHarness.WorkPromotions)], _harness.Rules.Of(Mail.Work)[0].Definition.Actions);
    }

    [Fact]
    public async Task An_account_with_labels_offers_applying_one_of_its_own_labels()
    {
        await _harness.LoadAsync(Mail.Personal);
        await Rules.NewAsync();
        RuleActionRowViewModel action = _harness.Editor.Actions[0];

        Assert.Equal(["標為已讀", "加上星號", "加上標籤", "封存", "移到垃圾桶"], action.Kinds.Select(kind => kind.Text));
        action.SelectedKind = action.Kinds.Single(kind => kind.Value == RuleActionKind.AddLabel);
        Assert.Equal(["收據"], action.Destinations.Select(destination => destination.Path));
    }

    [Fact]
    public async Task New_actions_start_with_an_action_that_is_not_used_yet()
    {
        await _harness.LoadAsync();
        await Rules.NewAsync();
        RuleEditorViewModel editor = _harness.Editor;

        editor.AddActionCommand.Execute(null);
        editor.AddActionCommand.Execute(null);

        Assert.Equal(
            [RuleActionKind.MarkRead, RuleActionKind.Star, RuleActionKind.MoveToFolder],
            editor.Actions.Select(action => action.SelectedKind.Value));
    }

    [Fact]
    public async Task A_saved_destination_that_no_longer_exists_is_shown_as_missing_and_must_be_replaced()
    {
        MailRule rule = _harness.Rules.Add(
            Mail.Work,
            "舊資料夾",
            FakeRules.Definition("舊資料夾", false, new RuleAction(RuleActionKind.MoveToFolder, new FolderId(99))),
            RuleDisabledReason.DestinationMissing);
        await _harness.LoadAsync(rule: rule.Id);
        RuleEditorViewModel editor = _harness.Editor;
        RuleActionRowViewModel action = editor.Actions[0];

        Assert.True(action.SelectedDestination?.IsMissing);
        Assert.Equal("（已不存在的資料夾或標籤）", action.SelectedDestination?.Path);
        Assert.Equal("目的資料夾或標籤已不存在，請選擇其他目的地。", action.Error);
        Assert.Equal(["動作 1：目的資料夾或標籤已不存在，請選擇其他目的地。"], editor.Problems);
        Assert.Equal("這條規則已自動停用：動作的目的資料夾或標籤已不存在。選擇其他目的地之後再啟用它。", editor.DisabledReasonText);

        action.SelectedDestination = action.Destinations.Single(destination => destination.Id == RulesHarness.WorkArchive);
        editor.Enabled = true;

        Assert.Empty(editor.Problems);
        Assert.True(await Rules.SaveAsync());
        Assert.Equal([$"Update {rule.Id.Value} 舊資料夾 on"], _harness.Rules.Calls);
        Assert.Null(_harness.Rules.Of(Mail.Work)[0].DisabledReason);
    }

    [Fact]
    public async Task When_the_store_rejects_a_save_its_reasons_are_shown_until_the_next_change()
    {
        await _harness.LoadAsync();
        await Rules.NewAsync();
        RuleEditorViewModel editor = _harness.Editor;
        editor.Name = "電子報";
        editor.Conditions[0].Text = "news@example.com";
        editor.Actions[0].SelectedKind = editor.Actions[0].Kinds.Single(kind => kind.Value == RuleActionKind.MoveToFolder);
        editor.Actions[0].SelectedDestination = editor.Actions[0].Destinations.Single(destination => destination.Id == RulesHarness.WorkNews);
        _harness.Rules.CheckDestination = (_, _) => RuleValidationError.DestinationMissing;

        Assert.False(await Rules.SaveAsync());

        Assert.Equal(["動作 1：目的資料夾或標籤已不存在，請選擇其他目的地。"], editor.Problems);
        Assert.Same(editor, Rules.Editor);

        editor.Name = "電子報 2";
        Assert.Empty(editor.Problems);
    }

    [Fact]
    public async Task Match_mode_and_stop_processing_are_saved_with_the_rule()
    {
        MailRule rule = _harness.Rules.Add(Mail.Work, "電子報");
        await _harness.LoadAsync(rule: rule.Id);
        RuleEditorViewModel editor = _harness.Editor;
        Assert.Equal(["符合以下全部條件", "符合以下任一條件"], editor.MatchModes.Select(mode => mode.Text));

        editor.SelectedMatchMode = editor.MatchModes[1];
        editor.StopProcessing = true;
        editor.AddConditionCommand.Execute(null);
        editor.Conditions[1].SelectedField = editor.Conditions[1].Fields.Single(field => field.Value == RuleField.Subject);
        editor.Conditions[1].Text = "電子報";
        Assert.True(await Rules.SaveAsync());

        RuleDefinition saved = _harness.Rules.Of(Mail.Work)[0].Definition;
        Assert.Equal(RuleMatchMode.Any, saved.MatchMode);
        Assert.True(saved.StopProcessing);
        Assert.Equal(new RuleCondition(RuleField.Subject, RuleComparison.Contains, "電子報"), saved.Conditions[1]);
    }

    [Fact]
    public async Task Condition_and_action_rows_are_named_by_their_position_for_assistive_technology()
    {
        await _harness.LoadAsync();
        await Rules.NewAsync();
        RuleEditorViewModel editor = _harness.Editor;
        editor.AddConditionCommand.Execute(null);
        editor.AddConditionCommand.Execute(null);

        Assert.Equal(["條件 1", "條件 2", "條件 3"], editor.Conditions.Select(row => row.Name));
        Assert.Equal(["移除條件 1", "移除條件 2", "移除條件 3"], editor.Conditions.Select(row => row.RemoveName));
        Assert.Equal(
            ("條件 2 的欄位", "條件 2 的比較方式", "條件 2 的值", "條件 2：有沒有附件"),
            (editor.Conditions[1].FieldName, editor.Conditions[1].ComparisonName, editor.Conditions[1].ValueName, editor.Conditions[1].AttachmentName));

        RuleConditionRowViewModel last = editor.Conditions[2];
        editor.RemoveConditionCommand.Execute(editor.Conditions[0]);

        Assert.Equal(["條件 1", "條件 2"], editor.Conditions.Select(row => row.Name));
        Assert.Equal("移除條件 2", last.RemoveName);
        Assert.Equal(("動作 1", "移除動作 1", "動作 1", "動作 1 的目的地"), (editor.Actions[0].Name, editor.Actions[0].RemoveName, editor.Actions[0].KindName, editor.Actions[0].DestinationName));
    }

    [Fact]
    public async Task The_text_is_in_english_under_an_english_interface()
    {
        using CultureScope english = CultureScope.English();
        await _harness.LoadAsync();
        await Rules.NewAsync();
        RuleEditorViewModel editor = _harness.Editor;

        Assert.Equal("New rule", editor.Title);
        Assert.Equal(["Enter a name for the rule.", "Condition 1: Enter the text to match."], editor.Problems);
        Assert.Equal("Remove condition 1", editor.Conditions[0].RemoveName);
        Assert.Equal("Rules are stored only on this computer and apply only to mail that arrives from now on. To apply them to mail already in a folder, use \"Run on a folder\".", RuleStrings.Get("LocalOnly"));
    }
}
