using System.Globalization;
using MailDesk.Core.Mailbox;
using MailDesk.Core.Rules;
using MailDesk.Presentation.Feedback;
using MailDesk.Presentation.Rules;
using MailDesk.Presentation.Tests.Mailbox;

namespace MailDesk.Presentation.Tests.Rules;

/// <summary>模擬執行（結果、說明、不寫入）與對資料夾重跑（確認、進度、取消、結果）。</summary>
public sealed class RuleRunTests : IDisposable
{
    private readonly RulesHarness _harness = new();

    private RulesViewModel Rules => _harness.ViewModel;

    public void Dispose() => _harness.Dispose();

    [Fact]
    public async Task A_test_run_uses_the_unsaved_conditions_lists_the_count_and_the_newest_threads_and_writes_nothing()
    {
        MailRule rule = _harness.Rules.Add(Mail.Work, "電子報");
        long version = _harness.Rules.VersionOf(Mail.Work);
        _harness.Threads.Threads[new ThreadId(7)] = Thread(7, "十二月電子報", "青嶼電子報", "news@example.com", FixedTimeProvider.Thursday.AddHours(-2).ToUniversalTime());
        _harness.Threads.Threads[new ThreadId(8)] = Thread(8, string.Empty, null, "promo@example.com", FixedTimeProvider.Thursday.AddDays(-1));
        _harness.Runner.SimulationResult = new RuleSimulation(2, [new ThreadId(7), new ThreadId(8)], 0, false);
        await _harness.LoadAsync(rule: rule.Id);
        RuleEditorViewModel editor = _harness.Editor;
        editor.Conditions[0].Text = "example.com";
        RuleSimulationViewModel simulation = editor.Simulation;
        Assert.Equal("收件匣", simulation.SelectedFolder?.Path);
        Assert.Equal(["收件匣", "電子報", "電子報 / 促銷", "封存", "垃圾桶"], simulation.Folders.Select(folder => folder.Path));
        Assert.Equal("模擬執行只列出會符合的討論串，不會改變任何郵件，也不會送出伺服器命令。", simulation.Notice);

        await simulation.RunCommand.ExecuteAsync(null);

        (FolderId folder, RuleDefinition definition) = Assert.Single(_harness.Runner.Simulations);
        Assert.Equal(RulesHarness.WorkInbox, folder);
        Assert.Equal("example.com", definition.Conditions[0].Value);
        Assert.Equal("「收件匣」中有 2 個討論串會符合。", simulation.ResultText);
        Assert.Null(simulation.DetailText);
        Assert.Equal(
            [("十二月電子報", "青嶼電子報"), ("（沒有主旨）", "promo@example.com")],
            simulation.Rows.Select(row => (row.Subject, row.Sender)));
        // 時間以本機時區（UTC+8）與目前文化的簡短日期時間顯示
        string date = new DateTime(2026, 12, 24, 13, 30, 0).ToString("g", CultureInfo.CurrentCulture);
        Assert.Equal(date, simulation.Rows[0].Date);
        Assert.Equal($"十二月電子報，青嶼電子報，{date}", simulation.Rows[0].AutomationName);
        Assert.Empty(_harness.Rules.Calls);
        Assert.Equal(version, _harness.Rules.VersionOf(Mail.Work));
        Assert.Empty(_harness.Runner.Reruns);
        Assert.True(editor.IsDirty);
    }

    [Fact]
    public async Task A_test_run_explains_threads_beyond_the_first_fifty_bodies_not_downloaded_and_regex_timeouts()
    {
        MailRule rule = _harness.Rules.Add(Mail.Work, "電子報");
        _harness.Runner.SimulationResult = new RuleSimulation(75, [.. Enumerable.Range(1, 50).Select(id => new ThreadId(id))], 3, true);
        await _harness.LoadAsync(rule: rule.Id);
        RuleSimulationViewModel simulation = _harness.Editor.Simulation;
        simulation.SelectedFolder = simulation.Folders.Single(folder => folder.Id == RulesHarness.WorkNews);

        await simulation.RunAsync();

        Assert.Equal("「電子報」中有 75 個討論串會符合。", simulation.ResultText);
        Assert.Equal(
            "以下列出最新的 50 個。 有 3 封郵件的內文還沒下載，它們的內文條件以不符合計算。 有郵件的正規表示式比對超過時間上限，以不符合計算；這條規則執行時會因此被停用。",
            simulation.DetailText);
    }

    [Fact]
    public async Task A_test_run_with_no_match_says_so()
    {
        MailRule rule = _harness.Rules.Add(Mail.Work, "電子報");
        await _harness.LoadAsync(rule: rule.Id);
        RuleSimulationViewModel simulation = _harness.Editor.Simulation;

        await simulation.RunAsync();

        Assert.Equal("「收件匣」中沒有會符合的討論串。", simulation.ResultText);
        Assert.Empty(simulation.Rows);
    }

