using MailDesk.Core.Conversion;
using MailDesk.Core.Mailbox;
using MailDesk.Presentation.Conversion;
using MailDesk.Presentation.Tests.Mailbox;

namespace MailDesk.Presentation.Tests.Conversion;

/// <summary>
/// 設定中的「閱讀與中文顯示」：全域模式的選項與保存、保護詞的新增（去空白、去重）、刪除與搜尋、引擎的狀態與重試、帳號覆寫，
/// 以及其他地方改變設定時在介面執行緒上更新。
/// </summary>
public sealed class ChineseDisplaySettingsViewModelTests : IDisposable
{
    private readonly CultureScope _culture = CultureScope.Chinese();
    private readonly FakeDisplaySettings _display = new();
    private readonly FakeConverter _converter = new();
    private readonly QueuedSynchronizationContext _ui = new();

    public void Dispose() => _culture.Dispose();

    [Fact]
    public void The_modes_are_offered_in_order_each_with_a_sentence_and_an_example()
    {
        using ChineseDisplaySettingsViewModel settings = Create();

        Assert.Equal(
            [ChineseConversionMode.Off, ChineseConversionMode.TaiwanCharacters, ChineseConversionMode.TaiwanPhrases],
            settings.ModeOptions.Select(option => option.Mode));
        Assert.Equal(["不轉換", "台灣字形", "台灣字形與常用詞彙"], settings.ModeOptions.Select(option => option.ToString()));
        Assert.Equal("簡體字顯示為台灣字形，詞彙不變，例如「软件」顯示為「軟件」。", settings.ModeOptions[1].Description);
        Assert.Equal("另外把詞彙換成台灣的常用說法，例如「软件」顯示為「軟體」。", settings.ModeOptions[2].Description);
        Assert.Equal(ChineseConversionMode.Off, settings.SelectedMode.Mode);
    }

    [Fact]
    public void Choosing_a_mode_saves_it_and_notifies_the_selection()
    {
        using ChineseDisplaySettingsViewModel settings = Create();
        var changed = new List<string?>();
        settings.PropertyChanged += (_, e) => changed.Add(e.PropertyName);

        settings.SelectedMode = settings.ModeOptions[2];

        Assert.Equal(ChineseConversionMode.TaiwanPhrases, _display.Current.GlobalMode);
        Assert.Equal([DisplayConversionChanges.GlobalMode], _display.Writes);
        Assert.Equal(ChineseConversionMode.TaiwanPhrases, settings.SelectedMode.Mode);
        Assert.Contains(nameof(ChineseDisplaySettingsViewModel.SelectedMode), changed);
    }

    [Fact]
    public void Choosing_the_current_mode_saves_nothing()
    {
        _display.Load(DisplayConversionSettings.Default with { Mode = ChineseConversionMode.TaiwanCharacters });
        using ChineseDisplaySettingsViewModel settings = Create();

        settings.SelectedMode = settings.ModeOptions[1];

        Assert.Empty(_display.Writes);
    }

    [Fact]
    public void A_mode_changed_elsewhere_updates_the_selection_on_the_interface_thread()
    {
        using ChineseDisplaySettingsViewModel settings = Create();
        var changed = new List<string?>();
        settings.PropertyChanged += (_, e) => changed.Add(e.PropertyName);

        _display.SetGlobalMode(ChineseConversionMode.TaiwanCharacters);
        Assert.Equal(ChineseConversionMode.Off, settings.SelectedMode.Mode);
        Assert.Empty(changed);

        _ui.RunAll();

        Assert.Equal(ChineseConversionMode.TaiwanCharacters, settings.SelectedMode.Mode);
        Assert.Equal([nameof(ChineseDisplaySettingsViewModel.SelectedMode)], changed);
    }