    [Fact]
    public async Task A_test_run_needs_valid_conditions_and_changing_a_condition_clears_the_result()
    {
        MailRule rule = _harness.Rules.Add(Mail.Work, "電子報");
        _harness.Threads.Threads[new ThreadId(7)] = Thread(7, "電子報", "青嶼", "news@example.com", FixedTimeProvider.Thursday);
        _harness.Runner.SimulationResult = new RuleSimulation(1, [new ThreadId(7)], 0, false);
        await _harness.LoadAsync(rule: rule.Id);
        RuleEditorViewModel editor = _harness.Editor;
        RuleSimulationViewModel simulation = editor.Simulation;
        await simulation.RunAsync();
        Assert.Single(simulation.Rows);

        editor.Conditions[0].Text = string.Empty;

        Assert.Null(simulation.ResultText);
        Assert.Empty(simulation.Rows);
        Assert.False(simulation.RunCommand.CanExecute(null));
        await simulation.RunAsync();
        Assert.Equal("條件有問題，還不能模擬執行。", simulation.ErrorText);
        Assert.Single(_harness.Runner.Simulations);

        // 名稱與動作不影響模擬
        editor.Conditions[0].Text = "news@example.com";
        editor.Name = string.Empty;
        Assert.True(simulation.RunCommand.CanExecute(null));
    }

    [Fact]
    public async Task A_test_run_on_a_folder_that_is_gone_or_a_failing_one_is_explained_in_place()
    {
        MailRule rule = _harness.Rules.Add(Mail.Work, "電子報");
        await _harness.LoadAsync(rule: rule.Id);
        RuleSimulationViewModel simulation = _harness.Editor.Simulation;

        _harness.Runner.SimulationFailure = new KeyNotFoundException();
        await simulation.RunAsync();
        Assert.Equal("資料夾已不存在。", simulation.ErrorText);
        Assert.Null(simulation.ResultText);

        var failure = new InvalidOperationException("broken");
        _harness.Runner.SimulationFailure = failure;
        await simulation.RunAsync();
        Assert.Equal("無法完成模擬執行。", simulation.ErrorText);
        Assert.Equal([failure], _harness.Failures);
    }

    [Fact]
    public async Task Running_on_a_folder_asks_first_with_cancel_as_the_default_shows_progress_and_reports_the_result()
    {
        _harness.Rules.Add(Mail.Work, "電子報");
        _harness.Rules.Add(Mail.Work, "暫停", FakeRules.Definition("暫停", enabled: false));
        await _harness.LoadAsync();
        RuleRerunViewModel rerun = Rules.Rerun;
        Assert.Equal("收件匣", rerun.SelectedFolder?.Path);
        Assert.Null(rerun.UnavailableText);
        Assert.True(rerun.StartCommand.CanExecute(null));

        Task start = rerun.StartAsync();
        ConfirmationDialog dialog = _harness.Dialogs.Shown.Single().Dialog;
        Assert.Equal(("對「收件匣」重跑規則？", "重跑規則"), (dialog.Title, dialog.PrimaryText));
        Assert.StartsWith("符合的郵件會依 1 條啟用中的規則執行動作，這會改變伺服器上的郵件", dialog.Message, StringComparison.Ordinal);
        Assert.True(dialog.IsDestructive);
        Assert.Equal(ConfirmationChoice.Cancel, dialog.DefaultChoice);
        _harness.Answer(ConfirmationChoice.Primary);

        Assert.Equal([RulesHarness.WorkInbox], _harness.Runner.Reruns);
        Assert.True(rerun.IsRunning);
        Assert.False(rerun.StartCommand.CanExecute(null));
        Assert.True(rerun.CancelCommand.CanExecute(null));
        Assert.Equal("正在重跑「收件匣」：已處理 0 / 120 個討論串", rerun.ProgressText);

        _harness.Runner.Progress!.Report(new RuleRerunProgress(50, 120));
        Assert.Equal((50, 120), (rerun.Processed, rerun.Total));
        Assert.Equal("正在重跑「收件匣」：已處理 50 / 120 個討論串", rerun.ProgressText);

        _harness.Runner.FinishRerun(new RuleRerunResult(120, 300, 7));
        await start;

        Assert.False(rerun.IsRunning);
        Assert.Null(rerun.ProgressText);
        Assert.Equal("「收件匣」重跑完成：處理了 120 個討論串、評估 300 封郵件，其中 7 封符合規則並執行了動作。", rerun.ResultText);
        Assert.Empty(_harness.Rules.Calls);
    }