    [Fact]
    public void Adding_a_term_trims_it_appends_it_saves_the_list_and_clears_the_input()
    {
        _display.Load(DisplayConversionSettings.Default with { ProtectedTerms = ["张三"], ProtectedTermsVersion = 1 });
        using ChineseDisplaySettingsViewModel settings = Create();

        settings.NewTerm = "  青嶼科技 ";
        Assert.True(settings.AddTermCommand.CanExecute(null));
        settings.AddTermCommand.Execute(null);

        Assert.Equal(["张三", "青嶼科技"], _display.Current.Settings.ProtectedTerms);
        Assert.Equal(2, _display.Current.ProtectedTermsVersion);
        Assert.Equal(["张三", "青嶼科技"], settings.Terms);
        Assert.Equal(["张三", "青嶼科技"], settings.VisibleTerms);
        Assert.Equal("2 個保護詞", settings.TermsSummary);
        Assert.Equal(string.Empty, settings.NewTerm);
        Assert.Null(settings.TermMessage);
    }

    [Theory]
    [InlineData("")]
    [InlineData("   ")]
    public void Blank_input_cannot_be_added(string input)
    {
        using ChineseDisplaySettingsViewModel settings = Create();

        settings.NewTerm = input;

        Assert.False(settings.AddTermCommand.CanExecute(null));
        Assert.False(settings.AddTerm());
        Assert.Empty(_display.Writes);
    }

    [Fact]
    public void A_term_already_in_the_list_is_not_added_and_is_explained_in_place_until_the_input_changes()
    {
        _display.Load(DisplayConversionSettings.Default with { ProtectedTerms = ["张三"] });
        using ChineseDisplaySettingsViewModel settings = Create();

        settings.NewTerm = " 张三 ";
        bool added = settings.AddTerm();

        Assert.False(added);
        Assert.Empty(_display.Writes);
        Assert.Equal("「张三」已在清單中。", settings.TermMessage);
        Assert.Equal(" 张三 ", settings.NewTerm);

        settings.NewTerm = "张三丰";
        Assert.Null(settings.TermMessage);
    }

    [Fact]
    public void Removing_a_term_saves_the_list_without_it()
    {
        _display.Load(DisplayConversionSettings.Default with { ProtectedTerms = ["张三", "青嶼科技", "MailDesk"] });
        using ChineseDisplaySettingsViewModel settings = Create();

        settings.RemoveTermCommand.Execute("青嶼科技");

        Assert.Equal(["张三", "MailDesk"], _display.Current.Settings.ProtectedTerms);
        Assert.Equal(["张三", "MailDesk"], settings.VisibleTerms);
        Assert.Equal([DisplayConversionChanges.ProtectedTerms], _display.Writes);

        settings.RemoveTerm("不存在");
        Assert.Single(_display.Writes);
    }

    [Fact]
    public void Searching_shows_the_terms_containing_the_text_ignoring_case_and_explains_an_empty_result()
    {
        _display.Load(DisplayConversionSettings.Default with { ProtectedTerms = ["MailDesk", "张三", "Maildir", "青嶼科技"] });
        using ChineseDisplaySettingsViewModel settings = Create();

        settings.SearchText = " mail ";
        Assert.Equal(["MailDesk", "Maildir"], settings.VisibleTerms);
        Assert.Null(settings.TermsEmptyText);

        settings.SearchText = "李四";
        Assert.Empty(settings.VisibleTerms);
        Assert.Equal("沒有符合「李四」的保護詞。", settings.TermsEmptyText);

        settings.SearchText = string.Empty;
        Assert.Equal(4, settings.VisibleTerms.Count);
    }

    [Fact]
    public void A_term_added_while_searching_appears_only_if_it_matches_the_search()
    {
        _display.Load(DisplayConversionSettings.Default with { ProtectedTerms = ["MailDesk"] });
        using ChineseDisplaySettingsViewModel settings = Create();
        settings.SearchText = "Mail";

        settings.NewTerm = "Mailbird";
        settings.AddTerm();
        settings.NewTerm = "张三";
        settings.AddTerm();

        Assert.Equal(["MailDesk", "Mailbird"], settings.VisibleTerms);
        Assert.Equal(["MailDesk", "Mailbird", "张三"], settings.Terms);
    }

    [Fact]
    public void Without_terms_the_summary_and_the_empty_list_say_there_are_none()
    {
        using ChineseDisplaySettingsViewModel settings = Create();

        Assert.Equal("沒有保護詞", settings.TermsSummary);
        Assert.Equal("還沒有保護詞。", settings.TermsEmptyText);
    }

    [Fact]
    public void Terms_changed_elsewhere_refresh_the_list_and_keep_the_search()
    {
        using ChineseDisplaySettingsViewModel settings = Create();
        settings.SearchText = "三";

        _display.SetProtectedTerms(["张三", "李四"]);
        _ui.RunAll();

        Assert.Equal(["张三"], settings.VisibleTerms);
        Assert.Equal("2 個保護詞", settings.TermsSummary);
    }

    [Fact]
    public void Before_the_engine_is_needed_the_status_says_it_is_not_loaded_and_retry_is_unavailable()
    {
        using ChineseDisplaySettingsViewModel settings = Create();

        Assert.Equal("尚未載入；第一次需要轉換時才載入。", settings.EngineStatusText);
        Assert.Null(settings.EngineDiagnostics);
        Assert.False(settings.IsEngineUnavailable);
        Assert.False(settings.RetryCommand.CanExecute(null));
        Assert.Equal(0, _converter.Loads);
    }

    [Fact]
    public void An_available_engine_shows_the_engine_and_dictionary_versions()
    {
        _converter.Report(FakeConverter.Available);
        using ChineseDisplaySettingsViewModel settings = Create();

        Assert.Equal("可以使用。引擎 1.4.2+a1b2；字典 d41d8c", settings.EngineStatusText);
        Assert.False(settings.RetryCommand.CanExecute(null));
    }

    [Fact]
    public void An_unavailable_engine_shows_the_reason_and_diagnostics_and_offers_retry()
    {
        using ChineseDisplaySettingsViewModel settings = Create();
        var changed = new List<string?>();
        settings.PropertyChanged += (_, e) => changed.Add(e.PropertyName);
        int canExecuteChanges = 0;
        settings.RetryCommand.CanExecuteChanged += (_, _) => canExecuteChanges++;

        _converter.Report(FakeConverter.Unavailable(ChineseConverterFailure.CreateFailed, "config not found"));
        _ui.RunAll();

        Assert.Equal("無法使用：無法建立轉換器。所有文字顯示原文。引擎 1.4.2+a1b2；字典 d41d8c", settings.EngineStatusText);
        Assert.Equal("config not found", settings.EngineDiagnostics);
        Assert.True(settings.IsEngineUnavailable);
        Assert.True(settings.RetryCommand.CanExecute(null));
        Assert.Contains(nameof(ChineseDisplaySettingsViewModel.EngineStatusText), changed);
        Assert.True(canExecuteChanges > 0);
    }

    [Theory]
    [InlineData(ChineseConverterFailure.ManifestInvalid, "隨附檔案的清單無效")]
    [InlineData(ChineseConverterFailure.FileMissing, "缺少引擎或字典檔案")]
    [InlineData(ChineseConverterFailure.FileMismatch, "引擎或字典檔案不符")]
    [InlineData(ChineseConverterFailure.LibraryLoadFailed, "無法載入轉換引擎")]
    public void Each_failure_type_has_its_own_reason(ChineseConverterFailure failure, string reason)
    {
        _converter.Report(FakeConverter.Unavailable(failure));
        using ChineseDisplaySettingsViewModel settings = Create();

        Assert.StartsWith($"無法使用：{reason}。", settings.EngineStatusText, StringComparison.Ordinal);
        Assert.Null(settings.EngineDiagnostics);
    }

    [Fact]
    public async Task Retry_reloads_the_engine_and_shows_the_result()
    {
        _converter.Report(FakeConverter.Unavailable(ChineseConverterFailure.FileMissing));
        _converter.RetryResult = FakeConverter.Available;
        using ChineseDisplaySettingsViewModel settings = Create();

        await settings.RetryCommand.ExecuteAsync(null);

        Assert.Equal(1, _converter.Retries);
        Assert.Equal("可以使用。引擎 1.4.2+a1b2；字典 d41d8c", settings.EngineStatusText);
        Assert.False(settings.IsEngineUnavailable);
        Assert.False(settings.RetryCommand.CanExecute(null));
        Assert.Equal(0, _converter.Loads);
    }