    [Fact]
    public async Task Cancelling_a_run_stops_it_and_says_how_far_it_got()
    {
        _harness.Rules.Add(Mail.Work, "電子報");
        await _harness.LoadAsync();
        RuleRerunViewModel rerun = Rules.Rerun;
        rerun.SelectedFolder = rerun.Folders.Single(folder => folder.Id == RulesHarness.WorkArchive);
        Task start = rerun.StartAsync();
        _harness.Answer(ConfirmationChoice.Primary);
        _harness.Runner.Progress!.Report(new RuleRerunProgress(50, 120));

        rerun.CancelCommand.Execute(null);
        await start;

        Assert.True(_harness.Runner.RerunToken.IsCancellationRequested);
        Assert.False(rerun.IsRunning);
        Assert.Equal("已取消重跑「封存」：已處理 50 個討論串，已執行的動作不會復原。", rerun.ResultText);
    }

    [Fact]
    public async Task Declining_the_confirmation_does_not_run()
    {
        _harness.Rules.Add(Mail.Work, "電子報");
        await _harness.LoadAsync();

        Task start = Rules.Rerun.StartAsync();
        _harness.Answer(ConfirmationChoice.Cancel);
        await start;

        Assert.Empty(_harness.Runner.Reruns);
        Assert.Null(Rules.Rerun.ResultText);
    }

    [Fact]
    public async Task A_run_needs_a_rule_that_is_on()
    {
        _harness.Rules.Add(Mail.Work, "暫停", FakeRules.Definition("暫停", enabled: false));
        await _harness.LoadAsync();

        Assert.False(Rules.Rerun.StartCommand.CanExecute(null));
        Assert.Equal("這個帳號沒有啟用中的規則。", Rules.Rerun.UnavailableText);

        await Rules.SetEnabledAsync(_harness.Row("暫停"), true);

        Assert.True(Rules.Rerun.StartCommand.CanExecute(null));
        Assert.Null(Rules.Rerun.UnavailableText);
    }

    [Fact]
    public async Task A_run_with_unsaved_changes_offers_to_save_them_first_because_it_uses_the_saved_rules()
    {
        MailRule rule = _harness.Rules.Add(Mail.Work, "電子報");
        await _harness.LoadAsync(rule: rule.Id);
        _harness.Editor.Conditions[0].Text = "promo@example.com";

        Task start = Rules.Rerun.StartAsync();
        ConfirmationDialog first = _harness.Dialogs.Shown.Single().Dialog;
        Assert.Equal(("先儲存規則的變更？", "儲存並繼續", "不儲存，繼續"), (first.Title, first.PrimaryText, first.SecondaryText));
        _harness.Answer(ConfirmationChoice.Primary);
        Assert.Equal([$"Update {rule.Id.Value} 電子報 on"], _harness.Rules.Calls);
        Assert.Equal(2, _harness.Dialogs.Shown.Count);
        _harness.Answer(ConfirmationChoice.Cancel);
        await start;

        Assert.Empty(_harness.Runner.Reruns);
        Assert.False(_harness.Editor.IsDirty);
    }

    [Fact]
    public async Task A_run_on_a_folder_that_is_gone_or_that_fails_is_explained_and_recorded()
    {
        _harness.Rules.Add(Mail.Work, "電子報");
        await _harness.LoadAsync();
        RuleRerunViewModel rerun = Rules.Rerun;

        Task gone = rerun.StartAsync();
        _harness.Answer(ConfirmationChoice.Primary);
        _harness.Runner.FailRerun(new KeyNotFoundException());
        await gone;
        Assert.Equal("資料夾已不存在。", rerun.ResultText);

        var failure = new InvalidOperationException("broken");
        Task failing = rerun.StartAsync();
        _harness.Answer(ConfirmationChoice.Primary);
        _harness.Runner.FailRerun(failure);
        await failing;
        Assert.Equal("無法完成重跑。已處理的部分不會復原。", rerun.ResultText);
        Assert.Equal([failure], _harness.Failures);
    }

    [Fact]
    public async Task Closing_during_a_run_asks_to_stop_it()
    {
        _harness.Rules.Add(Mail.Work, "電子報");
        await _harness.LoadAsync();
        Task start = Rules.Rerun.StartAsync();
        _harness.Answer(ConfirmationChoice.Primary);

        Task<bool> keepOpen = Rules.ConfirmCloseAsync();
        Assert.Equal(("停止重跑並關閉？", "停止並關閉"), (_harness.Dialogs.Shown[^1].Dialog.Title, _harness.Dialogs.Shown[^1].Dialog.PrimaryText));
        _harness.Answer(ConfirmationChoice.Cancel);
        Assert.False(await keepOpen);
        Assert.True(Rules.Rerun.IsRunning);

        Task<bool> close = Rules.ConfirmCloseAsync();
        _harness.Answer(ConfirmationChoice.Primary);
        Assert.True(await close);
        await start;
        Assert.False(Rules.Rerun.IsRunning);
    }

    private static ThreadContent Thread(long id, string subject, string? senderName, string senderAddress, DateTimeOffset date) =>
        new(new ThreadId(id), Mail.Work, subject,
        [
            new ThreadMessage(new MessageId(id * 10), new EmailAddress(senderName, senderAddress), [], [], date, false, false, [], BodyAvailability.Available),
        ]);
}