    [Fact]
    public async Task A_failed_retry_keeps_offering_retry()
    {
        _converter.Report(FakeConverter.Unavailable(ChineseConverterFailure.FileMissing));
        _converter.RetryResult = FakeConverter.Unavailable(ChineseConverterFailure.FileMismatch);
        using ChineseDisplaySettingsViewModel settings = Create();

        await settings.RetryAsync(TestContext.Current.CancellationToken);

        Assert.StartsWith("無法使用：引擎或字典檔案不符。", settings.EngineStatusText, StringComparison.Ordinal);
        Assert.True(settings.RetryCommand.CanExecute(null));
    }

    [Fact]
    public void The_account_choices_mark_the_current_override_and_name_the_global_mode()
    {
        _display.Load(
            DisplayConversionSettings.Default with { Mode = ChineseConversionMode.TaiwanPhrases },
            new Dictionary<AccountId, ChineseConversionMode> { [Mail.Personal] = ChineseConversionMode.Off });
        using ChineseDisplaySettingsViewModel settings = Create();

        IReadOnlyList<AccountConversionChoice> work = settings.AccountChoices(Mail.Work);
        IReadOnlyList<AccountConversionChoice> personal = settings.AccountChoices(Mail.Personal);

        Assert.Equal(
            ["沿用全域設定（台灣字形與常用詞彙）", "不轉換", "台灣字形", "台灣字形與常用詞彙"],
            work.Select(choice => choice.Name));
        Assert.Equal(
            new ChineseConversionMode?[] { null, ChineseConversionMode.Off, ChineseConversionMode.TaiwanCharacters, ChineseConversionMode.TaiwanPhrases },
            work.Select(choice => choice.Mode));
        Assert.Equal([true, false, false, false], work.Select(choice => choice.IsCurrent));
        Assert.Equal([false, true, false, false], personal.Select(choice => choice.IsCurrent));
    }

    [Fact]
    public async Task Choosing_an_account_override_saves_it_and_inherit_removes_it()
    {
        using ChineseDisplaySettingsViewModel settings = Create();
        CancellationToken cancellationToken = TestContext.Current.CancellationToken;

        await settings.SetAccountModeAsync(Mail.Work, ChineseConversionMode.TaiwanCharacters, cancellationToken);
        Assert.Equal(ChineseConversionMode.TaiwanCharacters, _display.ModeFor(Mail.Work));
        Assert.True(settings.AccountChoices(Mail.Work)[2].IsCurrent);

        await settings.SetAccountModeAsync(Mail.Work, null, cancellationToken);
        Assert.False(_display.Current.AccountModes.ContainsKey(Mail.Work));
        Assert.True(settings.AccountChoices(Mail.Work)[0].IsCurrent);
    }

    [Fact]
    public async Task Without_the_mail_database_account_overrides_are_not_offered()
    {
        using ChineseDisplaySettingsViewModel settings = Create(canOverrideAccounts: false);

        Assert.False(settings.CanOverrideAccounts);
        await Assert.ThrowsAsync<InvalidOperationException>(() => settings.SetAccountModeAsync(Mail.Work, ChineseConversionMode.Off, TestContext.Current.CancellationToken));
        Assert.Empty(_display.Writes);
    }

    [Fact]
    public void A_failed_save_leaves_the_selection_and_the_list_unchanged()
    {
        using ChineseDisplaySettingsViewModel settings = Create();
        _display.WriteFailure = new IOException("disk full");

        Assert.Throws<IOException>(() => settings.SelectedMode = settings.ModeOptions[2]);
        settings.NewTerm = "张三";
        Assert.Throws<IOException>(() => settings.AddTerm());

        Assert.Equal(ChineseConversionMode.Off, settings.SelectedMode.Mode);
        Assert.Empty(settings.Terms);
        Assert.Equal("张三", settings.NewTerm);
    }

    [Fact]
    public void After_disposal_changes_are_no_longer_observed()
    {
        ChineseDisplaySettingsViewModel settings = Create();
        settings.Dispose();

        _display.SetGlobalMode(ChineseConversionMode.TaiwanPhrases);
        _converter.Report(FakeConverter.Available);

        Assert.Equal(0, _ui.Pending);
    }

    private ChineseDisplaySettingsViewModel Create(bool canOverrideAccounts = true) => new(_display, _converter, _ui, canOverrideAccounts);
}
